using System.Diagnostics;

namespace MaccyPlus.Core;

internal readonly record struct FileStamp(DateTime LastWrite, DateTime Created, long Length)
{
    public static FileStamp Read(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? new(file.LastWriteTimeUtc, file.CreationTimeUtc, file.Length) : default;
    }
}

internal sealed class FileChangeWatcher : IDisposable
{
    private static readonly TimeSpan QuietTime = TimeSpan.FromMilliseconds(200);
    private readonly object gate = new();
    private readonly FileSystemWatcher watcher;
    private readonly Timer timer;
    private readonly Action reload;
    private long lastChange;
    private bool disposed;

    public FileChangeWatcher(string path, Action reload)
    {
        this.reload = reload;
        watcher = new(Path.GetDirectoryName(path)!, Path.GetFileName(path))
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
        };
        watcher.Changed += (_, _) => Schedule();
        watcher.Created += (_, _) => Schedule();
        watcher.Deleted += (_, _) => Schedule();
        watcher.Renamed += (_, _) => Schedule();
        watcher.Error += (_, _) => Schedule();
        timer = new(_ => OnTimer());
        try { watcher.EnableRaisingEvents = true; }
        catch
        {
            watcher.Dispose();
            timer.Dispose();
            throw;
        }
    }

    private void Schedule()
    {
        lock (gate)
        {
            if (disposed) return;
            lastChange = Stopwatch.GetTimestamp();
            timer.Change(QuietTime, Timeout.InfiniteTimeSpan);
        }
    }

    private void OnTimer()
    {
        lock (gate)
        {
            if (disposed || Stopwatch.GetElapsedTime(lastChange) < QuietTime) return;
        }
        reload();
    }

    public void Dispose()
    {
        lock (gate) disposed = true;
        watcher.Dispose();
        timer.Dispose();
    }
}
