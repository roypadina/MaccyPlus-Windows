using System.Text.Json.Nodes;

namespace MaccyPlus.Core.Tests;

public sealed class CommandLineTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("mpw-cli-").FullName;
    private CommandSettings settings = new();

    [Fact]
    public void RuleCommandsKeepMacShapeAndProtectSecretsBeforeWriting()
    {
        var add = Run("""
            {"name":"Send sample","conditions":[{"id":"468BFC90-5A7E-4270-9523-CD6E579D39F0","provider":"builtin.kind","params":{"kind":"text"}}],
            "actions":[{"provider":"builtin.ntfy","params":{"topic":"sample","password":"fake-token"}}]}
            """, "rules", "add");
        Assert.Equal(0, add.Code);
        Assert.DoesNotContain("fake-token", add.Output);
        var saved = JsonNode.Parse(add.Output)!;
        var id = (string)saved["id"]!;
        Assert.Equal(id.ToUpperInvariant(), id);
        Assert.Equal("all", (string?)saved["matchMode"]);
        Assert.Equal(3, (int)saved["schemaVersion"]!);
        var refs = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "rules.json")))!.AsArray();
        Assert.StartsWith("dpapi:", (string?)refs[^1]!["actions"]![0]!["params"]!["password"]);
        Assert.Equal(0, Run("", "rules", "move", id, "0").Code);
        Assert.Equal(0, Run("", "rules", "disable", id).Code);
        Assert.False((bool)JsonNode.Parse(Run("", "rules", "get", id).Output)!["enabled"]!);
        Assert.Equal(0, Run("", "rules", "enable", id).Code);
        Assert.Equal(0, Run("""{"id":"ignored","name":"Edited"}""", "rules", "update", id).Code);
        Assert.Equal("Edited", (string?)JsonNode.Parse(Run("", "rules", "get", id).Output)!["name"]);
        Assert.Empty(Run("", "rules", "remove", id).Output);
        Assert.Equal(1, Run("", "rules", "get", id).Code);
    }

    [Fact]
    public void ImportAndExportPreserveUnknownFieldsAndRejectInvalidConfigBeforeWrite()
    {
        var imported = Run("""
            [{"anotherField":true,"actions":[{"provider":"builtin.openURL","extra":42}]}]
            """, "rules", "import");
        Assert.Equal(0, imported.Code);
        var snapshot = Run("", "rules", "export").Output;
        Assert.Equal(imported.Output, snapshot);
        Assert.True((bool)JsonNode.Parse(snapshot)![0]!["anotherField"]!);
        Assert.Equal(42, (int)JsonNode.Parse(snapshot)![0]!["actions"]![0]!["extra"]!);
        Assert.Equal(1, Run("""{"actions":[{"shortcut":"invalid key"}]}""", "rules", "add").Code);
        Assert.Equal(snapshot, Run("", "rules", "list").Output);
        Assert.Equal(0, Run("", "rules", "describe").Code);
    }

    [Fact]
    public void SettingsCommandsUseTheSharedMutationDelegate()
    {
        Assert.Equal(0, Run("", "terminals", "add", "example-terminal.exe").Code);
        Assert.Contains("example-terminal.exe", Run("", "terminals", "list").Output);
        Assert.Equal(0, Run("", "terminals", "remove", "example-terminal.exe").Code);
        Assert.Equal(0, Run("", "terminals", "reset").Code);
        Assert.Equal(0, Run("", "folders", "add", @"C:\Example\Plugins").Code);
        Assert.Contains("Plugins", Run("", "folders", "list").Output);
        Assert.Equal(0, Run("", "folders", "remove", @"C:\Example\Plugins").Code);
        Assert.Equal(0, Run("", "plugins", "disable", "example.package").Code);
        var plugins = JsonNode.Parse(Run("", "plugins", "list").Output)!;
        Assert.Equal("example.package", (string?)plugins["disabled"]![0]);
        Assert.NotNull(plugins["marketplaces"]);
        Assert.Equal(0, Run("", "plugins", "enable", "example.package").Code);
        Assert.Empty(settings.Disabled);
    }

    [Fact]
    public void HistoryReportsAppUnavailableWithExitCodeTwo()
    {
        var result = Run("", "history", "list", "--limit", "2");
        Assert.Equal(2, result.Code);
        Assert.Contains("is the app running", result.Error);
    }

    [Theory]
    [InlineData("server", "[]")]
    [InlineData("username", "{}")]
    public void InvalidNtfyRoutingIsRejectedBeforeTheRuleIsSaved(string key, string value)
    {
        var before = Run("", "rules", "export").Output;
        var add = Run($$$$"""
            {"actions":[{"provider":"builtin.ntfy","params":{"topic":"sample","password":"fake-token","{{{{key}}}}":{{{{value}}}}}}]}
            """, "rules", "add");
        Assert.Equal(1, add.Code);
        Assert.Contains(key, add.Error);
        Assert.Equal(before, Run("", "rules", "export").Output);
    }

    [Fact]
    public void DuplicateActionIdsAreRejectedAcrossTheEntireImportAndSubsequentWrites()
    {
        const string actionId = "468BFC90-5A7E-4270-9523-CD6E579D39F0";
        var first = $$$$"""{"actions":[{"id":"{{{{actionId}}}}","provider":"builtin.openURL"}]}""";
        var second = $$$$"""{"actions":[{"id":"{{{{actionId.ToLowerInvariant()}}}}","shortcut":"cmd+opt+c"}]}""";
        Assert.Equal(0, Run(first, "rules", "add").Code);
        var before = Run("", "rules", "export").Output;
        Assert.Equal(1, Run(second, "rules", "add").Code);
        Assert.Equal(1, Run($"[{first},{second}]", "rules", "import").Code);
        Assert.Equal(before, Run("", "rules", "export").Output);
    }

    [Fact]
    public void NullRuleParametersAreNormalizedToEmptyObjects()
    {
        var result = Run("""
            {"conditions":[{"id":"468BFC90-5A7E-4270-9523-CD6E579D39F0","provider":"builtin.kind","params":null}],
            "actions":[{"provider":"builtin.openURL","params":null}]}
            """, "rules", "add");
        Assert.Equal(0, result.Code);
        var rule = JsonNode.Parse(result.Output)!;
        Assert.Empty(rule["conditions"]![0]!["params"]!.AsObject());
        Assert.Empty(rule["actions"]![0]!["params"]!.AsObject());
    }

    [Fact]
    public void PreferencesUseTheSettingsJsonKeysAndSaveUnderTheAppLock()
    {
        var file = Path.Combine(folder, "settings.json");
        File.WriteAllText(file, """
            {"windowSize":{"width":555,"height":444},"windowPosition":{"x":0.25,"y":0.75},"futureKey":true}
            """);
        var list = JsonNode.Parse(Run("", "settings", "list").Output)!.AsObject();
        Assert.Equal(200, (int)list["historySize"]!);
        Assert.False(list.ContainsKey("windowSize"));
        Assert.False(list.ContainsKey("windowPosition"));

        Assert.Equal(0, Run("", "settings", "set", "historySize", "999").Code);
        Assert.Equal(0, Run("", "settings", "set", "searchMode", "fuzzy").Code);
        Assert.Equal(0, Run("", "settings", "set", "terminalApps", """["sample.exe"]""").Code);
        Assert.Equal(0, Run("", "settings", "set", "popup", "alt+win+x").Code);
        Assert.Equal(0, Run("", "settings", "set", "ignoreOnlyNextEvent", "true").Code);
        Assert.True((bool)JsonNode.Parse(Run("", "settings", "get", "ignoreEvents").Output)!);
        Assert.Equal(0, Run("", "settings", "set", "ignoreEvents", "false").Code);
        Assert.False((bool)JsonNode.Parse(Run("", "settings", "get", "ignoreOnlyNextEvent").Output)!);
        Assert.Equal(0, Run("", "settings", "reset", "historySize").Code);
        Assert.Equal(200, (int)JsonNode.Parse(Run("", "settings", "get", "historySize").Output)!);

        var store = new SettingsStore(folder, new RuleLog());
        Assert.Equal(SearchMode.Fuzzy, store.Current.SearchMode);
        Assert.Equal("sample.exe", Assert.Single(store.Current.TerminalApps));
        Assert.Equal("alt+win+x", store.Current.PopupShortcut);
        Assert.Equal(new WindowSize(555, 444), store.Current.WindowSize);
        Assert.Equal(new WindowPosition(0.25, 0.75), store.Current.WindowPosition);
        Assert.True((bool)JsonNode.Parse(File.ReadAllText(file))!["futureKey"]!);

        var before = File.ReadAllText(file);
        foreach (var (key, value) in new[]
        {
            ("historySize", "\"42\""), ("historySize", "1000"), ("ignoreEvents", "no"), ("searchMode", "unknown"),
            ("terminalApps", "[null]"), ("unknown", "true"), ("windowSize", "{}"), ("popup", "bad shortcut"),
        })
        {
            var result = Run("", "settings", "set", key, value);
            Assert.Equal(1, result.Code);
            Assert.EndsWith(".", result.Error.Trim());
        }
        Assert.Equal(before, File.ReadAllText(file));
    }

    private (int Code, string Output, string Error) Run(string stdin, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = CommandLine.Run(args, folder, new StringReader(stdin), output, error, new RuleProtector(),
            readSettings: () => settings, updateSettings: edit => settings = edit(settings));
        return (code, output.ToString(), error.ToString());
    }

    public void Dispose() => Directory.Delete(folder, recursive: true);
}
