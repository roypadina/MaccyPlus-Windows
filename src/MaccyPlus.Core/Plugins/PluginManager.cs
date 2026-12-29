namespace MaccyPlus.Core;

/// <summary>Owns plugin registrations. Call reloads and mutations on the registry's owning thread.</summary>
public sealed class PluginManager : IDisposable
{
    private readonly object gate = new();
    private readonly ProviderRegistry registry;
    private readonly MarketplaceStore store;
    private readonly Version appVersion;
    private readonly PluginLoader loader;
    private readonly MarketplaceResolver resolver;
    private readonly bool ownsResolver;
    private readonly Dictionary<Uri, MarketplaceListing> indexes = [];
    private IReadOnlyList<PluginPackage> packages = [];
    private PluginSession[] sessions = [];
    private bool disposed;

    public PluginManager(ProviderRegistry registry, MarketplaceStore store, Func<string, string?, bool> sourceApp,
        PluginLaunch? launch = null, Version? appVersion = null, TimeProvider? clock = null, MarketplaceResolver? resolver = null)
    {
        this.registry = registry;
        this.store = store;
        this.appVersion = appVersion ?? PluginManifest.AppVersion;
        this.resolver = resolver ?? new MarketplaceResolver();
        ownsResolver = resolver is null;
        loader = new(this.appVersion, launch ?? ((_, _) => throw new ActionException("An isolated plugin host is unavailable.")),
            clock ?? TimeProvider.System, sourceApp, ReportRuntimeProblem);
        Capabilities = new(store);
    }

    public event EventHandler? Changed;
    public CapabilityManager Capabilities { get; }
    public IReadOnlyList<PluginPackage> Packages { get { lock (gate) return packages; } }

    public IReadOnlyList<MarketplaceListing> Marketplaces
    {
        get { lock (gate) return indexes.Values.OrderByDescending(listing => listing.IsVerified).ToArray(); }
    }

    public IReadOnlyList<string> LocalFolders => Read(settings => settings.LocalFolders.ToArray());
    public IReadOnlyList<Uri> MarketplaceAddresses => Read(store.Addresses);

    public void Reload() => Mutate(_ => false);

    public void SetEnabled(string packageId, bool enabled) => Mutate(settings =>
    {
        CheckId(packageId);
        return enabled ? settings.Disabled.Remove(packageId) : settings.Disabled.Add(packageId);
    });

    public void AddFolder(string folder)
    {
        var full = LocalFolder(folder);
        if (!Directory.Exists(full)) throw new ActionException("A local plugin folder could not be read.");
        Mutate(settings =>
        {
            if (settings.LocalFolders.Contains(full, PathComparer)) return false;
            settings.LocalFolders.Add(full);
            return true;
        });
    }

    public void RemoveFolder(string folder)
    {
        var full = LocalFolder(folder);
        Mutate(settings =>
        {
            foreach (var package in packages.Where(package => package.Id is not null && package.Source.Kind == SourceKind.Local
                         && (PathComparer.Equals(package.Source.Payload, full)
                             || PathComparer.Equals(Path.GetDirectoryName(package.Source.Payload), full))))
                settings.Grants.Remove(CapabilityManager.Key(package.SourceKey, package.Id!));
            return settings.LocalFolders.RemoveAll(path => PathComparer.Equals(path, full)) != 0;
        });
    }

    public async Task<MarketplaceListing> AddMarketplace(Uri address, CancellationToken stop = default)
    {
        var index = await resolver.FetchIndex(address, address != store.OfficialAddress, stop);
        var listing = Listing(address, index);
        lock (gate)
        {
            EnsureActive();
            using var locked = store.Lock();
            var settings = store.ReadSettings();
            if (!store.Addresses(settings).Contains(address))
            {
                settings.Marketplaces.Add(address.AbsoluteUri);
                store.WriteSettings(settings);
            }
            indexes[address] = listing;
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return listing;
    }

    public void RemoveMarketplace(Uri address)
    {
        if (address == store.OfficialAddress) return;
        lock (gate)
        {
            EnsureActive();
            using var locked = store.Lock();
            var settings = store.ReadSettings();
            if (settings.Marketplaces.RemoveAll(value => new Uri(value) == address) != 0) store.WriteSettings(settings);
            indexes.Remove(address);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task Refresh(CancellationToken stop = default)
    {
        var addresses = MarketplaceAddresses;
        var refreshed = await Task.WhenAll(addresses.Select(async address =>
        {
            try { return Listing(address, await resolver.FetchIndex(address, address != store.OfficialAddress, stop)); }
            catch (ActionException) { return null; }
        }));
        lock (gate)
        {
            EnsureActive();
            using var locked = store.Lock();
            var current = store.Addresses(store.ReadSettings());
            foreach (var item in refreshed)
                if (item is not null && current.Contains(item.Address))
                    indexes[item.Address] = item;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task Install(Uri marketplace, string packageId, IReadOnlyCollection<Capability>? approved = null,
        CancellationToken stop = default)
    {
        CheckId(packageId);
        MarketplaceEntry entry;
        lock (gate)
        {
            EnsureActive();
            entry = indexes.GetValueOrDefault(marketplace)?.Index.Plugins.FirstOrDefault(p => p.Id == packageId)
                ?? throw new ActionException("The package is not listed in that marketplace.");
        }
        var download = await resolver.Download(entry, appVersion, stop);
        stop.ThrowIfCancellationRequested();

        Mutate(settings =>
        {
            if (!store.Addresses(settings).Contains(marketplace))
                throw new ActionException("The marketplace was removed before the package could be installed.");
            if (loader.IsReserved(download.Manifest, registry))
                throw new ActionException("The package uses a reserved package or provider id.");

            var source = marketplace.AbsoluteUri;
            var declared = download.Manifest.Capabilities ?? [];
            var missing = declared.Except(CapabilityManager.Get(settings, source, packageId)).ToArray();
            if (missing.Except(approved ?? []).Any()) throw new PluginConsentRequiredException(source, packageId, missing);
            CapabilityManager.Grant(settings, source, packageId, missing);
            var settingsChanged = settings.Disabled.Remove(packageId) || missing.Length != 0;
            store.Install(download, marketplace, () =>
            {
                if (settingsChanged) store.WriteSettings(settings);
            });
            return false;
        });
    }

    public void Uninstall(string packageId) => Mutate(settings =>
    {
        CheckId(packageId);
        if (packages.Any(package => package.Source.Kind == SourceKind.Bundled && SameId(package, packageId)))
            return settings.Disabled.Add(packageId);
        foreach (var package in packages.Where(package => package.Source.Kind == SourceKind.Marketplace && SameId(package, packageId)))
            settings.Grants.Remove(CapabilityManager.Key(package.SourceKey, packageId));
        store.Remove(packageId);
        settings.Disabled.Remove(packageId);
        return true;
    });

    public void GrantCapabilities(PluginPackage package, IReadOnlyCollection<Capability> approved) => Mutate(settings =>
    {
        var current = packages.FirstOrDefault(item => item.Id == package.Id && item.SourceKey == package.SourceKey);
        if (current?.Id is null) throw new ActionException("The plugin package is no longer available.");
        var grants = current.Capabilities.Intersect(approved).ToArray();
        CapabilityManager.Grant(settings, current.SourceKey, current.Id, grants);
        return grants.Length != 0;
    });

    private MarketplaceListing Listing(Uri address, Marketplace index) => new(address, index) { IsVerified = address == store.OfficialAddress };

    private T Read<T>(Func<PluginSettings, T> read)
    {
        lock (gate)
        {
            EnsureActive();
            using var locked = store.Lock();
            return read(store.ReadSettings());
        }
    }

    private void Mutate(Func<PluginSettings, bool> update)
    {
        lock (gate)
        {
            EnsureActive();
            using var locked = store.Lock();
            var settings = store.ReadSettings();
            if (update(settings)) store.WriteSettings(settings);
            try { store.Recover(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ActionException) { }
            var result = loader.Load(registry, store, settings);
            foreach (var session in sessions) session.Dispose();
            packages = result.Packages;
            sessions = result.Sessions;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void ReportRuntimeProblem(PluginPackage package, string message)
    {
        lock (gate)
        {
            // A reload may have already retired the session that reported this error.
            if (!packages.Any(item => ReferenceEquals(item, package))) return;
            packages = packages.Select(item => ReferenceEquals(item, package)
                ? item with { State = PluginState.Problem, Problem = message } : item).ToArray();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static string LocalFolder(string folder)
    {
        try { return PluginFiles.FullPath(folder); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            throw new ActionException("Invalid local plugin folder.");
        }
    }

    private static void CheckId(string id)
    {
        if (!PluginManifest.IsSafePackageId(id)) throw new ActionException("Invalid Windows package id.");
    }

    private static bool SameId(PluginPackage package, string id) =>
        string.Equals(package.Id, id, StringComparison.OrdinalIgnoreCase);

    private void EnsureActive() => ObjectDisposedException.ThrowIf(disposed, this);

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            registry.RemovePlugins();
            foreach (var session in sessions) session.Dispose();
            sessions = [];
            packages = [];
            if (ownsResolver) resolver.Dispose();
        }
    }
}

public sealed class PluginConsentRequiredException(string source, string packageId, IReadOnlyList<Capability> capabilities)
    : Exception("The plugin requires consent for additional capabilities.")
{
    public string SourceKey { get; } = source;
    public string PackageId { get; } = packageId;
    public IReadOnlyList<Capability> Capabilities { get; } = capabilities;
}
