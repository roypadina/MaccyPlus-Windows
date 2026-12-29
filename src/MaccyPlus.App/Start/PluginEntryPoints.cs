using System.Reflection;
using MaccyPlus.Core;

namespace MaccyPlus.App;

internal static class PluginEntryPoints
{
    // Part C supplies these entry points when the two worktrees are integrated.
    public static int RunHost()
    {
        var host = typeof(StartOptions).Assembly.GetType("MaccyPlus.Core.PluginHost") ??
            typeof(StartOptions).Assembly.GetType("MaccyPlus.Core.Plugins.PluginHost");
        var run = host?.GetMethod("Run", [typeof(Stream), typeof(Stream)]);
        if (run is null) return 1;
        var dispatch = run.CreateDelegate<Func<Stream, Stream, int>>();
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        return dispatch(input, output);
    }

    public static void Cleanup()
    {
        var containers = typeof(PluginEntryPoints).Assembly.GetType("MaccyPlus.App.PluginAppContainer") ??
            typeof(PluginEntryPoints).Assembly.GetType("MaccyPlus.App.Plugins.PluginAppContainer");
        containers?.GetMethod("RemoveAll", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.Invoke(null, null);
    }
}
