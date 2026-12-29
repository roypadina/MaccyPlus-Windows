using System.Buffers.Binary;
using System.ComponentModel;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;

namespace MaccyPlus.Core;

public static class HistoryPipe
{
    public const int MaxBytes = 32 * 1024 * 1024;
    public static TimeSpan Timeout { get; } = TimeSpan.FromSeconds(5);
    internal const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    public static string Name(string sid, int session)
    {
        if (sid.Length is 0 or > 160 || !sid.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') || session < 0)
            throw new ArgumentException("Invalid history pipe identity");
        return $"MaccyPlus-history-{sid}-{session.ToString(CultureInfo.InvariantCulture)}";
    }

    internal static string ValidateName(string name)
    {
        if (string.IsNullOrEmpty(name) || (OperatingSystem.IsWindows() || !Path.IsPathRooted(name)) &&
            !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new ArgumentException("Invalid history pipe name");
        return name;
    }

    internal static async Task<JsonObject> Read(Stream pipe, CancellationToken stop)
    {
        var header = new byte[sizeof(int)];
        await pipe.ReadExactlyAsync(header, stop);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is <= 0 or > MaxBytes) throw new InvalidDataException("Invalid history message length");
        var data = new byte[length];
        await pipe.ReadExactlyAsync(data, stop);
        return JsonNode.Parse(data) as JsonObject ?? throw new InvalidDataException("Invalid history message");
    }

    internal static async Task Write(Stream pipe, JsonObject value, CancellationToken stop)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(value);
        if (data.Length > MaxBytes) throw new InvalidDataException("History message exceeds 32 MB");
        var header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, data.Length);
        await pipe.WriteAsync(header, stop);
        await pipe.WriteAsync(data, stop);
        await pipe.FlushAsync(stop);
    }
}

public sealed class HistoryServer(string name, Func<JsonObject, CancellationToken, Task<JsonNode?>> handle,
    Func<CancellationToken, Task> reload, ILog? log = null)
{
    private readonly string name = HistoryPipe.ValidateName(name);

    public async Task Run(CancellationToken stop)
    {
        using var pipe = OperatingSystem.IsWindows() ? WindowsLocalPipe.Create(name) :
            new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, HistoryPipe.Options);
        while (!stop.IsCancellationRequested)
        {
            var accepted = false;
            try
            {
                await pipe.WaitForConnectionAsync(stop);
                accepted = true;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
                deadline.CancelAfter(HistoryPipe.Timeout);
                var request = await HistoryPipe.Read(pipe, deadline.Token);
                var reply = await Respond(request, deadline.Token);
                try { await HistoryPipe.Write(pipe, reply, deadline.Token); }
                catch (InvalidDataException)
                {
                    await HistoryPipe.Write(pipe, new JsonObject { ["error"] = "History response exceeds 32 MB" }, deadline.Token);
                }
                // Disconnecting a Windows pipe can discard bytes the client has yet to read.
                // The client closes its end after reading the reply.
                if (OperatingSystem.IsWindows() && await pipe.ReadAsync(new byte[1], deadline.Token) != 0)
                    throw new InvalidDataException("Unexpected data after the history response");
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
            {
                log?.Error($"Could not handle a history connection ({e.GetType().Name}).");
            }
            finally { if (accepted) pipe.Disconnect(); }
        }
    }

    private async Task<JsonObject> Respond(JsonObject request, CancellationToken stop)
    {
        try
        {
            if (request["reload"] is JsonValue flag && flag.TryGetValue<bool>(out var reloadRequested) && reloadRequested)
            {
                await reload(stop).WaitAsync(stop);
                return new() { ["result"] = null };
            }
            return new() { ["result"] = await handle(request, stop).WaitAsync(stop) };
        }
        catch (ActionException e) { return new() { ["error"] = e.Message }; }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log?.Error($"Could not run a history command ({e.GetType().Name}).");
            return new() { ["error"] = "Could not complete the history command" };
        }
    }
}

public sealed class HistoryClient(string name, Func<bool>? isAppRunning = null)
{
    private readonly string name = HistoryPipe.ValidateName(name);

    internal bool IsAvailable() => !OperatingSystem.IsWindows() || WindowsLocalPipe.Exists(name);

    public async Task<JsonObject?> Send(JsonObject request, CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
        if (!IsAvailable()) return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(HistoryPipe.Timeout);
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
            OperatingSystem.IsWindows() ? PipeOptions.Asynchronous : HistoryPipe.Options, TokenImpersonationLevel.Identification);
        try { await pipe.ConnectAsync(deadline.Token); }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return null; }
        if (OperatingSystem.IsWindows()) WindowsLocalPipe.CheckOwner(pipe);
        try
        {
            await HistoryPipe.Write(pipe, request, deadline.Token);
            return await HistoryPipe.Read(pipe, deadline.Token);
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return null; }
        catch (EndOfStreamException) { return null; }
    }

    /// <summary>True for an acknowledgement, false for a failed reload, or null when the app is closed.</summary>
    public async Task<bool?> Poke(CancellationToken stop = default)
    {
        if (!IsAvailable() && isAppRunning?.Invoke() != true) return null;
        var request = new JsonObject { ["reload"] = true };
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                if (await Send(request, stop) is { } reply && reply.ContainsKey("result") && reply["error"] is null)
                    return true;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
            if (attempt == 0) await Task.Delay(TimeSpan.FromMilliseconds(150), stop);
        }
        return false;
    }
}

[SupportedOSPlatform("windows")]
internal static class WindowsLocalPipe
{
    public static bool Exists(string name)
    {
        const int fileNotFound = 2;
        // A busy instance can still serve this request once the current client disconnects.
        return WaitNamedPipe(@"\\.\pipe\" + name, 1) || Marshal.GetLastWin32Error() != fileNotFound;
    }

    /// <summary>Refuses a pipe that another user made. PipeOptions.CurrentUserOnly compares the default owners
    /// of the two processes instead, and Git Bash changes that owner for the programs it starts.</summary>
    public static void CheckOwner(PipeStream pipe)
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User is not { } user || !user.Equals(pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier))))
            throw new UnauthorizedAccessException();
    }

    public static NamedPipeServerStream Create(string name)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new UnauthorizedAccessException();
        var security = new PipeSecurity();
        security.SetOwner(user);
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
        var descriptor = GCHandle.Alloc(security.GetSecurityDescriptorBinaryForm(), GCHandleType.Pinned);
        try
        {
            var attributes = new SecurityAttributes
            {
                Length = Marshal.SizeOf<SecurityAttributes>(),
                SecurityDescriptor = descriptor.AddrOfPinnedObject(),
            };
            const uint duplex = 3, firstInstance = 0x0008_0000, rejectRemoteClients = 8;
            // The managed constructor cannot set the remote-client mode. Use its current-user ACL model
            // and set PIPE_REJECT_REMOTE_CLIENTS atomically when the Windows pipe instance is created.
            var handle = CreateNamedPipe(@"\\.\pipe\" + name, duplex | firstInstance | (uint)PipeOptions.Asynchronous,
                rejectRemoteClients, 1, 0, 0, 0, ref attributes);
            try
            {
                if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle);
            }
            catch { handle.Dispose(); throw; }
        }
        finally { descriptor.Free(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr SecurityDescriptor;
        public int InheritHandle;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateNamedPipeW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafePipeHandle CreateNamedPipe(string name, uint openMode, uint pipeMode, uint maxInstances,
        uint outSize, uint inSize, uint timeout, ref SecurityAttributes attributes);

    [DllImport("kernel32.dll", EntryPoint = "WaitNamedPipeW", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WaitNamedPipe(string name, uint timeout);
}
