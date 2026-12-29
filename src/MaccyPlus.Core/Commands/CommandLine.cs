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
    public IReadOnlyList<ProviderDescriptor> PluginProviders { get; init; } = [];
}

/// <summary>Headless rules, settings and history commands. The tool supplies the user's protector and settings adapter.</summary>
public static class CommandLine
{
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
                if (args.Length == 0) throw new ActionException("Missing command. Expected 'rules', 'terminals', 'plugins', 'folders', or 'history'.");
                return args[0] switch
                {
                    "rules" => Rules(args[1..]),
                    "terminals" or "plugins" or "folders" => Settings(args[0], args[1..]),
                    "history" => History(args[1..]),
                    _ => Fail("Unknown command. Expected 'rules', 'terminals', 'plugins', 'folders', or 'history'."),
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
            var sub = args.FirstOrDefault();
            if (sub == "describe") return Describe(Catalog(ReadSettings()));
            if (sub is not ("list" or "export" or "get" or "add" or "update" or "remove" or "move" or "enable" or "disable" or "import"))
                return Fail("Expected rules list, get, add, update, remove, move, enable, disable, import, export, or describe.");
            Guid id = default;
            if (sub is "get" or "update" or "remove" or "move" or "enable" or "disable" &&
                (args.Length < 2 || !Guid.TryParse(args[1], out id))) return Fail($"Usage: rules {sub} <id>");
            int move = 0;
            if (sub == "move" && (args.Length < 3 ||
                !int.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out move)))
                return Fail("Usage: rules move <id> <index>");

            JsonArray? imported = null;
            JsonObject? rule = null;
            if (sub == "import")
            {
                imported = RuleJson.Normalize(ReadInput(args[1..]) as JsonArray ??
                    throw new ActionException("Expected a JSON array of rules."));
                foreach (var item in imported.OfType<JsonObject>()) Validate(item);
            }
            else if (sub is "add" or "update")
            {
                var source = ReadInput(args[(sub == "add" ? 1 : 2)..]) as JsonObject ??
                    throw new ActionException("Expected a JSON object for a rule.");
                if (sub == "update") source["id"] = id.ToString("D").ToUpperInvariant();
                rule = RuleJson.NormalizeWithDefaults(source);
                Validate(rule);
            }

            var store = new RuleStore(folder, protector, new QuietLog());
            if (sub is "list" or "export") return Emit(store.Snapshot());
            if (sub == "get")
            {
                var snapshot = store.Snapshot();
                return Emit(snapshot[Find(snapshot, id)]);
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

                index = Find(data, id);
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
                        data.Insert(Math.Clamp(move, 0, data.Count), item);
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

        private static void Validate(JsonObject rule)
        {
            var actions = rule["actions"]!.AsArray();
            foreach (var action in actions.OfType<JsonObject>())
            {
                if (RuleJson.Text(action, "shortcut") is { } shortcut && !Hotkey.TryParse(shortcut, out _))
                    throw new ActionException("Invalid rule: unparseable shortcut.");
                if (RuleJson.Text(action, "provider") == BuiltinProviders.NtfyId && action["params"] is JsonObject p &&
                    p["password"] is not null && RuleJson.Text(p, "password") is null)
                    throw new ActionException("The ntfy password must be text.");
            }
        }

        private static int Find(JsonArray rows, Guid id)
        {
            for (var i = 0; i < rows.Count; i++)
                if (rows[i] is JsonObject row && Guid.TryParse(RuleJson.Text(row, "id"), out var candidate) && candidate == id)
                    return i;
            throw new ActionException($"No rule with id {id:D}.");
        }

        private int Settings(string group, string[] args)
        {
            var sub = args.FirstOrDefault();
            var value = args.Length > 1 ? args[1] : "";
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
            if (!supported || (sub != "reset" && string.IsNullOrWhiteSpace(value)))
                return Fail($"Invalid {group} command or missing argument.");
            if (updateSettings is null) return Fail("The settings store is unavailable.");

            IReadOnlyList<string> updated = [];
            var changed = false;
            updateSettings(settings =>
            {
                var original = group switch
                {
                    "terminals" => settings.TerminalApps, "folders" => settings.LocalFolders, _ => settings.Disabled,
                };
                var expanded = group == "folders" ? ExpandHome(value) : value;
                var comparer = group == "plugins" ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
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
            if (changed) Poke();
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
                        "delete/backspace", "del/forwarddelete", "f1-f24", "arrows", "punctuation" },
                    format = "modifiers and key joined by '+', case-insensitive",
                    example = "cmd+shift+u",
                },
                actionShortcutNote = "Optional per-action 'shortcut' field (e.g. \"cmd+shift+u\") runs that action unconditionally on the current clipboard.",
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
                        if (arg.StartsWith("--", StringComparison.Ordinal)) return Fail("Unknown option.\n" + HistoryEndpoint.Usage);
                        request["id"] = arg;
                        break;
                }
            }
            if (args[0] == "add" && request["text"] is null && inputRedirected) request["text"] = ReadBounded(input);
            if (history?.Send(request).GetAwaiter().GetResult() is not { } reply)
                return Fail("No response from MaccyPlus — is the app running?", 2);
            return RuleJson.Text(reply, "error") is { } failure ? Fail(failure) : Emit(reply["result"]);
        }

        private void Poke()
        {
            try { history?.Poke().GetAwaiter().GetResult(); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        }

        private JsonNode? ReadInput(string[] args)
        {
            for (var i = 0; i < args.Length; i++)
            {
                if (args[i] is not ("--json" or "--file")) continue;
                var option = args[i++];
                if (i >= args.Length) throw new ActionException($"Missing value after {option}.");
                if (option == "--json") return JsonNode.Parse(args[i]);
                using var file = File.OpenText(ExpandHome(args[i]));
                return JsonNode.Parse(ReadBounded(file));
            }
            var text = inputRedirected ? ReadBounded(input) : "";
            if (text.Length == 0) throw new ActionException("No input. Provide --json, --file, or pipe JSON via stdin.");
            return JsonNode.Parse(text);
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
        var plugins = settings.PluginProviders.Concat(BundledCatalog.Value)
            .Where(d => d.PluginId is null || !settings.Disabled.Contains(d.PluginId, StringComparer.Ordinal));
        return BuiltinProviders.Descriptors.Concat(plugins).DistinctBy(d => d.Id)
            .OrderBy(d => d.Name, StringComparer.Ordinal).ToArray();
    }

    private static readonly Lazy<IReadOnlyList<ProviderDescriptor>> BundledCatalog = new(() =>
    {
        var assembly = typeof(CommandLine).Assembly;
        var descriptors = new List<ProviderDescriptor>();
        foreach (var resource in assembly.GetManifestResourceNames().Where(n =>
            n.StartsWith("BundledPlugins/", StringComparison.Ordinal) && n.EndsWith("/plugin.json", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(resource)!;
            if (JsonNode.Parse(stream) is not JsonObject manifest || manifest["providers"] is not JsonArray providers) continue;
            foreach (var provider in providers.OfType<JsonObject>())
            {
                if (RuleJson.Text(provider, "id") is not { } id || RuleJson.Text(provider, "name") is not { } name ||
                    !Enum.TryParse<ProviderKind>(RuleJson.Text(provider, "kind"), true, out var kind) ||
                    !Enum.TryParse<ProviderEngine>(RuleJson.Text(provider, "engine"), true, out var engine)) continue;
                descriptors.Add(new(id, name, RuleJson.Text(provider, "description") ?? "", RuleJson.Text(provider, "longHelp"),
                    kind, engine, [], [], new(SourceKind.Bundled), RuleJson.Text(manifest, "id"), RuleJson.Text(manifest, "name")));
            }
        }
        return descriptors;
    });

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
