using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MaccyPlus.Core;

public sealed class RuleStore
{
    private readonly string path;
    private readonly ISecrets secrets;
    private readonly ILog log;
    private readonly object gate = new();
    private JsonArray rows = [];

    public RuleStore(string folder, IProtector protector, ILog log)
    {
        path = Path.Combine(folder, "rules.json");
        secrets = new Secrets(protector);
        this.log = log;
        Reload();
    }

    public event Action? Changed;
    public string? Problem { get; private set; }
    public IReadOnlyList<ActionRule> Rules { get { lock (gate) return RuleJson.Decode(rows); } }

    public void Reload()
    {
        bool changed;
        lock (gate)
        {
            var before = Problem;
            JsonArray next;
            try
            {
                using var fileLock = OpenLock();
                next = Read();
            }
            catch (Exception e) when (StorageProblem(e))
            {
                next = [];
                Problem = e is DamagedRules ? e.Message : "Rules could not be read";
                log.Error("Rules could not be loaded.");
            }
            changed = before != Problem || !JsonNode.DeepEquals(rows, next);
            rows = next;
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
            if (Problem is { } problem) throw new ActionException(problem);
            return (JsonArray)rows.DeepClone();
        }
    }

    internal JsonArray UpdateJson(Func<JsonArray, JsonArray> edit)
    {
        JsonArray next;
        lock (gate)
        {
            using var fileLock = OpenLock();
            JsonArray latest;
            try { latest = Read(); }
            catch (Exception e) when (StorageProblem(e))
            {
                rows = [];
                Problem = e is DamagedRules ? e.Message : "Rules could not be read";
                throw new ActionException(Problem);
            }
            next = RuleJson.Normalize(edit(latest));
            ProtectSecrets(next);
            Save(next);
            rows = next;
        }
        Changed?.Invoke();
        return (JsonArray)next.DeepClone();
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
            Problem = null;
            return presets;
        }

        JsonArray result;
        JsonArray raw;
        try
        {
            raw = JsonNode.Parse(text) as JsonArray ?? throw new JsonException();
            result = RuleJson.Normalize((JsonArray)raw.DeepClone());
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or ArgumentException)
        {
            var quarantine = path + ".invalid";
            for (var i = 1; File.Exists(quarantine); i++) quarantine = path + ".invalid." + i;
            File.Move(path, quarantine);
            throw new DamagedRules();
        }
        ProtectSecrets(result);
        if (!JsonNode.DeepEquals(result, raw)) Save(result);
        Problem = null;
        return result;
    }

    private void ProtectSecrets(JsonArray rules)
    {
        foreach (var rule in rules.OfType<JsonObject>())
        foreach (var action in rule["actions"]!.AsArray().OfType<JsonObject>())
        {
            if (RuleJson.Text(action, "provider") != "builtin.ntfy") continue;
            var parameters = action["params"]!.AsObject();
            if (!parameters.ContainsKey("password") || parameters["password"] is null) continue;
            var value = RuleJson.Text(parameters, "password") ?? throw new ActionException("The ntfy password must be text");
            if (value.Length > 0 && !Secrets.IsReference(value))
                parameters["password"] = secrets.Protect(value, RuleJson.Text(parameters, "server"), RuleJson.Text(parameters, "username"));
        }
    }

    private void Save(JsonArray value) => RuleFiles.Write(path, JsonSerializer.SerializeToUtf8Bytes(value, RuleJson.Options));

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
