using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace MaccyPlus.Core.Tests;

public sealed class MarketplaceSafetyTests
{
    [Fact]
    public async Task EveryGitHubFileUsesTheSameResolvedCommit()
    {
        const string commit = "0123456789abcdef0123456789abcdef01234567";
        var manifest = Encoding.UTF8.GetBytes("""
            {"id":"com.example.demo","name":"Demo","version":"1","description":"Example",
             "providers":[{"id":"demo","name":"Demo","description":"Example","kind":"action",
             "engine":"javascript","entry":"scripts/main.js"}]}
            """);
        var visited = new List<Uri>();
        using var resolver = new MarketplaceResolver(new TestHttp(request =>
        {
            var uri = request.RequestUri!;
            visited.Add(uri);
            return uri.Host == "api.github.com"
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$"""{"sha":"{{commit}}"}""") }
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(uri.AbsolutePath.EndsWith("plugin.json", StringComparison.Ordinal)
                        ? manifest : Encoding.UTF8.GetBytes("function transform(text) { return text; }")),
                };
        }));
        var entry = new MarketplaceEntry("com.example.demo", "Demo", "Example", "1", null, ProviderKind.Action,
            null, null, new MarketplacePluginSource("github", "example/plugins", "main", "plugins/demo"),
            Convert.ToHexStringLower(SHA256.HashData(manifest)));
        var download = await resolver.Download(entry, new Version(2, 14), CancellationToken.None);
        Assert.Single(download.Scripts);
        Assert.Equal(3, visited.Count);
        Assert.All(visited.Skip(1), uri => Assert.Contains($"/{commit}/plugins/demo/", uri.AbsolutePath));
    }

    [Fact]
    public async Task RejectsANonHttpsRedirectBeforeMakingTheNextRequest()
    {
        var requests = 0;
        using var resolver = new MarketplaceResolver(new TestHttp(_ =>
        {
            requests++;
            var result = new HttpResponseMessage(HttpStatusCode.Redirect);
            result.Headers.Location = new Uri("http://example.com/marketplace.json");
            return result;
        }));
        await Assert.ThrowsAsync<ActionException>(() =>
            resolver.FetchIndex(new Uri("https://example.com/marketplace.json"), CancellationToken.None));
        Assert.Equal(1, requests);
    }

    internal sealed class TestHttp(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(response(request));
    }
}
