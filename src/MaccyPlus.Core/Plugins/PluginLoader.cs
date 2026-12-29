using System.Reflection;

namespace MaccyPlus.Core;

public enum PluginState { Loaded, Disabled, NeedsConsent, Problem }

public sealed record PluginPackage(
    string? Id, string Name, string? Version, ProviderSource Source, string SourceKey, bool Enabled,
    PluginState State, string? Problem, IReadOnlyList<ProviderDescriptor> Providers, IReadOnlyList<Capability> Capabilities);

internal sealed class PluginLoader(Version appVersion, PluginLaunch launch, TimeProvider clock,
    Func<string, string?, bool> sourceApp, Action<PluginPackage, string> runtimeProblem)
{
    private const string EmbeddedRoot = "BundledPlugins/";
    private static readonly Assembly Assembly = typeof(PluginLoader).Assembly;
    private static readonly string[] Bundled = Assembly.GetManifestResourceNames()
        .Where(name => name.StartsWith(EmbeddedRoot, StringComparison.Ordinal) && name.EndsWith("/plugin.json", StringComparison.Ordinal))
        .Order(StringComparer.Ordinal).ToArray();

    private sealed record Candidate(PluginPackage Package, PluginManifest? Manifest, Func<string, string>? Script);

    internal sealed record LoadResult(PluginPackage[] Packages, PluginSession[] Sessions);
    private sealed record ProviderRegistration(IConditionProvider? Condition, IActionProvider? Action);

    internal LoadResult Load(ProviderRegistry registry, MarketplaceStore store, PluginSettings settings)
    {
        var bundled = Bundled.Select(ReadBundled).ToArray();
        var reserved = ReservedIds(registry, bundled);
        var packages = new List<PluginPackage>();
        var sessions = new List<PluginSession>();
        var providers = new Dictionary<(ProviderKind, string), ProviderRegistration>();

        foreach (var candidate in bundled.Concat(Scan(store.InstalledDirectory, store))
                     .Concat(settings.LocalFolders.SelectMany(folder => Scan(folder, null))))
        {
            var package = candidate.Package;
            var manifest = candidate.Manifest;
            if (manifest is null)
            {
                packages.Add(package);
                continue;
            }
            var caps = package.Capabilities;
            var enabled = !settings.Disabled.Contains(manifest.Id);
            var problem = package.Source.Kind != SourceKind.Bundled && UsesReservedId(manifest, reserved)
                ? "The package uses a reserved package or provider id." : null;
            var state = problem is not null ? PluginState.Problem
                : !enabled ? PluginState.Disabled
                : caps.Except(CapabilityManager.Get(settings, package.SourceKey, manifest.Id)).Any() ? PluginState.NeedsConsent
                : PluginState.Loaded;
            package = package with { Enabled = enabled, State = state, Problem = problem };
            if (state != PluginState.Loaded)
            {
                packages.Add(package);
                continue;
            }

            var scripts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var registrations = new List<(ProviderDescriptor Descriptor, IConditionProvider? Condition, IActionProvider? Action)>();
            PluginSession? session = null;
            for (var i = 0; i < manifest.Providers.Count; i++)
            {
                var spec = manifest.Providers[i];
                var descriptor = package.Providers[i];
                try
                {
                    if (spec.Engine == ProviderEngine.Declarative)
                    {
                        var action = spec.Kind == ProviderKind.Action ? new DeclarativeEngine.Action(descriptor, spec.Declarative) : null;
                        var condition = spec.Kind == ProviderKind.Condition
                            ? new DeclarativeEngine.Condition(descriptor, spec.Declarative, sourceApp) : null;
                        registrations.Add((descriptor, condition, action));
                    }
                    else
                    {
                        var entry = spec.Entry!;
                        if (!scripts.TryGetValue(entry, out var script)) scripts.Add(entry, script = candidate.Script!(entry));
                        session ??= new PluginSession(manifest.Id, package.SourceKey, launch, clock,
                            message => runtimeProblem(package, message));
                        var action = spec.Kind == ProviderKind.Action
                            ? new PluginSession.Action(descriptor, session, entry, script, spec.Function ?? "transform") : null;
                        var condition = spec.Kind == ProviderKind.Condition
                            ? new PluginSession.Condition(descriptor, session, entry, script, spec.Function ?? "matches") : null;
                        registrations.Add((descriptor, condition, action));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or ActionException)
                {
                    problem = "A JavaScript entry is missing, unsafe, or invalid.";
                }
            }
            if (session is not null) sessions.Add(session);
            if (problem is not null) package = package with { State = PluginState.Problem, Problem = problem };
            packages.Add(package);
            foreach (var registration in registrations)
                providers[(registration.Descriptor.Kind, registration.Descriptor.Id)] =
                    new(registration.Condition, registration.Action);
        }

        registry.RemovePlugins();
        foreach (var registration in providers.Values)
        {
            if (registration.Condition is not null) registry.Add(registration.Condition);
            else registry.Add(registration.Action!);
        }
        return new(packages.ToArray(), sessions.ToArray());
    }

    internal bool IsReserved(PluginManifest manifest, ProviderRegistry registry) =>
        UsesReservedId(manifest, ReservedIds(registry, Bundled.Select(ReadBundled)));

    private static HashSet<string> ReservedIds(ProviderRegistry registry, IEnumerable<Candidate> bundled)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ids.UnionWith(registry.Actions.Select(p => p.Descriptor).Concat(registry.Conditions.Select(p => p.Descriptor))
            .Where(p => p.Source.Kind == SourceKind.Builtin).Select(p => p.Id));
        foreach (var candidate in bundled)
        {
            if (candidate.Package.Id is { } id) ids.Add(id);
            ids.UnionWith(candidate.Package.Providers.Select(p => p.Id));
        }
        return ids;
    }

    private static bool UsesReservedId(PluginManifest manifest, HashSet<string> reserved)
    {
        bool Reserved(string id) => id.StartsWith("builtin.", StringComparison.OrdinalIgnoreCase) || reserved.Contains(id);
        return Reserved(manifest.Id) || manifest.Providers.Any(spec => Reserved(spec.Id));
    }

    private Candidate ReadBundled(string resource)
    {
        var prefix = resource[..^"plugin.json".Length];
        var source = new ProviderSource(SourceKind.Bundled);
        return ReadPackage(source, prefix, null, () => ReadEmbedded(resource, PluginManifest.MaxManifestBytes),
            entry => PluginFiles.DecodeScript(ReadEmbedded(prefix + entry, PluginManifest.MaxScriptBytes)));
    }

    private static byte[] ReadEmbedded(string resource, int limit)
    {
        using var stream = Assembly.GetManifestResourceStream(resource) ?? throw new FileNotFoundException();
        return PluginFiles.Read(stream, limit);
    }

    private IReadOnlyList<Candidate> Scan(string root, MarketplaceStore? store)
    {
        var list = new List<Candidate>();
        var scanningSource = store is null ? new ProviderSource(SourceKind.Local, root) : store.InstalledSource(null);
        try
        {
            if (!Directory.Exists(root))
            {
                if (store is null) list.Add(Bad(scanningSource, root, null, "A local plugin folder could not be read."));
                return list;
            }
            PluginFiles.RequireUnlinked(root);
            if (store is null && File.Exists(Path.Combine(root, "plugin.json"))) list.Add(ReadDisk(root, null));
            foreach (var folder in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
            {
                if (Path.GetFileName(folder).StartsWith('.')) continue;
                try
                {
                    var attributes = File.GetAttributes(folder);
                    if ((attributes & FileAttributes.Hidden) != 0) continue;
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        list.Add(Bad(scanningSource, folder, null, "Linked plugin folders cannot be loaded."));
                        continue;
                    }
                    if (File.Exists(Path.Combine(folder, "plugin.json"))) list.Add(ReadDisk(folder, store));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    list.Add(Bad(scanningSource, folder, null, "A plugin folder could not be read."));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ActionException or ArgumentException)
        {
            list.Add(Bad(scanningSource, root, null, "A plugin folder could not be read."));
        }
        return list;
    }

    private Candidate ReadDisk(string folder, MarketplaceStore? store)
    {
        var source = store is null ? new ProviderSource(SourceKind.Local, folder) : store.InstalledSource(null);
        var key = store is null ? LocalKey(folder) : "installed";
        var expectedId = store is null ? null : Path.GetFileName(folder);
        try
        {
            if (store is not null && MarketplaceStore.ReadSource(folder) is { } address)
            {
                source = store.InstalledSource(address);
                key = address.AbsoluteUri;
            }
            return ReadPackage(source, key, expectedId,
                () => PluginFiles.Read(Path.Combine(folder, "plugin.json"), PluginManifest.MaxManifestBytes),
                entry => PluginFiles.DecodeScript(PluginFiles.Read(PluginFiles.Entry(folder, entry), PluginManifest.MaxScriptBytes)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ActionException or ArgumentException)
        {
            return Bad(source, key, expectedId, "The installed package source could not be read.");
        }
    }

    internal static string LocalKey(string folder) =>
        "local:" + (OperatingSystem.IsWindows() ? folder.ToUpperInvariant() : folder);

    private Candidate ReadPackage(ProviderSource source, string key, string? expectedId, Func<byte[]> read, Func<string, string> script)
    {
        try
        {
            var manifest = PluginManifest.Parse(read(), appVersion);
            if (expectedId is not null && !string.Equals(expectedId, manifest.Id, StringComparison.OrdinalIgnoreCase))
                return Bad(source, key, expectedId, "The installed package id does not match its folder.");
            var package = new PluginPackage(manifest.Id, manifest.Name, manifest.Version, source, key, true,
                PluginState.Loaded, null, manifest.Descriptors(source), manifest.Capabilities ?? []);
            return new(package, manifest, script);
        }
        catch (PluginManifestException ex) { return Bad(source, key, expectedId, ex.Message); }
        catch (ActionException ex) { return Bad(source, key, expectedId, ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Bad(source, key, expectedId, "The package manifest could not be read.");
        }
    }

    private static Candidate Bad(ProviderSource source, string key, string? id, string message) =>
        new(new(id, "Invalid plugin package", null, source, key, false, PluginState.Problem, message, [], []), null, null);
}
