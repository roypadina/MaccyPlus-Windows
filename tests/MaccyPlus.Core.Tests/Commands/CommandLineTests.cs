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
