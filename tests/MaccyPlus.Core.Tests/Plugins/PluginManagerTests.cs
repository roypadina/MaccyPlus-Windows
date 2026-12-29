using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MaccyPlus.Core.Tests;

public sealed class PluginManagerTests
{
    private const string Id = "com.example.demo";
    private const string DemoAction = "example.demo.action";

    [Fact]
    public async Task AnUnchangedJavaScriptPackageKeepsItsSessionAcrossReloads()
    {
        using var root = new PluginTestFolder();
        root.Write("local/plugin.json", """
            {"id":"com.example.counter","name":"Example","version":"1","description":"Example",
             "providers":[{"id":"example.counter","name":"Example","description":"Example","kind":"condition",
             "engine":"javascript","entry":"main.js"}]}
            """);
        root.Write("local/main.js", "let calls = 0; function matches() { return ++calls === 1; }");
        var registry = new ProviderRegistry();
        var store = new MarketplaceStore(Path.Combine(root.Path, "data"));
        var launches = 0;
        using var manager = new PluginManager(registry, store, (_, _) => false, (_, _) =>
        {
            Interlocked.Increment(ref launches);
            return new PluginHostTests.TestHost();
        }, watch: false);
        manager.AddFolder(Path.Combine(root.Path, "local"));

        var active = Assert.IsAssignableFrom<IConditionProvider>(registry.Condition("example.counter"));
        Assert.True(await active.Evaluate(PluginHostTests.Input("normal"), []));
        manager.Reload();
        Assert.Same(active, registry.Condition("example.counter"));

        using (store.Lock())
        {
            var settings = store.ReadSettings();
            settings.Disabled.Add("com.example.unrelated");
            store.WriteSettings(settings);
        }
        manager.ReloadIfChanged();
        Assert.Same(active, registry.Condition("example.counter"));
        Assert.False(await active.Evaluate(PluginHostTests.Input("normal"), []));
        Assert.Equal(1, launches);

        root.Write("local/main.js", "function matches() { return true; }");
        manager.Reload();
        var reloaded = Assert.IsAssignableFrom<IConditionProvider>(registry.Condition("example.counter"));
        Assert.NotSame(active, reloaded);
        Assert.True(await reloaded.Evaluate(PluginHostTests.Input("normal"), []));
        Assert.Equal(2, launches);
    }

    [Fact]
    public async Task AnUpdateThatFailsIntegrityOrConsentKeepsTheOldFiles()
    {
        using var root = new PluginTestFolder();
        var registry = new ProviderRegistry();
        var store = new MarketplaceStore(root.Path, new Uri("https://official.example.com/marketplace.json"));
        var address = new Uri("https://community.example.com/marketplace.json");
        var version = "1";
        var checksumMatches = true;
        var declared = Array.Empty<Capability>();
        byte[] Manifest() => ManifestBytes(Id, version, DemoAction, version, declared);
        using var resolver = new MarketplaceResolver(new MarketplaceSafetyTests.TestHttp(request =>
        {
            var manifest = Manifest();
            object index = new Marketplace("maccyplus-official", "Example", "1", null, null,
                [new MarketplaceEntry(Id, "Example", "Example", version, null, ProviderKind.Action, null, [],
                    new MarketplacePluginSource("url", Url: "https://files.example.com/package"),
                    checksumMatches ? Convert.ToHexStringLower(SHA256.HashData(manifest)) : new string('0', 64))]);
            var content = request.RequestUri!.AbsolutePath.EndsWith("marketplace.json", StringComparison.Ordinal)
                ? JsonSerializer.SerializeToUtf8Bytes(index, PluginManifest.Json) : manifest;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };
        }));
        using var manager = new PluginManager(registry, store, (_, _) => false, resolver: resolver);
        var community = await manager.AddMarketplace(address);
        var official = await manager.AddMarketplace(store.OfficialAddress);
        Assert.False(community.IsVerified);
        Assert.True(official.IsVerified);
        Assert.Equal(2, manager.Marketplaces.Count);

        await manager.Install(address, Id);
        var package = Assert.Single(manager.Packages, p => p.Id == Id);
        Assert.False(package.Source.IsVerified);
        await ExpectVersion("1");
        var original = File.ReadAllBytes(Path.Combine(store.InstalledDirectory, Id, "plugin.json"));

        version = "2";
        checksumMatches = false;
        await manager.Refresh();
        await Assert.ThrowsAsync<ActionException>(() => manager.Install(address, Id));
        await ExpectVersion("1");
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(store.InstalledDirectory, Id, "plugin.json")));

        checksumMatches = true;
        declared = [Capability.Network];
        manager.Capabilities.Grant(store.OfficialAddress.AbsoluteUri, Id, [Capability.Network]);
        await manager.Refresh();
        var consent = await Assert.ThrowsAsync<PluginConsentRequiredException>(() => manager.Install(address, Id));
        Assert.Equal(address.AbsoluteUri, consent.SourceKey);
        Assert.Equal(new[] { Capability.Network }, consent.Capabilities);
        await ExpectVersion("1");

        await manager.Install(address, Id, consent.Capabilities);
        await ExpectVersion("2");
        manager.Reload();
        Assert.False(manager.Capabilities.NeedsConsent(address.AbsoluteUri, Id, declared));
        Assert.True(manager.Capabilities.NeedsConsent(address.AbsoluteUri, "com.example.other", declared));
        manager.Uninstall(Id);
        Assert.Null(registry.Action(DemoAction));
        Assert.True(manager.Capabilities.NeedsConsent(address.AbsoluteUri, Id, declared));

        async Task ExpectVersion(string expected) =>
            Assert.Equal(new ActionOutcome.Replace(expected), await registry.Action(DemoAction)!.Run(PluginHostTests.Input(""), []));
    }

    [Fact]
    public async Task PluginStateReloadsAfterAnExternalWriteWithoutAPoke()
    {
        using var root = new PluginTestFolder();
        var registry = new ProviderRegistry();
        var store = new MarketplaceStore(root.Path);
        using var manager = new PluginManager(registry, store, (_, _) => false);
        manager.Reload();
        const string id = "com.maccyplus.example-shout";
        const string action = "com.maccyplus.example.shout";
        var original = registry.Actions;
        Assert.Contains(original, provider => provider.Descriptor.Id == action);
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.Changed += (_, _) => changed.TrySetResult();
        using (store.Lock()) store.WriteSettings(new() { Disabled = [id] });
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Null(registry.Action(action));
        Assert.Contains(original, provider => provider.Descriptor.Id == action);
    }

    [Fact]
    public async Task ACopyChecksPluginStateBeforeRunningARuleEvenWithoutTheWatcher()
    {
        using var root = new PluginTestFolder();
        var registry = new ProviderRegistry();
        var state = new MarketplaceStore(root.Path);
        using var manager = new PluginManager(registry, state, (_, _) => false, watch: false);
        const string id = "com.maccyplus.example-shout";
        const string action = "com.maccyplus.example.shout";
        manager.Reload();
        registry.Add(new DeclarativeEngine.Condition(new("example.text", "Text", "", null, ProviderKind.Condition,
            ProviderEngine.Declarative, [], [], new(SourceKind.Builtin)), JsonNode.Parse("""{"predicate":{"kind":"text"}}"""), (_, _) => false));
        using var rules = new RuleStore(root.Path, new RuleProtector(), new RuleLog(), watch: false);
        rules.Update(rows =>
        {
            rows.Clear();
            rows.Add(new ActionRule
            {
                Conditions = [new() { Provider = "example.text" }],
                Actions = [new() { Provider = action }],
                AutoRunDefault = true,
            });
        });
        var copy = new CurrentCopy(1, CopyState.Taken, Contents: [ClipContent.OfText("sample")]);
        var writes = new List<string>();
        var engine = new ActionEngine(rules, registry, new TestShell(), new Notices(), new RuleLog(), TimeProvider.System,
            () => Task.FromResult(copy), (text, _, _, _) =>
            {
                writes.Add(text);
                return Task.FromResult(true);
            }, clips => Encoding.UTF8.GetString(clips[0].Data()!), manager.ReloadIfChanged);
        await engine.NewCopy(copy);
        Assert.Single(writes);
        using (state.Lock()) state.WriteSettings(new() { Disabled = [id] });
        await engine.NewCopy(copy with { Sequence = 2 });
        Assert.Single(writes);
        Assert.Null(registry.Action(action));
    }

    [Fact]
    public async Task RefreshReportsOnlyTheFailedAddressesUntilTheNextRefresh()
    {
        using var root = new PluginTestFolder();
        var store = new MarketplaceStore(root.Path, new Uri("https://official.example.com/index.json"));
        var community = new Uri("https://community.example.com/index.json");
        var fail = false;
        using var resolver = new MarketplaceResolver(new MarketplaceSafetyTests.TestHttp(request =>
            fail && request.RequestUri == community
                ? new HttpResponseMessage(HttpStatusCode.BadGateway)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""
                    {"id":"example.marketplace","name":"Example","version":"1","plugins":[]}
                    """) }));
        using var manager = new PluginManager(new(), store, (_, _) => false, resolver: resolver);
        await manager.AddMarketplace(community);
        fail = true;
        await manager.Refresh();
        Assert.False(string.IsNullOrWhiteSpace(manager.RefreshProblems[community]));
        Assert.False(manager.RefreshProblems.ContainsKey(store.OfficialAddress));
        Assert.Equal(2, manager.Marketplaces.Count);
        var failures = manager.RefreshProblems;
        manager.Reload();
        Assert.Same(failures, manager.RefreshProblems);
        fail = false;
        await manager.Refresh();
        Assert.Empty(manager.RefreshProblems);
    }

    [Fact]
    public void AFailedCommitRollsBackTheDirectorySwap()
    {
        using var root = new PluginTestFolder();
        var store = new MarketplaceStore(root.Path);
        var target = Path.Combine(store.InstalledDirectory, Id, "plugin.json");
        var first = ManifestBytes(Id, "1", DemoAction, "one");
        var second = ManifestBytes(Id, "2", DemoAction, "two");
        var address = new Uri("https://plugins.example.com/marketplace.json");
        using var locked = store.Lock();

        store.Install(new(PluginManifest.Parse(first), first, new Dictionary<string, byte[]>()), address, () => { });
        Assert.Throws<ActionException>(() => store.Install(
            new(PluginManifest.Parse(second), second, new Dictionary<string, byte[]>()), address,
            () => throw new ActionException("Test commit failure.")));

        Assert.Equal(first, File.ReadAllBytes(target));
        Assert.Single(Directory.EnumerateDirectories(store.InstalledDirectory));
    }

    [Fact]
    public async Task LocalOverridesFollowScanOrderButBundledAndBuiltInIdsStayReserved()
    {
        using var root = new PluginTestFolder();
        var registry = new ProviderRegistry();
        var store = new MarketplaceStore(root.Path);
        root.Write("plugins/" + Id + "/plugin.json", Encoding.UTF8.GetString(ManifestBytes(Id, "1", DemoAction, "installed")));
        var folder = Path.Combine(root.Path, "local");
        root.Write("local/demo/plugin.json", Encoding.UTF8.GetString(ManifestBytes("example.demo.local", "1", DemoAction, "local")));
        root.Write("local/bad/plugin.json", "{");
        root.Write("local/shout/plugin.json", Encoding.UTF8.GetString(ManifestBytes(
            "com.maccyplus.example-shout", "1", "com.example.fake-shout", "rejected")));
        root.Write("local/other/plugin.json", Encoding.UTF8.GetString(ManifestBytes(
            "com.example.other", "1", "com.maccyplus.example.shout", "rejected")));
        root.Write("local/builtin/plugin.json", Encoding.UTF8.GetString(ManifestBytes(
            "com.example.builtin", "1", "Builtin.contains", "rejected")));

        using var manager = new PluginManager(registry, store, (_, _) => false);
        manager.Reload();
        var changes = 0;
        manager.Changed += (_, _) => changes++;
        manager.SetEnabled("com.maccyplus.example-shout", false);
        manager.AddFolder(folder);

        Assert.Null(registry.Action("com.maccyplus.example.shout"));
        Assert.Null(registry.Action("com.example.fake-shout"));
        Assert.Null(registry.Action("Builtin.contains"));
        Assert.Equal(4, manager.Packages.Count(p => p.State == PluginState.Problem));
        Assert.Equal(new ActionOutcome.Replace("local"), await registry.Action(DemoAction)!.Run(PluginHostTests.Input(""), []));
        manager.RemoveFolder(folder);
        Assert.Equal(new ActionOutcome.Replace("installed"), await registry.Action(DemoAction)!.Run(PluginHostTests.Input(""), []));
        Assert.Equal(3, changes);
    }

    [Fact]
    public async Task ATimeoutReleasesTheHostAndTheNextTurnUsesAFreshOne()
    {
        using var root = new PluginTestFolder();
        var folder = Path.Combine(root.Path, "local");
        root.Write("local/plugin.json", """
            {"id":"com.example.slow","name":"Example","version":"1","description":"Example",
             "providers":[{"id":"example.slow","name":"Example","description":"Example","kind":"condition",
             "engine":"javascript","entry":"main.js"}]}
            """);
        root.Write("local/main.js", """
            let calls = 0;
            function matches(value) {
                calls++;
                if (value === 'slow') while (true) {}
                return calls === 1;
            }
            """);
        var registry = new ProviderRegistry();
        var clock = new TestClock();
        var launches = 0;
        PluginHostTests.TestHost? latest = null;
        using var manager = new PluginManager(registry, new MarketplaceStore(Path.Combine(root.Path, "data")), (_, _) => false,
            (_, _) =>
            {
                Interlocked.Increment(ref launches);
                return latest = new PluginHostTests.TestHost();
            }, clock: clock);
        manager.AddFolder(folder);
        var condition = registry.Condition("example.slow")!;
        Assert.True(await condition.Evaluate(PluginHostTests.Input("normal"), []));
        Assert.False(await condition.Evaluate(PluginHostTests.Input("normal"), []));
        await Assert.ThrowsAsync<ActionException>(() => condition.Evaluate(PluginHostTests.Input("slow"), []).AsTask());
        Assert.True(await condition.Evaluate(PluginHostTests.Input("normal"), []));
        Assert.Equal(2, launches);
        Assert.False(latest!.Closed);
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.True(latest.Closed);
        Assert.True(await condition.Evaluate(PluginHostTests.Input("normal"), []));
        Assert.Equal(3, launches);
    }

    [Fact]
    public void ALocalLinkIsListedAsAProblem()
    {
        if (OperatingSystem.IsWindows()) return; // Creating symbolic links can require special Windows privileges.
        using var root = new PluginTestFolder();
        root.Write("local/plugin.json", """
            {"id":"com.example.link","name":"Example","version":"1","description":"Example",
             "providers":[{"id":"example.link","name":"Example","description":"Example","kind":"action",
             "engine":"javascript","entry":"main.js"}]}
            """);
        var outsider = root.Write("outside.js", "function transform(s) { return s; }");
        File.CreateSymbolicLink(Path.Combine(root.Path, "local", "main.js"), outsider);
        var registry = new ProviderRegistry();
        using var manager = new PluginManager(registry, new MarketplaceStore(Path.Combine(root.Path, "data")), (_, _) => false);
        manager.AddFolder(Path.Combine(root.Path, "local"));
        Assert.Equal(PluginState.Problem, Assert.Single(manager.Packages, p => p.Id == "com.example.link").State);
        Assert.Null(registry.Action("example.link"));
    }

    private static byte[] ManifestBytes(string id, string version, string provider, string text, Capability[]? caps = null) =>
        JsonSerializer.SerializeToUtf8Bytes(new PluginManifest(id, "Example", version, null, "Example", null, null, caps,
            [new ProviderSpec(provider, "Example", "Example", null, ProviderKind.Action, ProviderEngine.Declarative,
                null, new JsonObject { ["transform"] = new JsonArray(new JsonObject { ["op"] = "append", ["text"] = text }) }, null, null)]),
            PluginManifest.Json);

    private sealed class TestClock : TimeProvider
    {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref ticks);
        private TestTimer? timer;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            timer = new TestTimer(this, callback, state);
            timer.Change(dueTime, period);
            return timer;
        }

        internal void Advance(TimeSpan amount)
        {
            var now = Interlocked.Add(ref ticks, amount.Ticks);
            timer?.Fire(now);
        }

        private sealed class TestTimer(TestClock clock, TimerCallback callback, object? state) : ITimer
        {
            private long scheduled;
            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                scheduled = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : clock.GetTimestamp() + dueTime.Ticks;
                return true;
            }
            internal void Fire(long now)
            {
                if (now >= scheduled) callback(state);
            }
            public void Dispose() => scheduled = long.MaxValue;
            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
