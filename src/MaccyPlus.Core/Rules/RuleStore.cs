using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MaccyPlus.Core;

public sealed class RuleStore : IDisposable
{
    private readonly string path;
    private readonly ISecrets secrets;
    private readonly ILog log;
    private readonly object gate = new();
    private readonly FileChangeWatcher? watcher;
    private JsonArray rows = [];
    private RuleSnapshot current = new([], null);
    private FileStamp stamp;
    private bool retry, disposed;

    internal sealed record RuleSnapshot(IReadOnlyList<ActionRule> Rules, string? Problem);

    public RuleStore(string folder, IProtector protector, ILog log, bool watch = true)
    {
        path = Path.Combine(folder, "rules.json");
        secrets = new Secrets(protector);
        this.log = log;
        Reload();
        if (watch)
        {
            try
            {
                watcher = new(path, Reload);
                Reload(onlyIfChanged: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                log.Error("Rule file changes could not be watched.");
            }
        }
    }

    /// <summary>May be raised on any thread.</summary>
    public event Action? Changed;
    public string? Problem { get { lock (gate) return current.Problem; } }
    /// <summary>A cached snapshot. Treat rule parameters in this snapshot as read-only.</summary>
    public IReadOnlyList<ActionRule> Rules { get { lock (gate) return current.Rules; } }

    public void Reload() => Reload(onlyIfChanged: false);

    internal RuleSnapshot ReadForRun()
    {
        Reload(onlyIfChanged: true);
        lock (gate) return current;
    }

    internal Task<ActionOutcome>? StartIfCurrent(RuleSnapshot expected, Func<Task<ActionOutcome>> run)
    {
        Reload(onlyIfChanged: true);
        lock (gate) return ReferenceEquals(current, expected) && !disposed ? run() : null;
    }

    private void Reload(bool onlyIfChanged)
    {
        bool changed;
        lock (gate)
        {
            if (disposed) return;
            try
            {
                if (onlyIfChanged && !retry && stamp == FileStamp.Read(path)) return;
                using var locked = OpenLock();
                changed = ReadLatest();
            }
            catch (Exception e) when (StorageProblem(e))
            {
                changed = ReadFailed(e);
            }
        }
        if (changed) Changed?.Invoke();
    }

    public void Update(Action<List<ActionRule>> edit) => UpdateJson(source =>
    {
        var rules = RuleJson.Decode(source).ToList();
        edit(rules);
        return new JsonArray(rules.Select(rule => RuleJson.Encode(rule, source.OfType<JsonObject>().FirstOrDefault(
            row => Guid.TryParse(RuleJson.Text(row, "id"), out var id) && id == rule.Id))).ToArray<JsonNode?>());
    });

    internal JsonArray Snapshot()
    {
        lock (gate)
        {
            if (current.Problem is { } problem) throw new ActionException(problem);
            return (JsonArray)rows.DeepClone();
        }
    }

    internal JsonArray UpdateJson(Func<JsonArray, JsonArray> edit)
    {
        var changed = false;
        try
        {
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                using var locked = OpenLock();
                try { changed = ReadLatest(); }
                catch (Exception e) when (StorageProblem(e))
                {
                    changed = ReadFailed(e);
                    throw new ActionException(current.Problem!);
                }
                var next = RuleJson.Normalize(edit((JsonArray)rows.DeepClone()));
                ProtectSecrets(next);
                Save(next);
                changed |= SetRows(next, null);
                return (JsonArray)next.DeepClone();
            }
        }
        finally { if (changed) Changed?.Invoke(); }
    }

    private bool ReadLatest()
    {
        stamp = FileStamp.Read(path);
        var loaded = Read();
        retry = false;
        return SetRows(loaded, null);
    }

    private bool ReadFailed(Exception error)
    {
        retry = error is IOException or UnauthorizedAccessException;
        var changed = SetRows([], error is DamagedRules or ActionException ? error.Message : "Rules could not be read");
        if (changed) log.Error("Rules could not be loaded.");
        return changed;
    }

    private bool SetRows(JsonArray next, string? problem)
    {
        var changed = !JsonNode.DeepEquals(rows, next);
        if (!changed && current.Problem == problem) return false;
        if (changed) rows = next;
        current = new(changed ? RuleJson.Decode(next) : current.Rules, problem);
        return true;
    }

    private FileStream OpenLock()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return RuleFiles.Lock(path);
    }

    private JsonArray Read()
    {
        string text;
        try { text = File.ReadAllText(path); }
        catch (FileNotFoundException)
        {
            if (File.Exists(path + ".invalid")) throw new DamagedRules();
            var presets = new JsonArray(Presets().Select(rule => RuleJson.Encode(rule)).ToArray<JsonNode?>());
            Save(presets);
            return presets;
        }

        JsonArray result;
        JsonArray raw;
        try
        {
            raw = JsonNode.Parse(text) as JsonArray ?? throw new JsonException();
            result = RuleJson.Normalize((JsonArray)raw.DeepClone());
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or ArgumentException or ActionException)
        {
            var quarantine = path + ".invalid";
            for (var i = 1; File.Exists(quarantine); i++) quarantine = path + ".invalid." + i;
            File.Move(path, quarantine);
            stamp = default;
            throw new DamagedRules();
        }
        ProtectSecrets(result);
        if (!JsonNode.DeepEquals(result, raw)) Save(result);
        return result;
    }

    private void ProtectSecrets(JsonArray rules)
    {
        foreach (var rule in rules.OfType<JsonObject>())
        foreach (var action in rule["actions"]!.AsArray().OfType<JsonObject>())
        {
            if (RuleJson.Text(action, "provider") != BuiltinProviders.NtfyId) continue;
            var parameters = action["params"]!.AsObject();
            var server = NtfyProvider.RoutingText(parameters, "server");
            var username = NtfyProvider.RoutingText(parameters, "username");
            if (!parameters.ContainsKey("password") || parameters["password"] is null) continue;
            var value = RuleJson.Text(parameters, "password") ?? throw new ActionException("The ntfy password must be text");
            if (value.Length > 0 && !Secrets.IsReference(value))
                parameters["password"] = secrets.Protect(value, server, username);
        }
    }

    private void Save(JsonArray value)
    {
        RuleFiles.Write(path, JsonSerializer.SerializeToUtf8Bytes(value, RuleJson.Options));
        stamp = FileStamp.Read(path);
    }

    public void Dispose()
    {
        lock (gate) disposed = true;
        watcher?.Dispose();
    }

    private static bool StorageProblem(Exception e) =>
        e is IOException or UnauthorizedAccessException or CryptographicException or ActionException or DamagedRules;

    private sealed class DamagedRules() : Exception("Rules are damaged. Restore rules.json to use rules again");

    public static IReadOnlyList<ActionRule> Presets() =>
    [
        Preset("Open links", "url", new() { Provider = "builtin.openURL" }, Search()),
        Preset("Email address", "email", new ActionConfig { Provider = "builtin.openURL" }),
        Preset("Search selected text", "text", Search()),
        new()
        {
            Name = "Unwrap terminal command",
            Conditions = [new() { Provider = "com.maccyplus.terminal-source" }, new() { Provider = "com.maccyplus.soft-wrap" }],
            Actions = [new() { Provider = "com.maccyplus.unwrap" }],
            AutoRunDefault = true,
        },
    ];

    private static ActionRule Preset(string name, string kind, params ActionConfig[] actions) =>
        new() { Name = name, Conditions = [new() { Provider = "builtin.kind", Params = new() { ["kind"] = kind } }], Actions = actions };

    private static ActionConfig Search() =>
        new() { Provider = "builtin.webSearch", Params = new() { ["template"] = BuiltinProviders.GoogleSearch } };
}
