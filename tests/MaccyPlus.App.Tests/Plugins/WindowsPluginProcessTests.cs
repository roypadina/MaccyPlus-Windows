using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using MaccyPlus.App;
using MaccyPlus.Core;

namespace MaccyPlus.App.Tests;

public sealed class WindowsPluginProcessTests : IDisposable
{
    private const string Source = "https://plugins.example.com/marketplace.json";
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(12);
    private readonly string id = $"com.example.probe-{Guid.NewGuid():N}";
    private readonly string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        $"MaccyPlus-PluginData-Test-{Guid.NewGuid():N}");
    private readonly string installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs", $"MaccyPlus-Plugin-Test-{Guid.NewGuid():N}");

    [Fact]
    public async Task InstalledHostAnswersOnlyInsideItsAppContainerAndJob()
    {
        var host = InstallProgram("MaccyPlus.exe");
        Directory.CreateDirectory(data);
        using (var outside = Process.Start(new ProcessStartInfo(host, PluginHost.Argument)
               {
                   UseShellExecute = false,
                   CreateNoWindow = true,
               })!)
        {
            try
            {
                await outside.WaitForExitAsync().WaitAsync(Deadline);
                Assert.Equal(2, outside.ExitCode);
            }
            finally { if (!outside.HasExited) outside.Kill(); }
        }

        using var child = Start(host, PluginHost.Argument);
        var limits = child.InspectJob();
        Assert.True(limits.Assigned);
        Assert.Equal(0x2208u, limits.Flags & 0x2208u);
        Assert.Equal(1u, limits.Active);
        Assert.Equal((nuint)(256 * 1024 * 1024), limits.Memory);
        Assert.Equal(0xFFu, limits.Ui);

        await Task.Run(() =>
        {
            var request = JsonSerializer.SerializeToUtf8Bytes(new
            {
                entry = "main.js", script = "function matches(text) { return text === 'example'; }",
                function = "matches", condition = true, texts = new[] { "example", "other" },
            });
            Span<byte> prefix = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(prefix, request.Length);
            child.Input.Write(prefix);
            child.Input.Write(request);
            child.Input.Flush();
            child.Output.ReadExactly(prefix);
            var length = BinaryPrimitives.ReadInt32LittleEndian(prefix);
            Assert.InRange(length, 1, 1024);
            var bytes = new byte[length];
            child.Output.ReadExactly(bytes);
            using var reply = JsonDocument.Parse(bytes);
            Assert.Equal(new[] { true, false }, reply.RootElement.GetProperty("results").EnumerateArray()
                .Select(value => value.GetBoolean()));
        }).WaitAsync(Deadline);

        Assert.Null(child.ExitCode);
        using var process = Process.GetProcessById((int)child.Id);
        _ = process.SafeHandle;
        child.Dispose();
        await process.WaitForExitAsync().WaitAsync(Deadline);
    }

    [Fact]
    public async Task AChildCannotReadTheDataFolderWriteTheProgramFolderOrConnectToLoopback()
    {
        var probe = InstallProgram("MaccyPlus.App.Tests.exe");
        Directory.CreateDirectory(data);
        var dataFile = Path.Combine(data, "settings.json");
        var programFile = Path.Combine(installed, "probe.txt");
        File.WriteAllText(dataFile, "probe");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture);
        var args = new[] { WindowsSandboxProbe.Argument, dataFile, programFile, port };

        var start = new ProcessStartInfo(probe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using (var control = Process.Start(start)!)
        {
            try
            {
                var stdout = control.StandardOutput.ReadToEndAsync();
                await control.WaitForExitAsync().WaitAsync(Deadline);
                Assert.Equal(0, control.ExitCode);
                Assert.Equal(new WindowsSandboxProbe.Result(0, 0, 0),
                    JsonSerializer.Deserialize<WindowsSandboxProbe.Result>(await stdout));
            }
            finally { if (!control.HasExited) control.Kill(); }
        }
        using (await listener.AcceptTcpClientAsync().WaitAsync(Deadline)) { }
        File.Delete(programFile);

        using var child = Start(probe, string.Join(" ", args.Select(arg => $"\"{arg}\"")));
        using var reader = new StreamReader(child.Output);
        var report = await Task.Run(reader.ReadToEnd).WaitAsync(Deadline);
        Assert.True(child.WaitForExit((uint)Deadline.TotalMilliseconds));
        Assert.Equal(0u, child.ExitCode);
        var result = JsonSerializer.Deserialize<WindowsSandboxProbe.Result>(report);
        Assert.NotNull(result);
        Assert.Equal(5, result.DataRead);
        Assert.Equal(5, result.ProgramWrite);
        Assert.Contains(result.Loopback, new[] { (int)SocketError.AccessDenied, (int)SocketError.ConnectionRefused, (int)SocketError.TimedOut });
        Assert.False(listener.Pending());
        Assert.False(File.Exists(programFile));
    }

    [Fact]
    public void RefusesToLaunchWhenTheDataFolderAlreadyGrantsPackageAccess()
    {
        var program = InstallProgram("MaccyPlus.App.Tests.exe");
        var directory = Directory.CreateDirectory(data);
        var acl = directory.GetAccessControl();
        acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-15-2-1"),
            FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        directory.SetAccessControl(acl);
        Assert.Throws<IOException>(() => Start(program, WindowsSandboxProbe.Argument));
    }

    private WindowsPluginProcess Start(string program, string arguments) =>
        WindowsPluginProcess.Start(program, arguments, id, Source, data);

    private string InstallProgram(string executable)
    {
        var source = executable == "MaccyPlus.exe"
            ? Environment.GetEnvironmentVariable("MACCYPLUS_PROGRAM") ?? AppContext.BaseDirectory
            : AppContext.BaseDirectory;
        Directory.CreateDirectory(installed);
        foreach (var file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(installed, Path.GetFileName(file)), overwrite: true);
        var program = Path.Combine(installed, executable);
        Assert.True(File.Exists(program), $"Build or publish the {executable} apphost before running this test.");
        return program;
    }

    public void Dispose()
    {
        try { PluginAppContainer.Remove(PluginAppContainer.Name(id, Source)); }
        finally
        {
            Remove(installed);
            Remove(data);
        }

        // Windows lets go of a program's file a moment after its process has ended.
        static void Remove(string folder)
        {
            for (var attempt = 0; Directory.Exists(folder); attempt++)
            {
                try { Directory.Delete(folder, true); }
                catch (Exception e) when (attempt < 40 && e is (IOException or UnauthorizedAccessException)) { Thread.Sleep(50); }
            }
        }
    }
}
