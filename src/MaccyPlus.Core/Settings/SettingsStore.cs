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
    private volatile Snapshot snapshot = new(new(), false);
    private sealed record Snapshot(AppSettings Settings, bool Broken);

    public SettingsStore(string folder, ILog log)
    {
        this.folder = folder;
        this.log = log;
        path = Path.Combine(folder, "settings.json");
        Reload();
    }

    public AppSettings Current => snapshot.Settings;
    public bool Broken => snapshot.Broken;
    public event Action? Changed;

    public bool Reload() => Apply();
    public bool Update(Func<AppSettings, AppSettings> update) => Apply(update);
    public bool Repair() => Apply(repair: true);

    private bool Apply(Func<AppSettings, AppSettings>? update = null, bool repair = false)
    {
        bool changed;
        bool success;
        lock (gate)
        {
            var previous = snapshot;
            var read = false;
            try
            {
                Directory.CreateDirectory(folder);
                using var fileLock = FileLock.Take(path + ".lock", update is null && !repair ? ReadWait : LockWait);
                var (document, fromDisk, broken, primary) = Read();
                snapshot = new(fromDisk, broken);
                read = true;
                if (repair || update is not null && !broken)
                {
                    var settings = (update?.Invoke(fromDisk) ?? fromDisk).Normalize();
                    var fields = JsonSerializer.SerializeToNode(settings, Json)!.AsObject();
                    var bytes = JsonSerializer.SerializeToUtf8Bytes(Merge(document, fields), Json);
                    if (primary)
                        AtomicFile.Write(path + ".bak", JsonSerializer.SerializeToUtf8Bytes(document, Json));
                    else if (document is null)
                        AtomicFile.Write(path + ".bak", bytes);
                    AtomicFile.Write(path, bytes);
                    snapshot = new(settings, false);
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
        }
        if (changed) Changed?.Invoke();
        return success;
    }

    private (JsonObject? Document, AppSettings Settings, bool Broken, bool Primary) Read()
    {
        var main = ReadFile(path);
        if (main.Document is not null) return (main.Document, main.Settings!, false, true);
        var backup = ReadFile(path + ".bak");
        if (main.Exists)
        {
            ArchiveInvalid();
            log.Error("Settings file contains invalid data.");
        }
        if (backup.Document is not null) return (backup.Document, backup.Settings!, false, false);
        var broken = main.Exists || backup.Exists || File.Exists(path + ".invalid");
        return (null, new(), broken, false);
    }

    private void ArchiveInvalid()
    {
        var invalid = path + ".invalid";
        if (File.Exists(invalid)) invalid += "." + Guid.NewGuid().ToString("N");
        try { File.Move(path, invalid); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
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
