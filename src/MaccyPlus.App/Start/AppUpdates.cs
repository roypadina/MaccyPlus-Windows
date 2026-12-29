using System.Windows;
using System.Windows.Threading;
using MaccyPlus.Core;
using PadinaKit;

namespace MaccyPlus.App;

internal sealed class AppUpdates(Application app, KitApp kit, Func<string?> busyWith, Func<CancellationToken, Task> finishWork, Action quit)
    : IDisposable
{
    private UpdateWindow? window;
    private bool disposed;

    public Updater Updater { get; } = new(kit, KitStore.For(kit), UpdateWindow.Host(app, busyWith, finishWork, quit));

    public async Task Start(StartOptions options)
    {
        if (!options.Quiet) window = new(Updater);
        await ApplyOutcome(options);
        if (disposed) return;
        window ??= new(Updater);
        Updater.Start();
    }

    public async Task ApplyOutcome(StartOptions options)
    {
        var outcome = options.UpdateFailed is { } failed ? new UpdateOutcome(failed, true) :
            options.UpdatedFrom is { } previous ? new(previous, false) : null;
        if (outcome is null) return;
        var reopen = options.Quiet && window is not null;
        if (reopen)
        {
            window!.Dispose();
            window = null;
        }
        try
        {
            await Updater.ApplyOutcome(outcome);
            if (options.Quiet) await app.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        }
        finally
        {
            if (reopen && !disposed) window = new(Updater);
        }
    }

    public async Task Install()
    {
        await Updater.CheckNow();
        if (!disposed) await Updater.Install();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        window?.Dispose();
        Updater.Dispose();
    }
}
