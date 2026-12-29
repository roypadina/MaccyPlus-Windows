using MaccyPlus.App.Platform;
using MaccyPlus.Core;
using Microsoft.Toolkit.Uwp.Notifications;
using PadinaKit;

namespace MaccyPlus.App;

internal static class Cleanup
{
    public static int Run(ILog log)
    {
        var problems = new List<string>();
        foreach (var (remove, problem) in new (Action, string)[]
        {
            (SignIn().TurnOff, "Could not turn off start at sign-in."),
            (PluginAppContainer.RemoveAll, "Could not remove the plugin containers."),
            (ToastNotificationManagerCompat.Uninstall, "Could not remove Windows notification registration."),
        })
        {
            try { remove(); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                problems.Add(problem);
                log.Error($"Cleanup failed ({e.GetType().Name}).");
            }
        }
        if (problems.Count == 0) return 0;
        try
        {
            Directory.CreateDirectory(FileLog.DataDirectory);
            File.WriteAllLines(Path.Combine(FileLog.DataDirectory, "uninstall-problem.txt"), problems);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return 1;
    }

    public static SignInStart SignIn() => new("MaccyPlus", Environment.ProcessPath!, "--background");
}
