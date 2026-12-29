using System.Windows;
using MaccyPlus.Core;
using PadinaKit;

namespace MaccyPlus.App;

// Part E supplies the application state and popup.
internal sealed class AppModel(Application app, KitApp kit, ILog log) : IDisposable
{
    private Action? stopTaking;
    public bool IsEnding { get; private set; }
    public KitApp Kit { get; } = kit;
    public ILog Log { get; } = log;
    public string? BusyWith => null;
    public Task FinishWork(CancellationToken stop) => Task.CompletedTask;

    public Task Start(StartOptions options, Action stopAccepting)
    {
        stopTaking = stopAccepting;
        HandleStart(options);
        return Task.CompletedTask;
    }

    public void HandleStart(StartOptions options)
    {
        if (options.Action == StartAction.Quit) Quit();
    }

    public void Quit()
    {
        EndSession();
        app.Shutdown();
    }

    public void EndSession()
    {
        if (IsEnding) return;
        IsEnding = true;
        stopTaking?.Invoke();
    }

    public void Dispose() => EndSession();
}
