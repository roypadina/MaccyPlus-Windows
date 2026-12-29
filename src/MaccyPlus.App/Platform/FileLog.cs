using MaccyPlus.Core;

namespace MaccyPlus.App.Platform;

public sealed class FileLog(string directory) : ILog
{
    private readonly object gate = new();

    public static string DataDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaccyPlus");
    public static string DefaultDirectory => Path.Combine(DataDirectory, "logs");

    public void Info(string message) => Write("INFO", message);
    public void Error(string message) => Write("ERROR", message);

    private void Write(string level, string message)
    {
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(directory);
                var current = Path.Combine(directory, "maccyplus.log");
                if (File.Exists(current) && new FileInfo(current).Length >= 1_000_000)
                {
                    var previous = Path.Combine(directory, "maccyplus.1.log");
                    if (File.Exists(previous)) File.Move(previous, Path.Combine(directory, "maccyplus.2.log"), overwrite: true);
                    File.Move(current, previous, overwrite: true);
                }
                File.AppendAllText(current, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} {level} {message}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
