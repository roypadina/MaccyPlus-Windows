using System.Diagnostics;

namespace MaccyPlus.Core;

/// <summary>The lock file stays in place so waiters always open the same file.</summary>
public sealed class FileLock : IDisposable
{
    private readonly FileStream stream;

    private FileLock(FileStream stream) => this.stream = stream;

    public static FileLock Take(string path, TimeSpan patience)
    {
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
            }
            catch (IOException) when (elapsed.Elapsed < patience)
            {
                var remaining = patience - elapsed.Elapsed;
                if (remaining > TimeSpan.Zero) Thread.Sleep(remaining < TimeSpan.FromMilliseconds(25) ? remaining : TimeSpan.FromMilliseconds(25));
            }
        }
    }

    /// <summary>Checks an existing Windows instance lock without creating it.</summary>
    public static bool IsHeld(string path)
    {
        try
        {
            using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33) { return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public void Dispose() => stream.Dispose();
}
