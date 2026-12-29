using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using MaccyPlus.Core;

namespace MaccyPlus.App;

/// <summary>App startup dispatch and the only production launcher for JavaScript packages.</summary>
internal static class WindowsPluginHost
{
    internal static PluginLaunch Launcher(string dataDirectory) => (id, source) =>
        WindowsPluginProcess.Start(Environment.ProcessPath ?? throw new InvalidOperationException("No app executable."),
            PluginHost.Argument, id, source, dataDirectory);

    internal static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args.Length == 0 || args[0] != PluginHost.Argument) return false;
        exitCode = 2;
        if (args.Length != 1) return true;

        using var identity = WindowsIdentity.GetCurrent();
        if (!GetTokenInformation(identity.AccessToken, 29 /* TokenIsAppContainer */, out var isolated, sizeof(int), out _)
            || isolated == 0 || !IsProcessInJob(GetCurrentProcess(), IntPtr.Zero, out var assigned) || !assigned)
            return true;
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        exitCode = PluginHost.Run(input, output);
        return true;
    }

    [DllImport("advapi32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind,
        out int data, uint length, out uint returnedLength);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessInJob(IntPtr process, IntPtr job, [MarshalAs(UnmanagedType.Bool)] out bool assigned);
}
