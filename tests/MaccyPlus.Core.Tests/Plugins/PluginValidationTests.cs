using System.Text;
using System.Text.Json.Nodes;

namespace MaccyPlus.Core.Tests;

public sealed class PluginValidationTests
{
    [Theory]
    [InlineData("CON")]
    [InlineData("com1.example")]
    [InlineData("LPT²")]
    [InlineData("folder.")]
    [InlineData("folder ")]
    [InlineData("../folder")]
    [InlineData(".folder")]
    [InlineData("folder:stream")]
    public void RejectsUnsafeWindowsPackageIds(string id) =>
        Assert.False(PluginManifest.IsSafePackageId(id));

    [Fact]
    public async Task DeclarativeTransformsRejectOversizedOutput()
    {
        var spec = JsonNode.Parse("""
            {"transform":[{"op":"regexReplace","pattern":"^(.+)$","replacement":"$1$1$1$1"}]}
            """);
        var action = new DeclarativeEngine.Action(new("example.test", "Example", "", null, ProviderKind.Action,
            ProviderEngine.Declarative, [], [], new(SourceKind.Local)), spec);
        var error = await Assert.ThrowsAsync<ActionException>(() => action.Run(PluginHostTests.Input(new string('é', 150_000)), []));
        Assert.Contains("output exceeds 1 MB", error.Message);
    }

    [Fact]
    public async Task DeclarativePredicatesRunOffTheCallingThreadAndHaveADeadline()
    {
        var spec = JsonNode.Parse("""{"predicate":{"sourceApp":"sample"}}""");
        var caller = 0;
        var worker = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var condition = new DeclarativeEngine.Condition(new("example.test", "Example", "", null, ProviderKind.Condition,
            ProviderEngine.Declarative, [], [], new(SourceKind.Local)), spec, (_, _) =>
        {
            worker.SetResult(Environment.CurrentManagedThreadId);
            if (Environment.CurrentManagedThreadId != caller) release.Wait(TimeSpan.FromSeconds(5));
            return true;
        });
        try
        {
            var result = Task.Factory.StartNew(() =>
            {
                caller = Environment.CurrentManagedThreadId;
                return condition.Evaluate(PluginHostTests.Input("sample"), []).AsTask();
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
            await Assert.ThrowsAsync<ActionException>(() => result.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.NotEqual(caller, await worker.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        }
        finally { release.Set(); }
    }

    [Fact]
    public void EnforcesTheWindowsIdLengthAndMacDescriptionLength()
    {
        Assert.True(PluginManifest.IsSafePackageId(new string('a', 100)));
        Assert.False(PluginManifest.IsSafePackageId(new string('a', 101)));
        var manifest = new PluginManifest("com.example.demo", "Demo", "1", null,
            string.Concat(Enumerable.Repeat("e\u0301", 120)), null, null, null,
            [new ProviderSpec("demo", "Demo", "Example", null, ProviderKind.Action, ProviderEngine.Declarative,
                [new ParamSpec("app", "App", ParamKind.BundleId)], JsonNode.Parse("""{"transform":[]}"""), null, null)]);
        var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(manifest, PluginManifest.Json);
        var parsed = PluginManifest.Parse(json);
        Assert.Equal(ParamKind.BundleId, Assert.Single(Assert.Single(parsed.Providers).Params!).Kind);
        Assert.Equal(PluginManifestError.DescriptionTooLong, Assert.Throws<PluginManifestException>(
            () => (manifest with { Description = manifest.Description + "a" }).Validate()).Error);
    }

    [Fact]
    public void RejectsTooNewAndUnsafeEntryBeforeRunningAnything()
    {
        var bytes = Encoding.UTF8.GetBytes("""
            {"id":"com.example.demo","name":"Demo","version":"1","description":"Example",
             "minAppVersion":"2.15","providers":[{"id":"demo","name":"Demo","description":"Example",
             "kind":"action","engine":"javascript","entry":"../main.js"}]}
            """);
        Assert.Equal("minAppVersion", Assert.Throws<PluginManifestException>(
            () => PluginManifest.Parse(bytes, new Version(2, 14))).Field);
        Assert.Equal("provider.entry", Assert.Throws<PluginManifestException>(
            () => PluginManifest.Parse(bytes, new Version(2, 15))).Field);
    }

    [Fact]
    public void UsesMacRegexTemplates()
    {
        var spec = JsonNode.Parse("""
            {"transform":[{"op":"regexReplace","pattern":"(a)(b)","replacement":"\\$2=$2$1:$0","flags":"i"}]}
            """);
        Assert.Equal("$2=BA:AB", DeclarativeEngine.Transform(spec, "AB"));
    }

    [Fact]
    public void UsesTheSourceMappingDelegateInsidePredicateTrees()
    {
        var spec = JsonNode.Parse("""
            {"predicate":{"all":[{"kind":"url"},{"not":{"contains":"internal"}},
              {"any":[{"sourceApp":"com.example.Browser"},{"regex":"^https://example.org"}]}]}}
            """);
        var input = new PluginInput("https://example.com", new HashSet<ValueKind> { ValueKind.Url },
            "browser.exe", [], () => null);
        Assert.True(DeclarativeEngine.Matches(spec, input,
            (rule, app) => rule == "com.example.Browser" && app == "browser.exe"));
        Assert.False(DeclarativeEngine.Matches(spec, input, (_, _) => false));
    }
}
