using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;

namespace MaccyPlus.Core.Tests;

/// <summary>
/// Against a real ntfy server on this computer, only when MACCYPLUS_LIVE_NTFY has its address (a throwaway `ntfy serve`, with the user
/// sam / made-up-pass and a topic "locked" that only sam may use). Never against a public server.
/// </summary>
public class LiveNtfyTests
{
    private static readonly string? Server = Environment.GetEnvironmentVariable("MACCYPLUS_LIVE_NTFY");
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    [Fact]
    public async Task TextPicturesFilesAndSignInArrive()
    {
        if (Server is null) return;
        Assert.True(new Uri(Server).IsLoopback);
        var folder = Directory.CreateTempSubdirectory("maccyplus-live").FullName;
        using var http = NtfyProvider.CreateHttpClient();
        var secrets = new Secrets(new RuleProtector());
        var provider = new NtfyProvider(http, secrets, new Silent(), openFile: _ => File.OpenRead(Path.Combine(folder, "note & plan.txt")));
        await File.WriteAllTextAsync(Path.Combine(folder, "note & plan.txt"), "a made-up file");
        var topic = $"t{Guid.NewGuid():N}";
        JsonObject To(string name, string? user = null, string? pass = null) => new()
        {
            ["server"] = Server, ["topic"] = name, ["title"] = "כותרת + 1", ["tags"] = "maccyplus,computer", ["username"] = user,
            ["password"] = pass is null ? null : secrets.Protect(pass, Server, user),
        };

        await provider.Run(Input("שלום 🙂\nsecond line"), To(topic));
        await provider.Run(Input("", png: Png), To(topic));
        await provider.Run(Input(@"C:\Users\sam\note & plan.txt", files: [@"C:\Users\sam\note & plan.txt"]), To(topic));
        await provider.Run(Input(new string('x', 6000)), To(topic));
        await provider.Run(Input("behind a sign-in"), To("locked", "sam", "made-up-pass"));
        var refused = await Assert.ThrowsAsync<ActionException>(() => provider.Run(Input("no"), To("locked", "sam", "wrong")));
        Assert.Contains("401", refused.Message);
        Assert.Contains("403", (await Assert.ThrowsAsync<ActionException>(() => provider.Run(Input("no"), To("locked")))).Message);

        var messages = await Messages(http, topic);
        Assert.Equal(4, messages.Count);
        Assert.Equal("שלום 🙂\nsecond line", messages[0]["message"]!.GetValue<string>());
        Assert.Equal("כותרת + 1", messages[0]["title"]!.GetValue<string>());
        Assert.Equal(["maccyplus", "computer"], messages[0]["tags"]!.AsArray().Select(t => t!.GetValue<string>()));
        Assert.Equal("clipboard.png", messages[1]["attachment"]!["name"]!.GetValue<string>());
        Assert.Equal(Png, await http.GetByteArrayAsync(messages[1]["attachment"]!["url"]!.GetValue<string>()));
        Assert.Equal("note & plan.txt", messages[2]["attachment"]!["name"]!.GetValue<string>());
        Assert.NotNull(messages[3]["attachment"]);
        Assert.Equal("behind a sign-in", (await Messages(http, "locked", "sam:made-up-pass"))[^1]["message"]!.GetValue<string>());
        Directory.Delete(folder, recursive: true);
    }

    private static PluginInput Input(string text, byte[]? png = null, string[]? files = null) =>
        new(text, new HashSet<ValueKind> { ValueKind.Text }, null, files ?? [], () => png);

    private static async Task<List<JsonNode>> Messages(HttpClient http, string topic, string? login = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{Server}/{topic}/json?poll=1&since=all");
        if (login is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(login)));
        using var response = await http.SendAsync(request);
        return [.. (await response.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonNode.Parse(line)!).Where(m => m["event"]!.GetValue<string>() == "message")];
    }

    private sealed class Silent : INotices
    {
        public void Show(string text) { }
        public void Beep() { }
    }
}
