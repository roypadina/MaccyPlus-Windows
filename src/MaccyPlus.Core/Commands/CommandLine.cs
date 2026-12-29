using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MaccyPlus.Core;

public sealed record CommandSettings
{
    public IReadOnlyList<string> TerminalApps { get; init; } = global::MaccyPlus.Core.TerminalApps.Defaults;
    public IReadOnlyList<string> Disabled { get; init; } = [];
    public IReadOnlyList<string> LocalFolders { get; init; } = [];
    public IReadOnlyList<string> Marketplaces { get; init; } = [];
    public IReadOnlyList<ProviderDescriptor> PluginProviders { get; init; } = CommandLine.BundledProviders;
}

/// <summary>Headless rules, settings and history commands. The tool supplies the user's protector and settings adapter.</summary>
public static class CommandLine
{
    private const string Namespaces = "Expected 'rules', 'terminals', 'plugins', or 'folders'.";
    private const string Usage = """
        Usage: maccyplus <rules|terminals|plugins|folders|settings|history> <command>
          rules list|get|add|update|remove|move|enable|disable|import|export|describe
          terminals list|add|remove|reset
          plugins list|enable|disable
          folders list|add|remove
          settings list|get <key>|set <key> <value>|reset <key>
          history --help
          --version
        """;

    public static int Run(string[] args) => Run(args, new UnavailableProtector());

    public static int Run(string[] args, IProtector protector, HistoryClient? history = null,
        Func<CommandSettings>? readSettings = null, Action<Func<CommandSettings, CommandSettings>>? updateSettings = null) =>
        Run(args, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaccyPlus"),
            Console.In, Console.Out, Console.Error, protector, history, readSettings, updateSettings, Console.IsInputRedirected);

    public static int Run(string[] args, string folder, TextReader input, TextWriter output, TextWriter error, IProtector protector,
        HistoryClient? history = null, Func<CommandSettings>? readSettings = null,
        Action<Func<CommandSettings, CommandSettings>>? updateSettings = null, bool inputRedirected = true) =>
        new Cli(folder, input, output, error, protector, history, readSettings, updateSettings, inputRedirected).Run(args);

    private sealed class Cli(string folder, TextReader input, TextWriter output, TextWriter error, IProtector protector,
        HistoryClient? history, Func<CommandSettings>? readSettings, Action<Func<CommandSettings, CommandSettings>>? updateSettings,
        bool inputRedirected)
    {
        private static readonly JsonSerializerOptions Output = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        public int Run(string[] args)
        {
            try
            {
                if (args.Length == 0) return Fail("Missing command. " + Namespaces);
                if (args[0] is "-h" or "--help" or "help")
                {
                    output.WriteLine(Usage);
                    return 0;
                }
                return args[0] switch
                {
                    "rules" => Rules(args[1..]),
                    "terminals" or "plugins" or "folders" => Settings(args[0], args[1..]),
                    "settings" => Preferences(args[1..]),
                    "history" => History(args[1..]),
                    _ => Fail($"Unknown command: {args[0]}. " + Namespaces),
                };
            }
            catch (ActionException e) { return Fail(e.Message); }
            catch (CryptographicException) { return Fail("Could not protect the rule password."); }
            catch (InvalidDataException e) { return Fail(e.Message); }
            catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException)
            {
                return Fail("Invalid JSON or rule data.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return Fail("Could not complete the command.");
            }
        }

        private int Rules(string[] args)
        {
            if (args.Length == 0)
                return Fail("Missing rules subcommand (list, get, add, update, remove, move, enable, disable, import, export, describe).");
            var sub = args[0];
            if (sub == "describe") return Describe(Catalog(ReadSettings()));
            if (sub is not ("list" or "export" or "get" or "add" or "update" or "remove" or "move" or "enable" or "disable" or "import"))
                return Fail($"Unknown rules subcommand: {sub}.");
            var id = args.Length > 1 ? args[1] : null;
            Guid updateId = default;
            long move = 0;
            switch (sub)
            {
                case "update":
                    if (id is null) return Fail("Usage: rules update <id> (--json … | --file f | stdin)");
                    if (id.Length != 36 || !Guid.TryParseExact(id, "D", out updateId)) return Fail($"Invalid id: {id}.");
                    break;
                case "move":
                    if (args.Length < 3) return Fail("Usage: rules move <id> <index>");
                    if (!TryInteger(args[2], out move)) return Fail($"Index must be an integer: {args[2]}.");
                    break;
                case "get" or "remove" or "enable" or "disable" when id is null:
                    return Fail($"Usage: rules {sub} <id>");
            }

            JsonArray? imported = null;
            JsonObject? rule = null;
            if (sub == "import")
            {
                if (ReadInput(args[1..]) is not JsonArray source || source.Any(item => item is not JsonObject))
                    return Fail("Expected a JSON array of rules.");
                imported = new JsonArray(source.OfType<JsonObject>().Select(item => RuleInput.Normalize(item)).ToArray<JsonNode?>());
                var catalog = Catalog(ReadSettings());
                foreach (var item in imported.OfType<JsonObject>()) Validate(item, catalog);
            }
            else if (sub is "add" or "update")
            {
                var source = ReadInput(args[(sub == "add" ? 1 : 2)..]) as JsonObject ??
                    throw new ActionException("Expected a JSON object for a rule.");
                rule = RuleInput.Normalize(source, sub == "update" ? updateId : null);
                Validate(rule, Catalog(ReadSettings()));
            }

            using var store = new RuleStore(folder, protector, new QuietLog(), watch: false);
            if (sub is "list" or "export") return Emit(store.Snapshot());
            if (sub == "get")
            {
                var snapshot = store.Snapshot();
                return Emit(snapshot[Find(snapshot, id!)]);
            }

            int index = -1;
            var saved = store.UpdateJson(data =>
            {
                if (imported is not null) return imported;
                if (sub == "add")
                {
                    index = data.Count;
                    data.Add(rule);
                    return data;
                }

                index = Find(data, id!, sub == "update" ? updateId.ToString("D").ToUpperInvariant() : id);
                switch (sub)
                {
                    case "update":
                        RuleJson.InheritUnknown(rule!, data[index]!.AsObject());
                        data[index] = rule;
                        break;
                    case "remove":
                        data.RemoveAt(index);
                        break;
                    case "move":
                        var item = data[index];
                        data.RemoveAt(index);
                        data.Insert((int)Math.Clamp(move, 0, data.Count), item);
                        break;
                    case "enable":
                    case "disable":
                        data[index]!["enabled"] = sub == "enable";
                        break;
                }
                return data;
            });
            Poke();
            return sub switch
            {
                "remove" => 0,
                "move" or "import" => Emit(saved),
                _ => Emit(saved[index]),
            };
        }

        private static void Validate(JsonObject rule, IReadOnlyList<ProviderDescriptor> catalog)
        {
            foreach (var condition in rule["conditions"]!.AsArray().OfType<JsonObject>())
            {
                var provider = RuleJson.Text(condition, "provider");
                if (!catalog.Any(d => d.Kind == ProviderKind.Condition && d.Id == provider))
                    throw new ActionException($"Invalid rule: unknown condition provider \"{provider}\"");
            }
            foreach (var action in rule["actions"]!.AsArray().OfType<JsonObject>())
            {
                var provider = RuleJson.Text(action, "provider");
                if (!catalog.Any(d => d.Kind == ProviderKind.Action && d.Id == provider))
                    throw new ActionException($"Invalid rule: unknown action provider \"{provider}\"");
                if (RuleJson.Text(action, "shortcut") is { } shortcut && !Hotkey.TryParse(shortcut, out _))
                    throw new ActionException($"Invalid rule: unparseable shortcut \"{shortcut}\"");
                if (provider == BuiltinProviders.NtfyId && action["params"] is JsonObject p &&
                    p["password"] is not null && RuleJson.Text(p, "password") is null)
                    throw new ActionException("The ntfy password must be text.");
            }
        }

        private static int Find(JsonArray rows, string id, string? canonical = null)
        {
            for (var i = 0; i < rows.Count; i++)
                if (rows[i] is JsonObject row && RuleJson.Text(row, "id") == (canonical ?? id))
                    return i;
            throw new ActionException($"No rule with id {id}.");
        }

        private int Preferences(string[] args)
        {
            var bridge = new SettingsBridge(folder, new QuietLog());
            switch (args)
            {
                case ["list"]: return Emit(bridge.ListSettings());
                case ["get", var key]: return Emit(bridge.GetSetting(key));
                case ["set", var key, var value]:
                    var saved = bridge.SetSetting(key, value);
                    Poke();
                    return Emit(saved);
                case ["reset", var key]:
                    var reset = bridge.ResetSetting(key);
                    Poke();
                    return Emit(reset);
                default: return Fail("Usage: settings list|get <key>|set <key> <value>|reset <key>");
            }
        }

        private int Settings(string group, string[] args)
        {
            var (verbs, argument) = group switch
            {
                "terminals" => ("list, add, remove, reset", "bundleid"),
                "folders" => ("list, add, remove", "path"),
                _ => ("list, enable, disable", "package-id"),
            };
            if (args.Length == 0) return Fail($"Missing {group} subcommand ({verbs}).");
            var sub = args[0];
            if (sub == "list")
            {
                var settings = ReadSettings();
                return group switch
                {
                    "terminals" => Emit(settings.TerminalApps),
                    "folders" => Emit(settings.LocalFolders),
                    _ => Plugins(settings),
                };
            }

            var supported = group switch
            {
                "terminals" => sub is "add" or "remove" or "reset",
                "folders" => sub is "add" or "remove",
                _ => sub is "enable" or "disable",
            };
            if (!supported) return Fail($"Unknown {group} subcommand: {sub}.");
            var value = args.Length > 1 ? args[1] : "";
            if (sub != "reset" && value.Length == 0) return Fail($"Usage: {group} {sub} <{argument}>");
            if (group == "plugins" && !PluginManifest.IsSafePackageId(value)) return Fail("Invalid Windows package id.");
            if (updateSettings is null) return Fail("The settings store is unavailable.");

            var expanded = group == "folders" ? Path.GetFullPath(ExpandHome(value)) : value;
            var comparer = StringComparer.OrdinalIgnoreCase;
            IReadOnlyList<string> updated = [];
            var changed = false;
            updateSettings(settings =>
            {
                var original = group switch
                {
                    "terminals" => settings.TerminalApps, "folders" => settings.LocalFolders, _ => settings.Disabled,
                };
                updated = sub switch
                {
                    "reset" => TerminalApps.Defaults,
                    "add" or "disable" when !original.Contains(expanded, comparer) => [.. original, expanded],
                    "remove" or "enable" => original.Where(s => !comparer.Equals(s, value) && !comparer.Equals(s, expanded)).ToArray(),
                    _ => original,
                };
                changed = !original.SequenceEqual(updated, comparer);
                return group switch
                {
                    "terminals" => settings with { TerminalApps = updated },
                    "folders" => settings with { LocalFolders = updated },
                    _ => settings with { Disabled = updated },
                };
            });
            if (changed || sub is "remove" or "reset" or "enable" or "disable") Poke();
            return Emit(updated);
        }

        private int Plugins(CommandSettings settings)
        {
            var packages = Catalog(settings).GroupBy(d => d.PluginId ?? "builtin").Select(group => new
            {
                id = group.Key,
                name = group.First().PluginName ?? group.Key,
                providers = group.Select(d => new { id = d.Id, name = d.Name, kind = Key(d.Kind), engine = EngineKey(d.Engine) }),
            });
            return Emit(new
            {
                packages, disabled = settings.Disabled, localFolders = settings.LocalFolders, marketplaces = settings.Marketplaces,
            });
        }

        private int Describe(IReadOnlyList<ProviderDescriptor> descriptions)
        {
            object DescribeKind(ProviderKind kind) => descriptions.Where(d => d.Kind == kind).Select(d => new
            {
                id = d.Id, name = d.Name, description = d.Description, engine = EngineKey(d.Engine),
                @params = d.Params.Select(p => new { key = p.Key, label = p.Label, kind = ParameterKey(p.Kind) }),
                capabilities = d.Capabilities.Select(Key), verified = d.Source.IsVerified,
            });
            return Emit(new
            {
                conditionProviders = DescribeKind(ProviderKind.Condition),
                actionProviders = DescribeKind(ProviderKind.Action),
                valueKinds = Enum.GetValues<ValueKind>().Select(ValueClassifier.Key),
                matchModes = new[] { "all", "any" },
                shortcutGrammar = new
                {
                    modifiers = new
                    {
                        cmd = new[] { "cmd", "command", "⌘", "win" }, shift = new[] { "shift", "⇧" },
                        opt = new[] { "opt", "option", "alt", "⌥" }, ctrl = new[] { "ctrl", "control", "⌃" },
                    },
                    keys = new[] { "letters a-z, digits 0-9", "space", "return/enter", "tab", "escape/esc",
                        "delete/backspace", "del/forwarddelete", "insert/ins", "home", "end", "pageup/pgup",
                        "pagedown/pgdn", "left/up/right/down", "pause", "printscreen/prtsc", "f1-f24",
                        "numpad0-numpad9", "punctuation" },
                    format = "modifiers and key joined by '+', case-insensitive",
                    example = "cmd+shift+u",
                },
                actionShortcutNote = "Optional per-action 'shortcut' field (e.g. \"cmd+shift+u\") runs that action unconditionally on the most recent clip.",
                defaultTerminalApps = TerminalApps.Defaults,
            });
        }

        private int History(string[] args)
        {
            if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
            {
                output.WriteLine(HistoryEndpoint.Usage);
                return args.Length == 0 ? 1 : 0;
            }

            var request = new JsonObject { ["cmd"] = args[0] };
            for (var i = 1; i < args.Length; i++)
            {
                var arg = args[i];
                switch (arg)
                {
                    case "--pinned" or "--full" or "--pin" or "--copy":
                        request[arg[2..]] = true;
                        break;
                    case "--limit" or "--label" or "--search" or "--note" or "--text":
                        if (++i == args.Length) return Fail($"Missing value after {arg}.");
                        request[arg[2..]] = args[i];
                        break;
                    default:
                        if (arg.StartsWith("--", StringComparison.Ordinal)) return Fail($"Unknown option {arg}.\n" + HistoryEndpoint.Usage);
                        request["id"] = arg;
                        break;
                }
            }
            if (args[0] == "add" && request["text"] is null && inputRedirected && history?.IsAvailable() == true)
                request["text"] = ReadStdin();
            if (history?.Send(request).GetAwaiter().GetResult() is not { } reply)
                return Fail("No response from MaccyPlus — is the app running?", 2);
            return RuleJson.Text(reply, "error") is { } failure ? Fail(failure) : Emit(reply["result"]);
        }

        private void Poke()
        {
            if (history?.Poke().GetAwaiter().GetResult() == false)
                error.WriteLine("Changes were saved, but MaccyPlus did not acknowledge the reload in this Windows session.");
        }

        private JsonNode ReadInput(string[] args)
        {
            for (var i = 0; i < args.Length; i++)
            {
                if (args[i] is not ("--json" or "--file")) continue;
                var option = args[i++];
                if (i >= args.Length)
                    throw new ActionException(option == "--json" ? "Missing value after --json." : "Missing path after --file.");
                if (option == "--json") return RuleInput.Parse(args[i]);
                try
                {
                    using var file = File.OpenText(ExpandHome(args[i]));
                    return RuleInput.Parse(ReadBounded(file));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    throw new ActionException("Could not read the input file.");
                }
            }
            var text = inputRedirected ? ReadBounded(input) : "";
            if (text.Length == 0) throw new ActionException("No input. Provide --json '<…>', --file <path>, or pipe JSON via stdin.");
            return RuleInput.Parse(text);
        }

        private string ReadStdin()
        {
            var text = ReadBounded(input);
            return text.StartsWith('\uFEFF') ? text[1..] : text;
        }

        private static string ReadBounded(TextReader reader)
        {
            var buffer = new char[4096];
            var text = new StringBuilder();
            int count;
            while ((count = reader.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (text.Length + count > HistoryPipe.MaxBytes) throw new ActionException("Input exceeds 32 MB.");
                text.Append(buffer, 0, count);
            }
            return text.ToString();
        }

        private static string ExpandHome(string path) =>
            path is "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith(@"~\", StringComparison.Ordinal)
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + (path.Length == 1 ? "" : path[1..])
                : path;

        private CommandSettings ReadSettings() => readSettings?.Invoke() ?? new();

        private int Emit<T>(T value)
        {
            output.WriteLine(Sort(JsonSerializer.SerializeToNode(value))?.ToJsonString(Output) ?? "null");
            return 0;
        }

        private static JsonNode? Sort(JsonNode? node) => node switch
        {
            JsonObject obj => new JsonObject(obj.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new KeyValuePair<string, JsonNode?>(pair.Key, Sort(pair.Value)))),
            JsonArray array => new JsonArray(array.Select(Sort).ToArray()),
            _ => node?.DeepClone(),
        };

        private int Fail(string reason, int code = 1)
        {
            error.WriteLine(reason);
            return code;
        }
    }

    private static IReadOnlyList<ProviderDescriptor> Catalog(CommandSettings settings)
    {
        var plugins = settings.PluginProviders
            .Where(d => d.PluginId is null || !settings.Disabled.Contains(d.PluginId, StringComparer.OrdinalIgnoreCase));
        return BuiltinProviders.Descriptors.Concat(plugins).DistinctBy(d => (d.Kind, d.Id))
            .OrderBy(d => d.Name, StringComparer.Ordinal).ToArray();
    }

    internal static IReadOnlyList<ProviderDescriptor> BundledProviders => BundledCatalog.Value;

    private static readonly Lazy<IReadOnlyList<ProviderDescriptor>> BundledCatalog = new(() =>
    {
        var assembly = typeof(CommandLine).Assembly;
        var descriptors = new List<ProviderDescriptor>();
        foreach (var resource in assembly.GetManifestResourceNames().Where(n =>
            n.StartsWith("BundledPlugins/", StringComparison.Ordinal) && n.EndsWith("/plugin.json", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(resource)!;
            descriptors.AddRange(PluginManifest.Parse(PluginFiles.Read(stream, PluginManifest.MaxManifestBytes))
                .Descriptors(new(SourceKind.Bundled)));
        }
        return descriptors;
    });

    internal static bool TryInteger(string? text, out long value) =>
        long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

    private static string Key<T>(T value) where T : struct, Enum => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    private static string EngineKey(ProviderEngine engine) => engine == ProviderEngine.JavaScript ? "javascript" : Key(engine);

    private static string ParameterKey(ParamKind kind) => kind == ParamKind.BundleId ? "bundleID" : Key(kind);

    private sealed class UnavailableProtector : IProtector
    {
        public byte[] Protect(byte[] plain) => throw new CryptographicException();
        public byte[] Unprotect(byte[] cipher) => throw new CryptographicException();
    }

    private sealed class QuietLog : ILog
    {
        public void Info(string message) { }
        public void Error(string message) { }
    }
}
