using System.Text.Json.Nodes;

namespace MaccyPlus.Core.Tests;

public sealed class ParityRulesTests : IDisposable
{
    private const string Id = "01234567-89AB-CDEF-8012-3456789ABCDE";
    private const string ActionId = "12345678-9ABC-DEF0-8123-456789ABCDEF";
    private const string Rule = """{"id":"01234567-89AB-CDEF-8012-3456789ABCDE","name":"Sample"}""";
    private readonly string folder = Directory.CreateTempSubdirectory("mpw-parity-").FullName;
    private CommandSettings settings = new()
    {
        TerminalApps = ["sample.exe"],
        Disabled = ["com.example.sample"],
        LocalFolders = [Path.GetFullPath("samples")],
        Marketplaces = ["https://example.com/marketplace.json"],
    };

    [Theory]
    [InlineData("list")]
    [InlineData("export")]
    [InlineData("get")]
    [InlineData("add")]
    [InlineData("update")]
    [InlineData("remove")]
    [InlineData("move")]
    [InlineData("enable")]
    [InlineData("disable")]
    [InlineData("import")]
    [InlineData("describe")]
    public void RuleVerbs(string verb)
    {
        var other = """{"id":"23456789-ABCD-EF01-8234-56789ABCDEF0","name":"Second"}""";
        Assert.Equal(0, Run($"[{Rule},{other}]", "rules", "import").Code);
        var sample = ExpectedRule(Id, "Sample");
        var second = ExpectedRule("23456789-ABCD-EF01-8234-56789ABCDEF0", "Second");
        const string addBody = """
            {"id":"01234567-89ab-cdef-8012-3456789abcdf","name":"Added",
             "actions":[{"id":"12345678-9abc-def0-8123-456789abcdef","shortcut":null}]}
            """;
        var expectedAdded = ExpectedRule("01234567-89AB-CDEF-8012-3456789ABCDF", "Added");
        expectedAdded["actions"] = JsonNode.Parse($$$"""[{"id":"{{{ActionId}}}","provider":"builtin.openURL","params":{}}]""");

        string[] args = verb switch
        {
            "get" or "remove" or "enable" or "disable" => [Id],
            "move" => [Id, "2147483648"],
            "add" => ["--json", addBody],
            "update" => [Id.ToLowerInvariant(), "--json", """{"id":false,"name":"Updated","enabled":false}"""],
            "import" => ["--json", $"[{other}]"],
            _ => [],
        };
        var result = Run("", ["rules", verb, .. args]);
        Assert.Equal(0, result.Code);
        Assert.Empty(result.Error);
        if (verb == "remove")
        {
            Assert.Empty(result.Output);
            Same(new JsonArray(second), Run("", "rules", "list").Output);
            return;
        }

        if (verb == "describe")
        {
            var catalog = JsonNode.Parse(result.Output)!.AsObject();
            Keys(catalog, "actionProviders", "actionShortcutNote", "conditionProviders", "defaultTerminalApps",
                "matchModes", "shortcutGrammar", "valueKinds");
            Assert.NotEmpty(catalog["actionShortcutNote"]!.GetValue<string>());
            Same(JsonSerializerNode(TerminalApps.Defaults), catalog["defaultTerminalApps"]!.ToJsonString());
            Same(JsonNode.Parse("""["all","any"]"""), catalog["matchModes"]!.ToJsonString());
            Same(JsonNode.Parse("""["url","email","phone","filePath","colorHex","image","text"]"""), catalog["valueKinds"]!.ToJsonString());
            var grammar = catalog["shortcutGrammar"]!.AsObject();
            Keys(grammar, "modifiers", "keys", "format", "example");
            Keys(grammar["modifiers"]!.AsObject(), "cmd", "shift", "opt", "ctrl");
            foreach (var modifier in grammar["modifiers"]!.AsObject()) Strings(modifier.Value);
            Strings(grammar["keys"]);
            Assert.NotEmpty(grammar["format"]!.GetValue<string>());
            Assert.True(Hotkey.TryParse(grammar["example"]!.GetValue<string>(), out _));
            foreach (var key in new[] { "conditionProviders", "actionProviders" })
            {
                Assert.NotEmpty(catalog[key]!.AsArray());
                foreach (var provider in catalog[key]!.AsArray())
                {
                    Keys(provider!.AsObject(), "id", "name", "description", "engine", "params", "capabilities", "verified");
                    foreach (var field in new[] { "id", "name", "description", "engine" }) Assert.NotNull(provider[field]!.GetValue<string>());
                    Assert.Contains(provider["engine"]!.GetValue<string>(), new[] { "native", "javascript", "declarative" });
                    _ = provider["verified"]!.GetValue<bool>();
                    Strings(provider["capabilities"]);
                    foreach (var param in provider["params"]!.AsArray())
                    {
                        Keys(param!.AsObject(), "key", "label", "kind");
                        foreach (var field in param.AsObject()) Assert.NotNull(field.Value!.GetValue<string>());
                    }
                }
            }
            return;
        }

        Same(verb switch
        {
            "list" or "export" => new JsonArray(sample, second),
            "move" => new JsonArray(second, sample),
            "get" or "enable" => sample,
            "disable" => ExpectedRule(Id, "Sample", false),
            "update" => ExpectedRule(Id, "Updated", false),
            "import" => new JsonArray(second),
            "add" => expectedAdded,
            _ => throw new InvalidOperationException(),
        }, result.Output);
    }

    [Theory]
    [InlineData("terminals", "list")]
    [InlineData("terminals", "add")]
    [InlineData("terminals", "remove")]
    [InlineData("terminals", "reset")]
    [InlineData("plugins", "list")]
    [InlineData("plugins", "enable")]
    [InlineData("plugins", "disable")]
    [InlineData("folders", "list")]
    [InlineData("folders", "add")]
    [InlineData("folders", "remove")]
    public void SettingsVerbs(string group, string verb)
    {
        var extraFolder = Path.GetFullPath("other samples");
        string[] args = (group, verb) switch
        {
            ("terminals", "add") => ["other.exe"],
            ("terminals", "remove") => ["sample.exe"],
            ("plugins", "disable") => ["com.example.other"],
            ("plugins", "enable") => ["com.example.sample"],
            ("folders", "add") => [extraFolder],
            ("folders", "remove") => ["samples"],
            _ => [],
        };
        var result = Run("", [group, verb, .. args]);
        Assert.Equal(0, result.Code);
        Assert.Empty(result.Error);
        if ((group, verb) == ("plugins", "list"))
        {
            var list = JsonNode.Parse(result.Output)!.AsObject();
            Keys(list, "packages", "disabled", "localFolders", "marketplaces");
            Same(JsonSerializerNode(settings.Disabled), list["disabled"]!.ToJsonString());
            Same(JsonSerializerNode(settings.LocalFolders), list["localFolders"]!.ToJsonString());
            Same(JsonSerializerNode(settings.Marketplaces), list["marketplaces"]!.ToJsonString());
            Assert.NotEmpty(list["packages"]!.AsArray());
            foreach (var package in list["packages"]!.AsArray())
            {
                Keys(package!.AsObject(), "id", "name", "providers");
                Assert.NotEmpty(package["id"]!.GetValue<string>());
                Assert.NotEmpty(package["name"]!.GetValue<string>());
                Assert.NotEmpty(package["providers"]!.AsArray());
                foreach (var provider in package["providers"]!.AsArray())
                {
                    Keys(provider!.AsObject(), "id", "name", "kind", "engine");
                    foreach (var field in provider.AsObject()) Assert.NotEmpty(field.Value!.GetValue<string>());
                    Assert.Contains(provider["kind"]!.GetValue<string>(), new[] { "condition", "action" });
                    Assert.Contains(provider["engine"]!.GetValue<string>(), new[] { "native", "javascript", "declarative" });
                }
            }
            return;
        }

        IReadOnlyList<string> expected = (group, verb) switch
        {
            ("terminals", "list") => ["sample.exe"],
            ("terminals", "add") => ["sample.exe", "other.exe"],
            ("terminals", "reset") => TerminalApps.Defaults,
            ("plugins", "disable") => ["com.example.sample", "com.example.other"],
            ("folders", "list") => [Path.GetFullPath("samples")],
            ("folders", "add") => [Path.GetFullPath("samples"), extraFolder],
            _ => [],
        };
        Same(JsonSerializerNode(expected), result.Output);
    }

    [Theory]
    [InlineData("Missing command. Expected 'rules', 'terminals', 'plugins', or 'folders'.")]
    [InlineData("Unknown command: sample. Expected 'rules', 'terminals', 'plugins', or 'folders'.", "sample")]
    [InlineData("Missing rules subcommand (list, get, add, update, remove, move, enable, disable, import, export, describe).", "rules")]
    [InlineData("Unknown rules subcommand: sample.", "rules", "sample")]
    [InlineData("Usage: rules get <id>", "rules", "get")]
    [InlineData("No rule with id wrong.", "rules", "get", "wrong")]
    [InlineData("Usage: rules update <id> (--json … | --file f | stdin)", "rules", "update")]
    [InlineData("Invalid id: wrong.", "rules", "update", "wrong")]
    [InlineData("Usage: rules remove <id>", "rules", "remove")]
    [InlineData("Usage: rules move <id> <index>", "rules", "move", Id)]
    [InlineData("Index must be an integer: nope.", "rules", "move", Id, "nope")]
    [InlineData("Usage: rules enable <id>", "rules", "enable")]
    [InlineData("Usage: rules disable <id>", "rules", "disable")]
    [InlineData("Missing value after --json.", "rules", "add", "--json")]
    [InlineData("Missing path after --file.", "rules", "add", "--file")]
    [InlineData("No input. Provide --json '<…>', --file <path>, or pipe JSON via stdin.", "rules", "import")]
    [InlineData("Expected a JSON object for a rule.", "rules", "add", "--json", "[]")]
    [InlineData("Expected a JSON array of rules.", "rules", "import", "--json", "[null]")]
    [InlineData("The data couldn’t be read because it isn’t in the correct format.", "rules", "add", "--json", "{")]
    [InlineData("Rule 'actions' must be a JSON array of action objects.", "rules", "add", "--json", "{\"actions\":null}")]
    [InlineData("Invalid rule: Cannot get value of type String -- found null value instead", "rules", "add", "--json", "{\"name\":null}")]
    [InlineData("Invalid rule: Expected to decode Bool but found a string instead.", "rules", "add", "--json", "{\"enabled\":\"false\"}")]
    [InlineData("Invalid rule: Cannot initialize MatchMode from invalid String value ANY", "rules", "add", "--json", "{\"matchMode\":\"ANY\"}")]
    [InlineData("Invalid rule: Missing required field 'id'.", "rules", "add", "--json", "{\"conditions\":[{\"provider\":\"builtin.kind\",\"params\":{}}]}")]
    [InlineData("Invalid rule: unknown condition provider \"example.unknown\"", "rules", "add", "--json",
        "{\"conditions\":[{\"id\":\"12345678-9ABC-DEF0-8123-456789ABCDEF\",\"provider\":\"example.unknown\",\"params\":{}}]}")]
    [InlineData("Invalid rule: unknown action provider \"example.unknown\"", "rules", "add", "--json",
        "{\"actions\":[{\"provider\":\"example.unknown\"}]}")]
    [InlineData("Invalid rule: unknown action provider \"example.unknown\"", "rules", "import", "--json",
        "[{\"actions\":[{\"provider\":\"example.unknown\"}]}]")]
    [InlineData("Invalid rule: unparseable shortcut \"invalid key\"", "rules", "add", "--json",
        "{\"actions\":[{\"shortcut\":\"invalid key\"}]}")]
    [InlineData("Missing terminals subcommand (list, add, remove, reset).", "terminals")]
    [InlineData("Unknown terminals subcommand: sample.", "terminals", "sample")]
    [InlineData("Usage: terminals add <bundleid>", "terminals", "add")]
    [InlineData("Usage: terminals remove <bundleid>", "terminals", "remove")]
    [InlineData("Missing plugins subcommand (list, enable, disable).", "plugins")]
    [InlineData("Unknown plugins subcommand: sample.", "plugins", "sample")]
    [InlineData("Usage: plugins enable <package-id>", "plugins", "enable")]
    [InlineData("Usage: plugins disable <package-id>", "plugins", "disable")]
    [InlineData("Missing folders subcommand (list, add, remove).", "folders")]
    [InlineData("Unknown folders subcommand: sample.", "folders", "sample")]
    [InlineData("Usage: folders add <path>", "folders", "add")]
    [InlineData("Usage: folders remove <path>", "folders", "remove")]
    public void RuleAndSettingsErrors(string error, params string[] args)
    {
        var result = Run("", args);
        Assert.Equal(1, result.Code);
        Assert.Empty(result.Output);
        Assert.Equal(error + Environment.NewLine, result.Error);
    }

    [Fact]
    public void RuleInputsAcceptUtf8BomAndFirstExplicitOption()
    {
        const string name = "שלום 🌿 \"sample\" %^";
        var json = new JsonObject { ["name"] = name }.ToJsonString();
        var path = Path.Combine(folder, "sample rule.json");
        File.WriteAllText(path, json, new System.Text.UTF8Encoding(true));
        foreach (var result in new[]
        {
            Run("\uFEFF" + json + "\r\n", "rules", "add"),
            Run("", "rules", "add", "--unused", "--file", path, "--json", "[]"),
            Run("", "rules", "add", "--json", json, "--file"),
        })
        {
            Assert.Equal(0, result.Code);
            var added = JsonNode.Parse(result.Output)!;
            Assert.Equal(name, added["name"]!.GetValue<string>());
            Assert.Matches("^[0-9A-F-]{36}$", added["id"]!.GetValue<string>());
        }
    }

    [Fact]
    public void ValidNtfyRuleProtectsItsPasswordAndKeepsParameterShape()
    {
        var added = Run("""
            {
              "conditions":[{"id":"468BFC90-5A7E-4270-9523-CD6E579D39F0","provider":"builtin.kind","params":{"kind":"text"}}],
              "actions":[{"provider":"builtin.ntfy","params":{"topic":"sample-inbox","password":"sample-password","optional":null},
                          "shortcut":"ctrl+shift+f9"}]
            }
            """, "rules", "add");
        Assert.Equal((0, ""), (added.Code, added.Error));
        Assert.DoesNotContain("sample-password", added.Output);
        var rule = JsonNode.Parse(added.Output)!;
        var action = rule["actions"]![0]!;
        Assert.Equal("ctrl+shift+f9", (string?)action["shortcut"]);
        var parameters = action["params"]!.AsObject();
        Assert.True(parameters.TryGetPropertyValue("optional", out var optional) && optional is null);
        Assert.StartsWith("dpapi:", (string?)parameters["password"]);
        var saved = Run("", "rules", "get", (string)rule["id"]!);
        Same(rule, saved.Output);
    }

    [Fact]
    public void RegisteredPluginRulesKeepUnknownFieldsWhenRoundTripped()
    {
        settings = settings with
        {
            PluginProviders =
            [
                new("com.example.action", "Example", "", null, ProviderKind.Action, ProviderEngine.Declarative,
                    [], [], new(SourceKind.Local), "com.example.enabled", "Example"),
            ],
        };
        var imported = Run("""
            [{"extensionField":true,"actions":[{"provider":"com.example.action","extra":42}]}]
            """, "rules", "import");
        Assert.Equal((0, ""), (imported.Code, imported.Error));
        var json = JsonNode.Parse(imported.Output)!;
        Assert.True((bool)json[0]!["extensionField"]!);
        Assert.Equal(42, (int)json[0]!["actions"]![0]!["extra"]!);
        Same(json, Run("", "rules", "export").Output);
    }

    [Fact]
    public void SettingsBridgeListsTheOfficialMarketplaceWithoutReadingTheNetwork()
    {
        var bridge = new SettingsBridge(folder, new RuleLog());
        Assert.Equal(new[] { MarketplaceResolver.OfficialAddress.AbsoluteUri }, bridge.Read().Marketplaces);
    }

    [Fact]
    public void ConsoleHelpDoesNotOpenSettingsOrReadInput()
    {
        using var input = new UnreadableInput();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = CommandLine.Run(["--help"], folder, input, output, error, new RuleProtector(),
            readSettings: () => throw new InvalidOperationException(), inputRedirected: false);
        Assert.Equal(0, code);
        Assert.Empty(error.ToString());
        Assert.Contains("history", output.ToString());
    }

    private static JsonObject ExpectedRule(string id, string name, bool enabled = true) => new()
    {
        ["id"] = id, ["schemaVersion"] = 3, ["name"] = name, ["enabled"] = enabled, ["matchMode"] = "all",
        ["conditions"] = new JsonArray(), ["actions"] = new JsonArray(), ["autoRunDefault"] = false,
    };

    private static JsonNode? JsonSerializerNode(IReadOnlyList<string> values) =>
        System.Text.Json.JsonSerializer.SerializeToNode(values);

    private static void Keys(JsonObject obj, params string[] names) =>
        Assert.Equal(names.Order(StringComparer.Ordinal), obj.Select(pair => pair.Key).Order(StringComparer.Ordinal));

    private static void Strings(JsonNode? value)
    {
        foreach (var item in value!.AsArray()) Assert.NotNull(item!.GetValue<string>());
    }

    private static void Same(JsonNode? expected, string output) =>
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(output)), $"Expected {expected}, got {output}");

    private (int Code, string Output, string Error) Run(string stdin, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        using var input = new StringReader(stdin);
        var code = CommandLine.Run(args, folder, input, output, error, new RuleProtector(),
            readSettings: () => settings, updateSettings: edit => settings = edit(settings));
        return (code, output.ToString(), error.ToString());
    }

    internal sealed class UnreadableInput : TextReader
    {
        public override int Read(char[] buffer, int index, int count) => throw new InvalidOperationException("Unexpected stdin read.");
    }

    public void Dispose() => Directory.Delete(folder, recursive: true);
}
