using System.Text.Json;

namespace MaccyPlus.Core;

internal sealed class PluginSettings
{
    public List<string> Marketplaces { get; init; } = [];
    public List<string> LocalFolders { get; init; } = [];
    public HashSet<string> Disabled { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, Capability[]> Grants { get; init; } = new(StringComparer.Ordinal);
}

/// <summary>Marketplace URLs, installed files and the local settings shared by app and CLI.</summary>
public sealed class MarketplaceStore
{
    private const string StateFile = "plugin-state.json";
    private const string SourceFile = ".source.json";
    private const string BackupPrefix = ".rollback-";
    private readonly string data;

    public MarketplaceStore(string dataDirectory, Uri? officialAddress = null)
    {
        data = PluginFiles.Base(dataDirectory);
        OfficialAddress = officialAddress ?? MarketplaceResolver.OfficialAddress;
        MarketplaceResolver.RequireHttps(OfficialAddress);
        InstalledDirectory = Path.Combine(data, "plugins");
    }

    public Uri OfficialAddress { get; }
    public string InstalledDirectory { get; }
    internal string StatePath => Path.Combine(data, StateFile);

    internal ProviderSource InstalledSource(Uri? address)
    {
        if (address is null) return new(SourceKind.Marketplace, "user-installed");
        return new(SourceKind.Marketplace, address == OfficialAddress ? "maccyplus-official" : address.AbsoluteUri);
    }

    internal FileLock Lock()
    {
        try
        {
            Directory.CreateDirectory(data);
            PluginFiles.RequireUnlinked(data);
            var mutex = Path.Combine(data, ".plugins.lock");
            try { PluginFiles.RequireUnlinked(mutex); }
            catch (FileNotFoundException) { }
            return FileLock.Take(mutex, TimeSpan.FromSeconds(5));  // the app and the command line
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ActionException("Plugin storage is busy or unavailable.");
        }
    }

    internal PluginSettings ReadSettings()
    {
        try
        {
            var bytes = PluginFiles.Read(StatePath, 512 * 1024);
            var state = JsonSerializer.Deserialize<PluginSettings>(bytes, PluginManifest.Json);
            if (state is null || state.Marketplaces is null || state.LocalFolders is null || state.Disabled is null
                || state.Grants is null || state.Marketplaces.Any(item => !TryAddress(item, out _))
                || state.LocalFolders.Any(string.IsNullOrWhiteSpace) || state.Disabled.Any(id => !PluginManifest.IsSafePackageId(id))
                || state.Grants.Values.Any(caps => caps is null))
                throw new JsonException();
            return new PluginSettings
            {
                Marketplaces = state.Marketplaces, LocalFolders = state.LocalFolders,
                Disabled = new(state.Disabled, StringComparer.OrdinalIgnoreCase), Grants = state.Grants,
            };
        }
        catch (FileNotFoundException) { return new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new ActionException("Plugin settings could not be read.");
        }
    }

    internal void WriteSettings(PluginSettings settings)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(settings, PluginManifest.Json);
        if (bytes.Length > 512 * 1024) throw new ActionException("Plugin settings exceed their size limit.");
        var temp = Path.Combine(data, $".plugin-state-{Guid.NewGuid():N}");
        try
        {
            WriteNew(temp, bytes);
            File.Move(temp, StatePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ActionException("Plugin settings could not be saved.");
        }
        finally { TryDeleteFile(temp); }
    }

    internal IReadOnlyList<Uri> Addresses(PluginSettings settings) =>
        new[] { OfficialAddress }.Concat(settings.Marketplaces.Select(text => new Uri(text))).Distinct().ToArray();

    internal static Uri? ReadSource(string folder)
    {
        try
        {
            var saved = JsonSerializer.Deserialize<string>(PluginFiles.Read(Path.Combine(folder, SourceFile), 8 * 1024));
            return TryAddress(saved, out var address) ? address : throw new ActionException("Invalid installed package source.");
        }
        catch (FileNotFoundException) { return null; }
        catch (JsonException) { throw new ActionException("Invalid installed package source."); }
    }

    internal void Install(PluginDownload download, Uri address, Action commit)
    {
        var id = download.Manifest.Id;
        var staging = Path.Combine(InstalledDirectory, $".stage-{Guid.NewGuid():N}");
        var target = Path.Combine(InstalledDirectory, id);
        var backup = Path.Combine(InstalledDirectory, BackupPrefix + id);
        try
        {
            Directory.CreateDirectory(InstalledDirectory);
            PluginFiles.RequireUnlinked(InstalledDirectory);
            Recover(id);
            Directory.CreateDirectory(staging);
            foreach (var (path, bytes) in download.Scripts)
            {
                var dest = PluginFiles.Entry(staging, path);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                WriteNew(dest, bytes);
            }
            WriteNew(Path.Combine(staging, "plugin.json"), download.ManifestBytes);
            WriteNew(Path.Combine(staging, SourceFile), JsonSerializer.SerializeToUtf8Bytes(address.AbsoluteUri));

            var existed = Directory.Exists(target);
            if (existed)
            {
                PluginFiles.RequireUnlinked(target);
                Directory.Move(target, backup);
            }
            try
            {
                Directory.Move(staging, target);
                try { commit(); }
                catch
                {
                    Directory.Move(target, staging);
                    throw;
                }
            }
            catch
            {
                if (existed) Directory.Move(backup, target);
                throw;
            }
            if (existed) TryDeleteDirectory(backup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ActionException("The plugin package could not be installed.");
        }
        finally { TryDeleteDirectory(staging); }
    }

    internal void Recover()
    {
        if (!Directory.Exists(InstalledDirectory)) return;
        PluginFiles.RequireUnlinked(InstalledDirectory);
        foreach (var folder in Directory.EnumerateDirectories(InstalledDirectory, BackupPrefix + "*"))
        {
            var id = Path.GetFileName(folder)[BackupPrefix.Length..];
            if (!PluginManifest.IsSafePackageId(id)) continue;
            try { Recover(id); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ActionException) { }
        }
    }

    private void Recover(string id)
    {
        var backup = Path.Combine(InstalledDirectory, BackupPrefix + id);
        if (!Directory.Exists(backup)) return;
        PluginFiles.RequireUnlinked(backup);
        var target = Path.Combine(InstalledDirectory, id);
        if (Directory.Exists(target)) Directory.Delete(backup, recursive: true);
        else Directory.Move(backup, target);
    }

    internal void Remove(string id)
    {
        var target = Path.Combine(InstalledDirectory, id);
        try
        {
            if (!Directory.Exists(InstalledDirectory)) return;
            PluginFiles.RequireUnlinked(InstalledDirectory);
            Recover(id);
            if (!Directory.Exists(target)) return;
            PluginFiles.RequireUnlinked(target);
            var removed = Path.Combine(InstalledDirectory, $".removed-{Guid.NewGuid():N}");
            Directory.Move(target, removed);
            TryDeleteDirectory(removed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ActionException("The plugin package could not be uninstalled.");
        }
    }

    private static bool TryAddress(string? value, out Uri? address) =>
        Uri.TryCreate(value, UriKind.Absolute, out address)
        && address.Scheme == Uri.UriSchemeHttps && address.Host.Length > 0 && address.UserInfo.Length == 0
        && address.Fragment.Length == 0;

    private static void WriteNew(string path, byte[] bytes)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(bytes);
        file.Flush(flushToDisk: true);
    }

    private static void TryDeleteFile(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDeleteDirectory(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            PluginFiles.RequireUnlinked(folder);
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ActionException) { }
    }
}
