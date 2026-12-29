using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MaccyPlus.App.Platform;

internal static class PowerShellCommand
{
    internal static async Task Run(string script, string text, CancellationToken stop, TimeSpan? limit = null)
    {
        stop.ThrowIfCancellationRequested();
        var executable = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        var command = new StringBuilder($"\"{executable}\" -NoProfile -NonInteractive -EncodedCommand ");
        command.Append(Convert.ToBase64String(Encoding.Unicode.GetBytes(
            "[Console]::InputEncoding = [System.Text.UTF8Encoding]::new($false);\n" + script)));
        if (command.Length >= 32_767) throw new ArgumentException("The PowerShell script is too long.", nameof(script));

        using var input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        using var output = File.OpenHandle(@"\\.\NUL", FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        Check(SetHandleInformation(output, 1, 1));
        using var job = CreateJobObject(0, null);
        Check(!job.IsInvalid);
        var processInfo = Start(executable, command, input.ClientSafePipeHandle, output, job);
        using var process = new SafeProcessHandle(processInfo.Process, ownsHandle: true);
        using var thread = new SafeWaitHandle(processInfo.Thread, ownsHandle: true);
        input.DisposeLocalCopyOfClientHandle();
        using var exited = new EventWaitHandle(false, EventResetMode.ManualReset)
        {
            SafeWaitHandle = new SafeWaitHandle(process.DangerousGetHandle(), ownsHandle: false),
        };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(limit ?? TimeSpan.FromSeconds(60));

        var processExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = ThreadPool.RegisterWaitForSingleObject(exited, (_, _) => processExited.TrySetResult(),
            null, Timeout.InfiniteTimeSpan, executeOnlyOnce: true);
        Task? write = null;
        var finished = false;
        try
        {
            Check(ResumeThread(thread) != uint.MaxValue);
            write = WriteInput(input, text);
            await Task.WhenAll(write, processExited.Task).WaitAsync(deadline.Token);
            Check(GetExitCodeProcess(process, out var exitCode));
            finished = true;
            if (exitCode != 0) throw new InvalidOperationException("The PowerShell command failed.");
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            throw new TimeoutException("The PowerShell command took too long.");
        }
        finally
        {
            registration.Unregister(null);
            if (!finished)
            {
                TerminateJobObject(job, 1);
                if (write is not null)
                {
                    try { await write.WaitAsync(TimeSpan.FromSeconds(2)); }
                    catch (TimeoutException) { }
                }
            }
        }
    }

    private static async Task WriteInput(AnonymousPipeServerStream stream, string text)
    {
        try { await stream.WriteAsync(Encoding.UTF8.GetBytes(text)); }
        catch (IOException) { } // A command can exit without consuming stdin.
        finally { stream.Dispose(); }
    }

    private static unsafe ProcessInfo Start(string executable, StringBuilder command, SafePipeHandle input,
        SafeFileHandle output, SafeFileHandle job)
    {
        nuint bytes = 0;
        InitializeProcThreadAttributeList(0, 2, 0, ref bytes);
        var attributes = Marshal.AllocHGlobal(checked((int)bytes));
        try
        {
            Check(InitializeProcThreadAttributeList(attributes, 2, 0, ref bytes));
            try
            {
                var handles = stackalloc nint[] { input.DangerousGetHandle(), output.DangerousGetHandle() };
                var jobHandle = job.DangerousGetHandle();
                Check(UpdateProcThreadAttribute(attributes, 0, 0x00020002, (nint)handles, (nuint)(2 * IntPtr.Size), 0, 0));
                // Assign the job at creation, before any child can be spawned.
                Check(UpdateProcThreadAttribute(attributes, 0, 0x0002000D, (nint)(&jobHandle), (nuint)IntPtr.Size, 0, 0));
                var startup = new StartupInfoEx
                {
                    Startup = new() { Size = Marshal.SizeOf<StartupInfoEx>(), Flags = 0x100,
                        Input = handles[0], Output = handles[1], Error = handles[1] },
                    Attributes = attributes,
                };
                const uint createSuspended = 0x00000004, extendedStartupInfo = 0x00080000, noWindow = 0x08000000;
                Check(CreateProcess(executable, command, 0, 0, true, createSuspended | extendedStartupInfo | noWindow, 0,
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ref startup, out var process));
                GC.KeepAlive(input);
                GC.KeepAlive(output);
                GC.KeepAlive(job);
                return process;
            }
            finally { DeleteProcThreadAttributeList(attributes); }
        }
        finally { Marshal.FreeHGlobal(attributes); }
    }

    private static void Check(bool ok)
    {
        if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not run the PowerShell command.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public nint Reserved, Desktop, Title;
        public uint X, Y, XSize, YSize, XChars, YChars, Fill, Flags;
        public ushort Show, ReservedSize;
        public nint ReservedData, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)] private struct StartupInfoEx { public StartupInfo Startup; public nint Attributes; }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInfo { public nint Process, Thread; public uint Id, ThreadId; }

    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetHandleInformation(SafeFileHandle file, uint mask, uint flags);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateJobObject(nint attributes, string? name);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateJobObject(SafeFileHandle job, uint code);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InitializeProcThreadAttributeList(nint list, int count, uint flags, ref nuint size);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateProcThreadAttribute(nint list, uint flags, nuint attribute, nint value, nuint size, nint previous, nint returned);
    [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcess(string application, StringBuilder command, nint processAttributes, nint threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inherit, uint flags, nint environment, string directory, ref StartupInfoEx startup, out ProcessInfo process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(SafeWaitHandle thread);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint code);
}
