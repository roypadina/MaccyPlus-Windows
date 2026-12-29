using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MaccyPlus.Core;

public sealed record Marketplace(string Id, string Name, string Version, string? Description,
    string? Maintainer, IReadOnlyList<MarketplaceEntry> Plugins);

public sealed record MarketplaceEntry(string Id, string Name, string Description, string Version,
    string? MinAppVersion, [property: JsonRequired] ProviderKind Kind, IReadOnlyList<string>? Tags, IReadOnlyList<Capability>? Capabilities,
    MarketplacePluginSource Source, string? Sha256, [property: JsonPropertyName("files")] IReadOnlyDictionary<string, string>? Files = null);

public sealed record MarketplacePluginSource(string Type, string? Repo = null, string? Ref = null,
    string? Path = null, string? Url = null);

public sealed record MarketplaceListing(Uri Address, Marketplace Index)
{
    public bool IsVerified { get; init; }
}

public sealed class MarketplaceResolver : IDisposable
{
    public static Uri OfficialAddress { get; } =
        new("https://raw.githubusercontent.com/roypadina/MaccyPlus-Plugins/main/marketplace.json");

    private const int MaxIndexBytes = 512 * 1024;
    private readonly HttpClient client;

    public MarketplaceResolver() : this(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false,
    }) { }

    internal MarketplaceResolver(HttpMessageHandler handler)
    {
        client = new HttpClient(handler);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MaccyPlus-Windows");
    }

    public Task<Marketplace> FetchIndex(Uri address, CancellationToken stop = default) =>
        FetchIndex(address, address != OfficialAddress, stop);

    internal async Task<Marketplace> FetchIndex(Uri address, bool redirects, CancellationToken stop)
    {
        var raw = await Fetch(address, MaxIndexBytes, redirects, stop);
        try
        {
            var index = JsonSerializer.Deserialize<Marketplace>(raw, PluginManifest.Json);
            if (index is null || string.IsNullOrWhiteSpace(index.Id) || string.IsNullOrWhiteSpace(index.Name)
                || string.IsNullOrWhiteSpace(index.Version) || index.Plugins is null
                || index.Plugins.Any(entry => entry is null || entry.Id is null || entry.Name is null
                    || entry.Version is null || entry.Description is null || entry.Source?.Type is not ("github" or "url")))
                throw new JsonException();
            if (index.Plugins.Select(entry => entry.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != index.Plugins.Count)
                throw new JsonException();
            return index;
        }
        catch (JsonException) { throw new ActionException("Invalid marketplace index."); }
    }

    internal async Task<PluginDownload> Download(MarketplaceEntry entry, Version appVersion, CancellationToken stop)
    {
        if (!PluginManifest.IsSafePackageId(entry.Id)) throw new ActionException("Invalid Windows package id.");
        if (!PluginManifest.Supports(entry.MinAppVersion, appVersion))
            throw new ActionException("This package requires a different version of MaccyPlus.");

        var (folder, pinned) = await PackageFolder(entry.Source, stop);
        var manifestBytes = await Fetch(new Uri(folder, "plugin.json"), PluginManifest.MaxManifestBytes, !pinned, stop);
        Verify(manifestBytes, entry.Sha256);
        var manifestHash = entry.Files?.GetValueOrDefault("plugin.json");
        Verify(manifestBytes, manifestHash);
        if (!pinned && entry.Sha256 is null && manifestHash is null) throw Unsupported();
        var manifest = PluginManifest.Parse(manifestBytes, appVersion);
        if (!string.Equals(entry.Id, manifest.Id, StringComparison.Ordinal) || entry.Version != manifest.Version)
            throw new ActionException("The package identity or version differs from the marketplace index.");

        var scripts = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in manifest.Providers.Where(spec => spec.Engine == ProviderEngine.JavaScript).Select(spec => spec.Entry!))
        {
            if (scripts.ContainsKey(path)) continue;
            var hash = entry.Files?.GetValueOrDefault(path);
            if (!pinned && hash is null) throw Unsupported();
            var script = await Fetch(new Uri(folder, EscapePath(path)), PluginManifest.MaxScriptBytes, !pinned, stop);
            Verify(script, hash);
            PluginFiles.DecodeScript(script);
            scripts.Add(path, script);
        }
        return new(manifest, manifestBytes, scripts);
    }

    private async Task<(Uri Folder, bool Pinned)> PackageFolder(MarketplacePluginSource source, CancellationToken stop)
    {
        if (source.Type == "url")
        {
            if (!Uri.TryCreate(source.Url, UriKind.Absolute, out var address)) throw Unsupported();
            RequireHttps(address);
            if (address.Query.Length != 0 || address.Fragment.Length != 0) throw Unsupported();
            return (new Uri(address.AbsoluteUri.TrimEnd('/') + '/'), false);
        }
        if (source.Type != "github" || source.Repo is not { } repo || source.Ref is not { Length: > 0 and <= 200 } revision
            || revision is "." or "..")
            throw Unsupported();
        var repoParts = repo.Split('/');
        if (repoParts.Length != 2 || repoParts.Any(part => !PluginManifest.SafeComponent(part)
                || part.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-'))))
            throw Unsupported();
        var path = source.Path ?? "";
        if (path.Length > 0 && !path.Split('/').All(PluginManifest.SafeComponent)) throw Unsupported();
        if (!IsHex(revision, 40))
        {
            var commitUrl = new Uri($"https://api.github.com/repos/{repo}/commits/{Uri.EscapeDataString(revision)}");
            var response = await Fetch(commitUrl, MaxIndexBytes, redirects: false, stop);
            try
            {
                using var document = JsonDocument.Parse(response);
                if (!document.RootElement.TryGetProperty("sha", out var sha) || sha.GetString() is not { } commit
                    || !IsHex(commit, 40)) throw Unsupported();
                revision = commit;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw Unsupported(); }
        }
        var subfolder = path.Length == 0 ? "" : EscapePath(path) + '/';
        return (new Uri($"https://raw.githubusercontent.com/{repo}/{revision}/{subfolder}"), true);
    }

    private async Task<byte[]> Fetch(Uri address, int limit, bool redirects, CancellationToken stop)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            for (var hop = 0; ; hop++)
            {
                RequireHttps(address);
                using var request = new HttpRequestMessage(HttpMethod.Get, address);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                if (redirects && hop < 4 && (int)response.StatusCode is 301 or 302 or 303 or 307 or 308
                    && response.Headers.Location is { } next && Uri.TryCreate(address, next, out var destination))
                {
                    address = destination;
                    continue;
                }
                if (response.StatusCode != HttpStatusCode.OK)
                    throw new ActionException($"The marketplace request failed (HTTP {(int)response.StatusCode}).");
                if (response.Content.Headers.ContentLength > limit)
                    throw new ActionException("A marketplace file exceeds its size limit.");
                using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
                using var buffer = new MemoryStream();
                var chunk = new byte[8192];
                int count;
                while ((count = await stream.ReadAsync(chunk, deadline.Token)) != 0)
                {
                    if (buffer.Length + count > limit) throw new ActionException("A marketplace file exceeds its size limit.");
                    buffer.Write(chunk, 0, count);
                }
                return buffer.ToArray();
            }
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException
            || (ex is OperationCanceledException && !stop.IsCancellationRequested))
        {
            throw new ActionException("Could not download a marketplace file.");
        }
    }

    internal static void RequireHttps(Uri address)
    {
        if (!address.IsAbsoluteUri || address.Scheme != Uri.UriSchemeHttps || address.Host.Length == 0
            || address.UserInfo.Length != 0 || address.Fragment.Length != 0) throw Unsupported();
    }

    private static string EscapePath(string path) => string.Join('/', path.Split('/').Select(Uri.EscapeDataString));

    private static bool IsHex(string hash, int digits) => hash.Length == digits && hash.All(Uri.IsHexDigit);

    private static void Verify(byte[] bytes, string? hash)
    {
        if (hash is not null && (!IsHex(hash, 64)
            || !string.Equals(hash, Convert.ToHexStringLower(SHA256.HashData(bytes)), StringComparison.OrdinalIgnoreCase)))
            throw new ActionException("A package checksum did not match the marketplace index.");
    }

    private static ActionException Unsupported() =>
        new("A marketplace source must use HTTPS and provide checksums or a fixed revision.");

    public void Dispose() => client.Dispose();
}

internal sealed record PluginDownload(PluginManifest Manifest, byte[] ManifestBytes, IReadOnlyDictionary<string, byte[]> Scripts);
