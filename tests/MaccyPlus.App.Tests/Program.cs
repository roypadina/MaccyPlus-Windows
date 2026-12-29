namespace MaccyPlus.App.Tests;

internal static class Program
{
    // VSTest loads the assembly; part C's sandbox probes start this program directly.
    [STAThread]
    private static int Main(string[] args) => WindowsSandboxProbe.TryRun(args, out var exitCode) ? exitCode : 0;
}
