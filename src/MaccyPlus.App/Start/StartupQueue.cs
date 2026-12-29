using MaccyPlus.Core;

namespace MaccyPlus.App;

internal sealed class StartupQueue(ILog log)
{
    private readonly Queue<StartOptions> waiting = new();
    private Func<StartOptions, Task>? handler;
    private bool draining;

    public void Post(StartOptions request)
    {
        if (request.Action == StartAction.Quit)
        {
            waiting.Clear();
            if (handler is { } receive)
            {
                _ = Dispatch(receive, request);
                return;
            }
        }
        waiting.Enqueue(request);
        Drain();
    }

    public void Ready(Func<StartOptions, Task> receive)
    {
        handler = receive;
        Drain();
    }

    private async void Drain()
    {
        if (draining || handler is not { } receive) return;
        draining = true;
        try
        {
            while (waiting.TryDequeue(out var request)) await Dispatch(receive, request);
        }
        finally { draining = false; }
    }

    private async Task Dispatch(Func<StartOptions, Task> receive, StartOptions request)
    {
        try { await receive(request); }
        catch (Exception e) when (e is not OutOfMemoryException) { log.Error($"Start request failed ({e.GetType().Name})."); }
    }
}
