using System.Media;
using MaccyPlus.Core;
using Microsoft.Toolkit.Uwp.Notifications;

namespace MaccyPlus.App.Platform;

public sealed class Notices(ILog log) : INotices
{
    public void Show(string text)
    {
        try { new ToastContentBuilder().AddText("MaccyPlus").AddText(text).Show(); }
        catch (Exception e) when (e is not OutOfMemoryException) { log.Error($"Notification failed ({e.GetType().Name})."); }
    }

    public void Beep() => SystemSounds.Beep.Play();

    internal void Listen(Action activated) => Task.Run(() =>
    {
        try { ToastNotificationManagerCompat.OnActivated += _ => activated(); }
        catch (Exception e) when (e is not OutOfMemoryException) { log.Error($"Notifications unavailable ({e.GetType().Name})."); }
    }).GetAwaiter().GetResult();
}
