using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace MaccyPlus.Core;

/// <summary>Gives the command line the app's own settings files. The locks are the app's: neither loses the other's change.</summary>
public sealed class SettingsBridge(string folder, ILog log)
{
    // Match the settings.json naming policy and enum representation.
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };
    private static readonly JsonObject Defaults = Preferences(new());
    private readonly Lazy<SettingsStore> storage = new(() => new(folder, log));
    private SettingsStore Store => storage.Value;
    private readonly MarketplaceStore plugins = new(folder);

    public CommandSettings Read()
    {
        ReadCurrent();
        PluginSettings state;
        using (plugins.Lock()) state = plugins.ReadSettings();
        var registry = new ProviderRegistry();
        using var manager = new PluginManager(registry, plugins, (_, _) => false, watch: false);
        manager.Reload();
        return Settings(state) with
        {
            PluginProviders = [.. registry.Conditions.Select(provider => provider.Descriptor),
                .. registry.Actions.Select(provider => provider.Descriptor)],
        };
    }

    public void Update(Func<CommandSettings, CommandSettings> edit)
    {
        using var locked = plugins.Lock();
        var state = plugins.ReadSettings();
        ReadCurrent();
        var before = Settings(state);
        var after = edit(before);
        if (!after.TerminalApps.SequenceEqual(before.TerminalApps) &&
            !Store.Update(s => s with { TerminalApps = [.. after.TerminalApps] }))
            throw new ActionException("The settings could not be saved.");
        if (after.Disabled.SequenceEqual(before.Disabled) && after.LocalFolders.SequenceEqual(before.LocalFolders)) return;
        plugins.WriteSettings(new()
        {
            Marketplaces = state.Marketplaces, Grants = state.Grants, LocalFolders = [.. after.LocalFolders.Select(Path.GetFullPath)],
            Disabled = new(after.Disabled, StringComparer.OrdinalIgnoreCase),
        });
    }

    private CommandSettings Settings(PluginSettings state) => new()
    {
        TerminalApps = Store.Current.TerminalApps, Disabled = [.. state.Disabled], LocalFolders = state.LocalFolders,
        Marketplaces = plugins.Addresses(state).Select(url => url.AbsoluteUri).ToArray(),
    };

    public JsonObject ListSettings() => Preferences(ReadCurrent());

    public JsonNode? GetSetting(string key)
    {
        CheckKey(key);
        return ListSettings()[key];
    }

    public JsonNode? SetSetting(string key, string value)
    {
        CheckKey(key);
        JsonNode? parsed;
        try { parsed = JsonNode.Parse(value); }
        catch (JsonException) { parsed = JsonValue.Create(value); }
        return SaveSetting(key, parsed);
    }

    public JsonNode? ResetSetting(string key)
    {
        CheckKey(key);
        return SaveSetting(key, Defaults[key]);
    }

    private JsonNode? SaveSetting(string key, JsonNode? value)
    {
        var shortcut = key is "popup" or "pin" or "delete" or "togglePreview" or "runDefaultAction";
        if (shortcut)
        {
            if (value is not null)
            {
                if (value.GetValueKind() != JsonValueKind.String || !Hotkey.TryParse((string?)value, out var hotkey))
                    throw new ActionException($"The {key} setting needs a valid shortcut or null.");
                if (key is "pin" or "delete" or "togglePreview" && PopupState.FixedCommand(hotkey) is { } command)
                    throw new ActionException(command + ".");
            }
        }
        else if (value is null || Shape(value) != Shape(Defaults[key]!) ||
                 value is JsonArray array && array.Any(item => item?.GetValueKind() != JsonValueKind.String))
            throw WrongType(key);
        if (value?.GetValueKind() == JsonValueKind.Number && !double.IsFinite((double)value))
            throw OutOfRange(key);

        // Validate before opening the store, then apply the same edit to the latest file under its lock.
        Change(new AppSettings());
        JsonNode? saved = null;
        if (!Store.Update(previous =>
        {
            var next = Change(previous);
            saved = Preferences(next)[key];
            return next;
        }))
        {
            if (Store.Broken) throw new ActionException(RepairMessage);
            throw new ActionException("The settings could not be saved.");
        }
        return saved;

        AppSettings Change(AppSettings previous)
        {
            var fields = Preferences(previous);
            fields[key] = value?.DeepClone();
            AppSettings next;
            try { next = fields.Deserialize<AppSettings>(Json)!; }
            catch (JsonException) { throw WrongType(key); }
            if (key == "ignoreRegexp" && CopyFilter.HasInvalidPatterns(next))
                throw new ActionException("An ignore pattern is invalid.");
            var normalized = next.Normalize();
            if (!JsonNode.DeepEquals(Preferences(next)[key], Preferences(normalized)[key]))
                throw OutOfRange(key);
            normalized = normalized with { WindowSize = previous.WindowSize, WindowPosition = previous.WindowPosition };
            return key switch
            {
                "ignoreOnlyNextEvent" when normalized.IgnoreOnlyNextEvent => normalized with { IgnoreEvents = true },
                "ignoreEvents" => normalized with { IgnoreOnlyNextEvent = false },
                _ => normalized,
            };
        }
    }

    private const string RepairMessage = "MaccyPlus can't read its settings. Open MaccyPlus and choose Repair Settings.";

    private AppSettings ReadCurrent()
    {
        if (!Store.Reload()) throw new ActionException(RepairMessage);
        return Store.Current;
    }

    private static void CheckKey(string key)
    {
        if (!Defaults.ContainsKey(key)) throw new ActionException("Unknown setting. Use settings list to see the available keys.");
    }

    private static ActionException WrongType(string key) => new($"The {key} setting has an invalid value or type.");
    private static ActionException OutOfRange(string key) => new($"The {key} setting is out of range.");

    private static JsonValueKind Shape(JsonNode value)
    {
        var kind = value.GetValueKind();
        return kind == JsonValueKind.True ? JsonValueKind.False : kind;
    }

    private static JsonObject Preferences(AppSettings settings)
    {
        var fields = JsonSerializer.SerializeToNode(settings, Json)!.AsObject();
        fields.Remove("windowSize");
        fields.Remove("windowPosition");
        return fields;
    }
}
