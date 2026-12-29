using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace MaccyPlus.Core;

public sealed class SettingsStore
{
    private static readonly TimeSpan LockWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ReadWait = TimeSpan.FromMilliseconds(75);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
        WriteIndented = true
    };

    private readonly string folder;
    private readonly string path;
    private readonly ILog log;
    private readonly object gate = new();
    private (FileStamp Main, FileStamp Backup) stamp;
    private volatile Snapshot snapshot = new(new(), false);
    private sealed record Snapshot(AppSettings Settings, bool Broken, AppSettings? SessionSettings = null)
    {
        public Snapshot Replace(AppSettings settings, bool broken) =>
            new(settings, broken, SessionSettings is null ? null : Paused(settings));
    }

    public SettingsStore(string folder, ILog log)
    {
        this.folder = folder;
        this.log = log;
        path = Path.Combine(folder, "settings.json");
        Reload();
    }

    public AppSettings Current
    {
        get
        {
            var current = snapshot;
            return current.SessionSettings ?? current.Settings;
        }
    }

    public bool PausedForSession => snapshot.SessionSettings is not null;

    public void PauseForSession()
    {
        lock (gate)
        {
            if (snapshot.SessionSettings is not null) return;
            snapshot = snapshot with { SessionSettings = Paused(snapshot.Settings) };
        }
        Changed?.Invoke();
    }

    private static AppSettings Paused(AppSettings settings) => settings with { IgnoreEvents = true, IgnoreOnlyNextEvent = false };

    public bool Broken => snapshot.Broken;
    public string? IgnorePatternProblem => CopyFilter.HasInvalidPatterns(Current)
        ? "An invalid ignore pattern could not be applied. Review Regular expressions in the Ignore settings."
        : null;
    public event Action? Changed;

    public bool Reload() => Apply();
    public bool ReloadIfChanged() => Apply(onlyIfChanged: true);

    /// <summary>Schedule watcher reloads on the thread that owns the settings subscribers.</summary>
    public IDisposable? Watch(Action<Action> schedule)
    {
        try { return new FileChangeWatcher(path, () => schedule(() => Reload())); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            log.Error($"Settings could not be watched ({ex.GetType().Name}).");
            return null;
        }
    }

    public AppSettings ReadForQuit()
    {
        if (!Reload())
        {
            Thread.Sleep(ReadWait);
            Reload();
        }
        return Current;
    }
    public bool Update(Func<AppSettings, AppSettings> update) => Apply(update);
    public bool Repair() => Apply(repair: true);

    private bool Apply(Func<AppSettings, AppSettings>? update = null, bool repair = false, bool onlyIfChanged = false)
    {
        bool changed;
        bool success;
        lock (gate)
        {
            var previous = snapshot;
            var read = false;
            try
            {
                var nextStamp = (FileStamp.Read(path), FileStamp.Read(path + ".bak"));
                if (onlyIfChanged && !previous.Broken && stamp == nextStamp) return true;
                Directory.CreateDirectory(folder);
                using var fileLock = FileLock.Take(path + ".lock", update is null && !repair ? ReadWait : LockWait);
                var (document, fromDisk, broken, primary) = Read(repair);
                stamp = nextStamp;
                snapshot = previous.Replace(broken ? previous.Settings : fromDisk, broken);
                read = true;
                if (repair && broken || update is not null && !broken)
                {
                    var settings = (repair ? Paused(new()) : update!(fromDisk)).Normalize();
                    var fields = JsonSerializer.SerializeToNode(settings, Json)!.AsObject();
                    var bytes = JsonSerializer.SerializeToUtf8Bytes(Merge(document, fields), Json);
                    if (primary)
                        AtomicFile.Write(path + ".bak", JsonSerializer.SerializeToUtf8Bytes(document, Json));
                    else if (document is null)
                        AtomicFile.Write(path + ".bak", bytes);
                    AtomicFile.Write(path, bytes);
                    stamp = (FileStamp.Read(path), FileStamp.Read(path + ".bak"));
                    snapshot = previous.Replace(settings, false);
                }
                success = !snapshot.Broken;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                log.Error($"Settings operation failed ({ex.GetType().Name}).");
                if (!read) snapshot = previous with { Broken = true };
                success = false;
            }
            changed = previous.Broken != snapshot.Broken ||
                !JsonNode.DeepEquals(JsonSerializer.SerializeToNode(previous.Settings, Json),
                                     JsonSerializer.SerializeToNode(snapshot.Settings, Json));
            if (!changed) snapshot = previous;
        }
        if (changed) Changed?.Invoke();
        return success;
    }

    private (JsonObject? Document, AppSettings Settings, bool Broken, bool Primary) Read(bool repair)
    {
        var main = ReadFile(path);
        if (main.Document is not null) return (main.Document, main.Settings!, false, true);
        var backup = ReadFile(path + ".bak");
        if (main.Exists)
        {
            ArchiveInvalid(path, required: repair);
            log.Error("Settings file contains invalid data.");
        }
        if (backup.Document is not null) return (backup.Document, backup.Settings!, false, false);
        var backupPath = path + ".bak";
        var broken = main.Exists || backup.Exists || File.Exists(path + ".invalid") || File.Exists(backupPath + ".invalid");
        if (repair && backup.Exists) ArchiveInvalid(backupPath, required: true);
        return (null, new(), broken, false);
    }

    private void ArchiveInvalid(string file, bool required)
    {
        var invalid = file + ".invalid";
        if (File.Exists(invalid)) invalid += "." + Guid.NewGuid().ToString("N");
        try { File.Move(file, invalid); }
        catch (Exception ex) when (!required && ex is (IOException or UnauthorizedAccessException))
        {
            log.Error($"Could not preserve the unreadable settings file ({ex.GetType().Name}).");
        }
    }

    private static (bool Exists, JsonObject? Document, AppSettings? Settings) ReadFile(string file)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var document = JsonNode.Parse(File.ReadAllBytes(file)) as JsonObject ?? throw new JsonException();
                var settings = document.Deserialize<AppSettings>(Json) ?? throw new JsonException();
                return (true, document, settings.Normalize());
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                return (false, null, null);
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException)
            {
                return (true, null, null);
            }
            catch (Exception ex) when (attempt < 2 && ex is (IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(25);
            }
        }
    }

    private static JsonObject Merge(JsonObject? previous, JsonObject fields)
    {
        var merged = previous?.DeepClone().AsObject() ?? new JsonObject();
        foreach (var field in fields) merged[field.Key] = field.Value?.DeepClone();
        return merged;
    }
}
