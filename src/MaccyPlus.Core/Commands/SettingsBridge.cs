namespace MaccyPlus.Core;

/// <summary>Gives the command line the app's own settings files. The locks are the app's: neither loses the other's change.</summary>
public sealed class SettingsBridge(string folder, ILog log)
{
    private readonly SettingsStore settings = new(folder, log);
    private readonly MarketplaceStore plugins = new(folder);

    public CommandSettings Read()
    {
        settings.Reload();
        if (settings.Broken) throw new ActionException("MaccyPlus can't read its settings. Open Settings in the app to repair them.");
        PluginSettings state;
        using (plugins.Lock()) state = plugins.ReadSettings();
        var registry = new ProviderRegistry();
        using var manager = new PluginManager(registry, plugins, (_, _) => false);
        manager.Reload();
        return Settings(state) with
        {
            PluginProviders = [.. registry.Conditions.Select(provider => provider.Descriptor),
                .. registry.Actions.Select(provider => provider.Descriptor)],
        };
    }

    public void Update(Func<CommandSettings, CommandSettings> edit)
    {
        using var locked = plugins.Lock();
        var state = plugins.ReadSettings();
        settings.Reload();
        var before = Settings(state);
        var after = edit(before);
        if (!after.TerminalApps.SequenceEqual(before.TerminalApps) &&
            !settings.Update(s => s with { TerminalApps = [.. after.TerminalApps] }))
            throw new ActionException("The settings could not be saved.");
        if (after.Disabled.SequenceEqual(before.Disabled) && after.LocalFolders.SequenceEqual(before.LocalFolders)) return;
        plugins.WriteSettings(new()
        {
            Marketplaces = state.Marketplaces, Grants = state.Grants, LocalFolders = [.. after.LocalFolders.Select(Path.GetFullPath)],
            Disabled = new(after.Disabled, StringComparer.OrdinalIgnoreCase),
        });
    }

    private CommandSettings Settings(PluginSettings state) => new()
    {
        TerminalApps = settings.Current.TerminalApps, Disabled = [.. state.Disabled], LocalFolders = state.LocalFolders,
        Marketplaces = plugins.Addresses(state).Select(url => url.AbsoluteUri).ToArray(),
    };
}
