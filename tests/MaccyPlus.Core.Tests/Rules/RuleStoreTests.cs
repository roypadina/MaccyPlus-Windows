using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace MaccyPlus.Core.Tests;

public sealed class RuleStoreTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("mpw-rules-").FullName;
    private string FilePath => Path.Combine(folder, "rules.json");

    [Fact]
    public void DamageRemainsQuarantinedAcrossRestarts()
    {
        File.WriteAllText(FilePath, "{a damaged rule");
        var store = Open();
        Assert.Empty(store.Rules);
        Assert.NotNull(store.Problem);
        Assert.False(File.Exists(FilePath));
        Assert.Equal("{a damaged rule", File.ReadAllText(FilePath + ".invalid"));
        Assert.NotNull(Open().Problem);
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void StoresUpdateTheLatestFileAndKeepUnknownFields()
    {
        File.WriteAllText(FilePath, """
            [{"name":"Future rule","revision":{"from":"Mac"},"actions":[
                {"provider":"example.future","next":true,"params":{"option":42}}]}]
            """);
        var one = Open();
        var two = Open();
        one.Update(rules => rules.Add(new ActionRule { Name = "Added by the app" }));
        two.Update(rules => rules[0] = rules[0] with { Enabled = false });
        var result = OneRules();
        Assert.Equal(2, result.Count);
        Assert.False((bool)result[0]!["enabled"]!);
        Assert.True((bool)result[0]!["actions"]![0]!["next"]!);
        Assert.Equal("Mac", (string?)result[0]!["revision"]!["from"]);
        Assert.Equal("example.future", (string?)result[0]!["actions"]![0]!["provider"]);
    }

    [Fact]
    public async Task ParallelAppAndToolWritesEachKeepTheirChanges()
    {
        var stores = Enumerable.Range(0, 8).Select(_ => Open()).ToArray();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var updates = stores.Select((store, i) => Task.Run(async () =>
        {
            await start.Task;
            store.Update(rules => rules.Add(new ActionRule { Name = $"Sample {i}" }));
        })).ToArray();
        start.SetResult();
        await Task.WhenAll(updates);
        var final = Open().Rules;
        Assert.Equal(8, final.Count(rule => rule.Name.StartsWith("Sample ", StringComparison.Ordinal)));
    }

    [Fact]
    public void PlainSecretsMigrateAndStayBoundToServerAndUser()
    {
        File.WriteAllText(FilePath, """
            [{"actions":[{"provider":"builtin.ntfy","params":{
                "password":"fake-token","server":"example.test/notes","username":"sam"}}]}]
            """);
        var store = Open();
        var value = (string?)store.Rules[0].Actions[0].Params["password"];
        Assert.StartsWith("dpapi:", value);
        Assert.DoesNotContain("fake-token", File.ReadAllText(FilePath));
        var secrets = new Secrets(new RuleProtector());
        Assert.Equal(new SecretResolution.Known("fake-token"), secrets.Resolve(value, "https://example.test/notes/", "sam"));
        Assert.IsType<SecretResolution.Unavailable>(secrets.Resolve(value, "example.test", "sam"));
        Assert.IsType<SecretResolution.Unavailable>(secrets.Resolve(value, "example.test/notes", "lee"));
        Assert.IsType<SecretResolution.Unavailable>(secrets.Resolve("keychain:example", "", ""));
        Assert.IsType<SecretResolution.None>(secrets.Resolve("", "", ""));
    }

    [Fact]
    public void ApprovalsBindScriptAndIdAndSurviveRestart()
    {
        var id = Guid.NewGuid();
        const string script = "$input | Out-Null";
        var approvals = new CommandApprovals(folder, new RuleProtector());
        Assert.False(approvals.IsApproved(id, script));
        approvals.Approve(id, script);
        var reloaded = new CommandApprovals(folder, new RuleProtector());
        Assert.True(reloaded.IsApproved(id, script));
        Assert.False(reloaded.IsApproved(Guid.NewGuid(), script));
        Assert.False(reloaded.IsApproved(id, script + " "));
    }

    [Fact]
    public async Task AnotherProcessCanReplaceRulesWithoutPokingTheApp()
    {
        using var store = Open(watch: true);
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.Changed += () => changed.TrySetResult();
        Open().Update(rules => rules.Clear());
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Empty(store.Rules);
    }

    [Fact]
    public void ExistingDuplicateActionIdsCannotReachShortcutRegistration()
    {
        const string id = "468BFC90-5A7E-4270-9523-CD6E579D39F0";
        File.WriteAllText(FilePath, $$$$"""
            [{"actions":[{"id":"{{{{id}}}}","shortcut":"alt+a"}]},
             {"actions":[{"id":"{{{{id}}}}","shortcut":"alt+b"}]}]
            """);
        using var store = Open();
        Assert.NotNull(store.Problem);
        Assert.Empty(store.Rules);
    }

    [Fact]
    public void TheDecodedRulesAreReusedUntilRowsChange()
    {
        using var store = Open();
        var initial = store.Rules;
        store.Reload();
        Assert.Same(initial, store.Rules);
        store.Update(rules => rules.Clear());
        Assert.NotSame(initial, store.Rules);
        Assert.Empty(store.Rules);
    }

    private RuleStore Open(bool watch = false) => new(folder, new RuleProtector(), new RuleLog(), watch);
    private JsonArray OneRules() => JsonNode.Parse(File.ReadAllText(FilePath))!.AsArray();
    public void Dispose() => Directory.Delete(folder, recursive: true);
}

internal sealed class RuleProtector : IProtector
{
    // Invented key and identity for isolated tests.
    private static readonly byte[] key = new byte[32];
    public byte[] Protect(byte[] plain)
    {
        using var aes = new AesGcm(key, 16);
        var result = new byte[28 + plain.Length];
        RandomNumberGenerator.Fill(result.AsSpan(0, 12));
        aes.Encrypt(result.AsSpan(0, 12), plain, result.AsSpan(28), result.AsSpan(12, 16));
        return result;
    }

    public byte[] Unprotect(byte[] cipher)
    {
        if (cipher.Length < 28) throw new CryptographicException();
        using var aes = new AesGcm(key, 16);
        var result = new byte[cipher.Length - 28];
        aes.Decrypt(cipher.AsSpan(0, 12), cipher.AsSpan(28), cipher.AsSpan(12, 16), result);
        return result;
    }
}

internal sealed class RuleLog : ILog
{
    public void Info(string message) { }
    public void Error(string message) { }
}
