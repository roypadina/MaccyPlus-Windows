using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace MaccyPlus.Core.Tests;

public sealed class BuiltinProviderTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("mpw-builtins-").FullName;
    private readonly TestShell shell = new();
    private readonly Notices notices = new();
    private readonly Secrets secrets = new(new RuleProtector());
    private readonly FakeProbe probe = new();

    [Fact]
    public async Task PathActionsAndConditionsStopAtNetworkMappedOrReparsePaths()
    {
        using var http = NtfyProvider.CreateHttpClient();
        var registry = Register(http);
        var parameters = new JsonObject { ["bundleID"] = "example.exe", ["type"] = "file" };
        foreach (var path in new[] { @"\\server\share\example.txt", @"Z:\example.txt", @"C:\Redirected\example.txt",
                     @"\\?\UNC\server\share\example.txt", @"C:\NUL.txt", @"%FOLDER%\example.txt" })
        {
            var input = Input(path, automatic: true);
            foreach (var id in new[] { "builtin.openInApp", "builtin.openFile", "builtin.revealInFinder" })
                await Assert.ThrowsAsync<ActionException>(() => registry.Action(id)!.Run(input, parameters));
            Assert.False(await registry.Condition("builtin.pathType")!.Evaluate(input with { Automatic = false }, parameters));
        }
        Assert.Empty(shell.Opened);
        Assert.DoesNotContain(probe.Queried, path => path.Contains("example.txt", StringComparison.Ordinal));
        Assert.DoesNotContain(probe.Queried, path => path.StartsWith(@"Z:\", StringComparison.Ordinal));
        Assert.DoesNotContain(probe.Queried, path => path.StartsWith(@"\\", StringComparison.Ordinal));

        var local = Input("file:///C:/Local/example.txt", automatic: true);
        Assert.True(await registry.Condition("builtin.pathType")!.Evaluate(local, parameters));
        await registry.Action("builtin.openFile")!.Run(local, parameters);
        Assert.Equal(@"C:\Local\example.txt", Assert.Single(shell.Opened));
    }

    [Fact]
    public async Task SearchAndOpenInAppRespectSchemeAndSearchEncoding()
    {
        using var http = NtfyProvider.CreateHttpClient();
        var registry = Register(http);
        var search = registry.Action("builtin.webSearch")!;
        var query = "a & b+c: /?";
        await search.Run(Input(query, automatic: true), new JsonObject { ["template"] = "https://example.test/?q={query}" });
        Assert.Equal("https://example.test/?q=a%20%26%20b%2Bc:%20/?", Assert.Single(shell.Opened));
        Assert.Equal("https://example.test/a&b+c", BuiltinProviders.BuildSearchUrl("https://example.test/{query}", "a&b+c")!.OriginalString);
        await Assert.ThrowsAsync<ActionException>(() => search.Run(Input(query, automatic: true),
            new JsonObject { ["template"] = "file:///C:/Local/{query}" }));
        foreach (var id in new[] { "builtin.openURL", "builtin.openInApp" })
            await Assert.ThrowsAsync<ActionException>(() => registry.Action(id)!.Run(Input("ftp://example.test", automatic: true),
                new JsonObject { ["bundleID"] = "example.exe" }));
    }

    [Fact]
    public async Task SourceIdsAndUnavailableShortcutAreRecognized()
    {
        using var http = NtfyProvider.CreateHttpClient();
        var registry = Register(http);
        var condition = registry.Condition("builtin.sourceApp")!;
        Assert.True(await condition.Evaluate(Input("test") with { SourceApp = "CODE.EXE" },
            new JsonObject { ["bundleID"] = "com.microsoft.VSCode" }));
        Assert.True(await condition.Evaluate(Input("test") with { SourceApp = "example-terminal.exe" },
            new JsonObject { ["bundleID"] = "com.apple.Terminal" }));
        var shortcut = registry.Action("builtin.runShortcut")!;
        Assert.False(BuiltinProviders.ShowInPicker(shortcut.Descriptor));
        var failure = await Assert.ThrowsAsync<ActionException>(() => shortcut.Run(Input("test"), []));
        Assert.Equal("Apple Shortcuts is unavailable on Windows", failure.Message);
    }

    [Fact]
    public async Task PowerShellRequiresApprovalForTheExactIdAndPassesOnlyTextOnInput()
    {
        using var http = NtfyProvider.CreateHttpClient();
        var approvals = new CommandApprovals(folder, new RuleProtector());
        var registry = Register(http, approvals);
        using var store = new RuleStore(folder, new RuleProtector(), new RuleLog(), watch: false);
        const string script = "$input | Out-Null";
        var config = new ActionConfig { Provider = "builtin.runCommand", Params = new() { ["script"] = script } };
        var copy = new CurrentCopy(1, CopyState.Taken, Contents: [ClipContent.OfText("example text")]);
        var engine = new ActionEngine(store, registry, shell, notices, new RuleLog(), TimeProvider.System,
            () => Task.FromResult(copy), (_, _, _, _) => Task.FromResult(false), clips => Encoding.UTF8.GetString(clips[0].Data()!));
        var usage = new List<string>();
        engine.Usage += usage.Add;
        await engine.Run(config, copy);
        Assert.Contains("Look at this command in Settings first", notices.Messages);
        Assert.Empty(shell.Commands);
        approvals.Approve(config.Id, script);
        await engine.Run(config, copy);
        await engine.Run(config with { Id = Guid.NewGuid() }, copy);
        Assert.Equal((script, "example text"), Assert.Single(shell.Commands));
        Assert.Equal(["ruleActionFailed", "ruleActions", "ruleActionFailed"], usage);
    }

    [Fact]
    public async Task NtfyBuildsExactRequestsAndWithholdsAutomaticFilesAndUnavailablePasswords()
    {
        var handler = new NtfyTransport();
        using var http = new HttpClient(handler);
        var provider = new NtfyProvider(http, secrets, notices, new PathPolicy(probe),
            path => new MemoryStream(Encoding.UTF8.GetBytes(path.StartsWith(@"C:\", StringComparison.Ordinal) ? "file" : "other")));

        var config = new JsonObject
        {
            ["server"] = "example.test/base/",
            ["topic"] = "example+topic",
            ["title"] = "A + B & C",
            ["tags"] = "one,two",
            ["username"] = "sam",
            ["password"] = secrets.Protect("fake-secret", "example.test/base", "sam"),
        };
        var longText = new string('a', 4100);
        Assert.IsType<ActionOutcome.SideEffect>(await provider.Run(Input(longText), config));
        var sent = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, sent.Method);
        Assert.Equal("https://example.test/base/example+topic?title=A%20%2B%20B%20%26%20C&tags=one,two", sent.Url);
        Assert.Equal("Basic " + Convert.ToBase64String("sam:fake-secret"u8.ToArray()), sent.Auth);
        Assert.Equal(longText, Encoding.UTF8.GetString(sent.Data));

        var files = Input(@"C:\one+two.txt", automatic: true) with { Files = [@"C:\one+two.txt", @"C:\three.txt"] };
        Assert.IsType<ActionOutcome.Nothing>(await provider.Run(files, config));
        await provider.Run(files with { Automatic = false }, config);
        Assert.Equal(3, handler.Requests.Count);
        Assert.EndsWith("&filename=one%2Btwo.txt", handler.Requests[1].Url);
        Assert.EndsWith("&filename=three.txt", handler.Requests[2].Url);
        Assert.All(handler.Requests.Skip(1), r => { Assert.Equal(HttpMethod.Put, r.Method); Assert.Equal("file", Encoding.UTF8.GetString(r.Data)); });

        config["server"] = "http://example.test";
        config["username"] = "";
        config["password"] = secrets.Protect("fake-token", "http://example.test", "");
        var image = new byte[] { 137, 80, 78, 71 };
        await provider.Run(Input("") with { Png = () => image }, config);
        var png = handler.Requests[^1];
        Assert.StartsWith("http://example.test/", png.Url);
        Assert.EndsWith("&filename=clipboard.png", png.Url);
        Assert.Equal("Bearer fake-token", png.Auth);
        Assert.Equal(image, png.Data);

        config["username"] = "lee";
        await Assert.ThrowsAsync<ActionException>(() => provider.Run(Input("confidential sample"), config));
        Assert.Equal(4, handler.Requests.Count);
        Assert.Equal("Not sent to ntfy: Enter the password again in Settings", notices.Messages[^1]);
    }

    [Theory]
    [InlineData("server", "[]")]
    [InlineData("username", "{}")]
    public async Task NtfyNeverSendsWhenRoutingFieldsAreMalformed(string key, string value)
    {
        var handler = new NtfyTransport();
        using var http = new HttpClient(handler);
        var provider = new NtfyProvider(http, secrets, notices);
        var parameters = new JsonObject
        {
            ["topic"] = "sample", ["password"] = secrets.Protect("fake-token", null, null), [key] = JsonNode.Parse(value),
        };
        await Assert.ThrowsAsync<ActionException>(() => provider.Run(Input("sample"), parameters));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task OpenInAppNeedsApprovalForAutomaticRunsOnly()
    {
        using var http = NtfyProvider.CreateHttpClient();
        var approvals = new CommandApprovals(folder, new RuleProtector());
        var registry = Register(http, approvals);
        using var store = new RuleStore(folder, new RuleProtector(), new RuleLog(), watch: false);
        var config = new ActionConfig { Provider = "builtin.openInApp", Params = new() { ["bundleID"] = "example.exe" } };
        store.Update(rules =>
        {
            rules.Clear();
            rules.Add(new ActionRule
            {
                Conditions = [new() { Provider = "builtin.kind", Params = new() { ["kind"] = "url" } }],
                Actions = [config], AutoRunDefault = true,
            });
        });
        var copy = new CurrentCopy(1, CopyState.Taken, Contents: [ClipContent.OfText("https://example.test/")]);
        var engine = new ActionEngine(store, registry, shell, notices, new RuleLog(), TimeProvider.System,
            () => Task.FromResult(copy), (_, _, _, _) => Task.FromResult(false), clips => Encoding.UTF8.GetString(clips[0].Data()!));

        await engine.NewCopy(copy);
        Assert.Empty(shell.Opened);
        Assert.Contains("Look at this rule in Settings first", notices.Messages);
        await engine.Run(config, copy);
        Assert.Single(shell.Opened);
        approvals.Approve(config.Id, "example.exe");
        await engine.NewCopy(copy with { Sequence = 5 });
        Assert.Single(shell.Opened);
        approvals.ApproveApp(config.Id, "other.exe");
        await engine.NewCopy(copy with { Sequence = 2 });
        Assert.Single(shell.Opened);
        approvals.ApproveApp(config.Id, "example.exe");
        await engine.NewCopy(copy with { Sequence = 3 });
        Assert.Single(shell.Opened);
        approvals.ApproveApp(config.Id, @"C:\Apps\example.exe");
        await engine.NewCopy(copy with { Sequence = 4 });
        Assert.Equal(2, shell.Opened.Count);
        Assert.Equal(@"C:\Apps\example.exe", Assert.Single(shell.ResolvedLaunches));
        shell.ResolvedApp = @"C:\Other\example.exe";
        await engine.NewCopy(copy with { Sequence = 6 });
        Assert.Equal(2, shell.Opened.Count);

        shell.ResolvedApp = "Example.Family!Editor";
        approvals.ApproveApp(Guid.NewGuid(), shell.ResolvedApp);
        await engine.NewCopy(copy with { Sequence = 7 });
        Assert.Equal(2, shell.Opened.Count);
        approvals.ApproveApp(config.Id, shell.ResolvedApp);
        await engine.NewCopy(copy with { Sequence = 8 });
        Assert.Equal(3, shell.Opened.Count);
        Assert.Equal(shell.ResolvedApp, shell.ResolvedLaunches[^1]);
    }

    [Fact]
    public async Task ProductionNtfyTransportDoesNotFollowRedirects()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        listener.Start();
        var server = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        var respond = Respond();
        using var http = NtfyProvider.CreateHttpClient();
        var provider = new NtfyProvider(http, secrets, notices);
        await Assert.ThrowsAsync<ActionException>(() => provider.Run(Input("sample"),
            new JsonObject { ["server"] = server, ["topic"] = "first" }, stop.Token));
        await respond;
        Assert.False(listener.Pending());
        Assert.Equal("Not sent to ntfy: The server answered HTTP 307", Assert.Single(notices.Messages));

        async Task Respond()
        {
            using var connection = await listener.AcceptTcpClientAsync(stop.Token);
            await using var stream = connection.GetStream();
            using var reader = new StreamReader(stream, leaveOpen: true);
            Assert.Equal("POST /first HTTP/1.1", await reader.ReadLineAsync(stop.Token));
            while (await reader.ReadLineAsync(stop.Token) is { Length: > 0 }) { }
            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                "HTTP/1.1 307 Temporary Redirect\r\nLocation: " + server + "/second\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), stop.Token);
        }
    }

    private ProviderRegistry Register(HttpClient http, CommandApprovals? approvals = null)
    {
        var registry = new ProviderRegistry();
        var paths = new PathPolicy(probe, environment: _ => @"\\server\share");
        BuiltinProviders.Register(registry, shell, paths, new NtfyProvider(http, secrets, notices, paths),
            approvals ?? new CommandApprovals(folder, new RuleProtector()), () => ["example-terminal.exe"]);
        return registry;
    }

    private static PluginInput Input(string text, bool automatic = false) => new(text, ValueClassifier.Kinds(text), null, [], () => null, automatic);
    public void Dispose() => Directory.Delete(folder, recursive: true);

    private sealed class FakeProbe : IPathProbe
    {
        public readonly List<string> Queried = [];
        public bool IsFixedDrive(string root) => root == @"C:\";
        public FileAttributes? Attributes(string path)
        {
            Queried.Add(path);
            return path switch
            {
                @"C:\Redirected" => FileAttributes.Directory | FileAttributes.ReparsePoint,
                @"C:\" or @"C:\Local" => FileAttributes.Directory,
                @"C:\Local\example.txt" => FileAttributes.Normal,
                _ => null,
            };
        }
    }

    private sealed class NtfyTransport : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url, string? Auth, byte[] Data)> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.Method, request.RequestUri!.OriginalString, request.Headers.Authorization?.ToString(),
                await request.Content!.ReadAsByteArrayAsync(cancellationToken)));
            return new(HttpStatusCode.OK);
        }
    }
}
