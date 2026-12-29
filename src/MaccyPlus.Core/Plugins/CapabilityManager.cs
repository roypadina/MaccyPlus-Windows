namespace MaccyPlus.Core;

public sealed class CapabilityManager(MarketplaceStore store)
{
    public IReadOnlyList<Capability> GrantedCapabilities(string source, string packageId)
    {
        using var locked = store.Lock();
        return Get(store.ReadSettings(), source, packageId);
    }

    public bool NeedsConsent(string source, string packageId, IReadOnlyList<Capability> declared) =>
        declared.Count != 0 && declared.Except(GrantedCapabilities(source, packageId)).Any();

    public void Grant(string source, string packageId, IEnumerable<Capability> capabilities)
    {
        using var locked = store.Lock();
        var settings = store.ReadSettings();
        Grant(settings, source, packageId, capabilities);
        store.WriteSettings(settings);
    }

    public void RevokeAll(string source, string packageId)
    {
        using var locked = store.Lock();
        var settings = store.ReadSettings();
        if (settings.Grants.Remove(Key(source, packageId))) store.WriteSettings(settings);
    }

    internal static void Grant(PluginSettings settings, string source, string packageId, IEnumerable<Capability> capabilities)
    {
        var merged = Get(settings, source, packageId).Union(capabilities).ToArray();
        if (merged.Length != 0) settings.Grants[Key(source, packageId)] = merged;
    }

    internal static Capability[] Get(PluginSettings settings, string source, string packageId) =>
        settings.Grants.GetValueOrDefault(Key(source, packageId)) ?? [];

    internal static string Key(string source, string packageId) => source + "\0" + packageId.ToUpperInvariant();
}
