using System.Windows;
using MaccyPlus.Core;
using Microsoft.Win32;
using PadinaDesign;
using static PadinaDesign.PD;

namespace MaccyPlus.App.Settings;

internal sealed partial class SettingsPages
{
    private const string FilterProviders = "Filter providers by name or description";
    private string pluginFilter = "", pluginStatus = "";
    private bool pluginBusy, refreshedIndexes;
    private Action? fillPluginPage;

    private UIElement Plugins()
    {
        var builtIn = new PDGroup("Built-in", "Core conditions and actions that ship with MaccyPlus. Always available.", null);
        var installed = new PDGroup("Plugins", "Providers supplied by installed plugin packages, grouped by package.", null);
        var markets = new PDGroup("Marketplaces");
        var available = new PDGroup("Available plugins");
        var folders = new PDGroup("Local folders (dev)");
        var status = Text("", PDFont.SmallStrong, PDColor.SecondaryInk, wrap: true).Margin(24, 0, 24, 5);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(status, System.Windows.Automation.AutomationLiveSetting.Polite);
        var search = new PDSearch(FilterProviders, value => { pluginFilter = value; FillPage(); }, FilterProviders, "Clear Filter")
        {
            Value = pluginFilter,
        }.Margin(24, 4, 24, 10);
        var body = Fill(new PDPane(builtIn, installed, markets, available, folders), top: V(0, search, status));
        FillPage();
        body.Loaded += (_, _) =>
        {
            fillPluginPage = FillPage;
            FillPage();
            if (owner is not null && !refreshedIndexes && !pluginBusy)
                _ = RefreshMarkets();
        };
        body.Unloaded += (_, _) =>
        {
            if (fillPluginPage == FillPage) fillPluginPage = null;
        };
        return body;

        void FillPage()
        {
            var descriptors = Providers(ProviderKind.Condition).Concat(Providers(ProviderKind.Action));
            var builtins = descriptors.Where(d => d.Source.Kind == SourceKind.Builtin && Matches(d.Name, d.Description))
                .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Select(ProviderRow).ToArray();
            builtIn.Set(builtins.Length > 0 ? builtins : [new PDNothing("No built-in providers match your search.")]);
            var packages = model.Plugins.Packages;
            var packageRows = packages.Where(p => Matches(p.Name, p.Problem ?? "") || p.Providers.Any(d => Matches(d.Name, d.Description)))
                .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).SelectMany(PackageRows).ToArray();
            installed.Set(packageRows.Length > 0 ? packageRows :
                [new PDNothing(pluginFilter.Length == 0 ? "No plugins installed yet. Browse a marketplace below to add some." : "No installed plugins match your search.")]);

            var indices = pictureMarketplaces ?? model.Plugins.Marketplaces;
            var addresses = pictureMarketplaces?.Select(listing => listing.Address).ToArray() ?? PluginRead(() => model.Plugins.MarketplaceAddresses);
            var marketRows = addresses.Select(address => (UIElement)MarketplaceRow(address, indices.FirstOrDefault(index => index.Address == address))).ToList();
            marketRows.Add(Buttons(
                PluginButton("Refresh", () => _ = RefreshMarkets(), "Check for available plugins"),
                PluginButton("Add marketplace…", () => ShowSheet("Add marketplace", 470, MarketplaceSheet), glyph: PDGlyph.Add),
                PluginButton("Reload Plugins", () => Try(model.Plugins.Reload, "Plugins could not be loaded."), "Read installed plugins and local folders again")));
            markets.Set([.. marketRows]);

            var entries = indices.SelectMany(m => m.Index.Plugins.Where(p => Matches(p.Name, p.Description))
                .Select(entry => AvailableRow(m, entry, packages))).ToArray();
            available.Set(entries.Length > 0 ? entries : [new PDNothing(pluginFilter.Length > 0
                ? "No available plugins match your search." : "Refresh a marketplace to see available plugins.")]);

            var local = PluginRead(() => model.Plugins.LocalFolders);
            var paths = local.Select(path => (UIElement)new PDLine(path, control: PluginButton("Remove", () =>
                Try(() => model.Plugins.RemoveFolder(path), "The local folder could not be removed."),
                "Stop loading plugins from this folder").Named("Stop loading this folder"))).ToList();
            if (paths.Count == 0) paths.Add(new PDNothing("Add a folder to load plugins from disk during development."));
            paths.Add(Buttons(PluginButton("Add folder…", AddFolder, glyph: PDGlyph.Add)));
            folders.Set([.. paths]);
            status.Text = pluginStatus;
            status.Visibility = pluginStatus.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private IReadOnlyList<T> PluginRead<T>(Func<IReadOnlyList<T>> read)
    {
        try { return read(); }
        catch (ActionException e) { pluginStatus = e.Message; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { pluginStatus = "Plugin settings could not be read."; }
        return [];
    }

    private bool Matches(string title, string detail) => title.Contains(pluginFilter, StringComparison.CurrentCultureIgnoreCase) ||
        detail.Contains(pluginFilter, StringComparison.CurrentCultureIgnoreCase);

    private UIElement ProviderRow(ProviderDescriptor provider)
    {
        var unsupported = provider.Id == BuiltinProviders.RunShortcutId ? " Apple Shortcuts is unavailable on Windows." : "";
        return new PDBlock(V(4,
            new PDFlow(6, Text(provider.Name, PDFont.BodyStrong, wrap: true),
                new PDPill(provider.Kind.ToString(), provider.Kind == ProviderKind.Action ? "\uE945" : PDGlyph.Search,
                    provider.Kind == ProviderKind.Action ? PDRole.News : PDRole.Quiet),
                Text(provider.Engine.ToString(), PDFont.Small, PDColor.SecondaryInk), ProviderInfo(provider)),
            Text(provider.Description + unsupported, PDFont.Small, PDColor.SecondaryInk, wrap: true)));
    }

    private IEnumerable<UIElement> PackageRows(PluginPackage package)
    {
        var source = package.Source.Kind switch
        {
            SourceKind.Bundled => "Bundled with MaccyPlus",
            SourceKind.Marketplace when package.Source.IsVerified => "MaccyPlus Official Marketplace",
            SourceKind.Marketplace => "Marketplace",
            _ => "Local folder",
        };
        var detail = string.Join(" · ", new[] { source, package.Version }.Where(word => !string.IsNullOrEmpty(word)));
        if (package.Source.Kind == SourceKind.Local && package.Source.Payload is { } path) detail += $"\n{path}";
        if (package.Source.Kind == SourceKind.Marketplace && Uri.TryCreate(package.SourceKey, UriKind.Absolute, out var address))
            detail += $"\n{address.AbsoluteUri}";
        var controls = new PDFlow(6, Verified(package.Source.IsVerified),
            package.State == PluginState.NeedsConsent ? PluginButton("Review Permissions", () => ReviewPackage(package)) : null,
            package.Source.Kind == SourceKind.Marketplace && package.Id is { } id
                ? PluginButton("Uninstall", () =>
                {
                    if (PDWindow.Ask(owner, "Uninstall plugin?", $"Uninstall {package.Name}?", "Uninstall", danger: true))
                        Try(() => model.Plugins.Uninstall(id), "The plugin could not be uninstalled.");
                }) : null);
        var row = new PDLine(package.Name, detail, controls);
        row.Problem = package.Problem ?? (package.State == PluginState.NeedsConsent
            ? "This plugin needs your permission before it can run." : "");
        yield return row;
        if (package.Id is { } packageId)
        {
            var on = new PDToggle($"Enable {package.Name}", package.Enabled, value =>
            {
                if (!Try(() => model.Plugins.SetEnabled(packageId, value), "The plugin could not be changed."))
                    fillPluginPage?.Invoke();
            }) { IsEnabled = !pluginBusy };
            yield return on;
        }
        foreach (var provider in package.Providers.Where(d => Matches(package.Name, "") || Matches(d.Name, d.Description)))
            yield return ProviderRow(provider);
    }

    private PDLine MarketplaceRow(Uri address, MarketplaceListing? listing)
    {
        var official = address == MarketplaceResolver.OfficialAddress;
        var row = new PDLine(listing?.Index.Name ?? (official ? "MaccyPlus Official Marketplace" : "Marketplace"), address.AbsoluteUri,
            new PDFlow(6, official ? Verified(true) : null, !official ? PluginButton("Remove",
                () => Try(() => model.Plugins.RemoveMarketplace(address), "The marketplace could not be removed.")).Named("Remove marketplace") : null));
        if (refreshedIndexes && listing is null && !pluginBusy) row.Problem = "This marketplace could not be loaded.";
        return row;
    }

    private PDLine AvailableRow(MarketplaceListing listing, MarketplaceEntry entry, IReadOnlyList<PluginPackage> packages)
    {
        var installed = packages.FirstOrDefault(package => string.Equals(package.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
        var bundled = installed?.Source.Kind == SourceKind.Bundled && listing.IsVerified;
        var sameSource = bundled || installed?.SourceKey == listing.Address.AbsoluteUri;
        var update = !bundled && sameSource && Version.TryParse(entry.Version, out var next) &&
            Version.TryParse(installed?.Version, out var current) && next > current;
        UIElement action = installed is null || update
            ? PluginButton(update ? "Update" : "Install", () => _ = Install(listing, entry))
            : new PDPill(sameSource ? "Installed" : "Installed from another source", PDGlyph.Check, PDRole.Done);
        return new PDLine(entry.Name, $"{entry.Description}\n{listing.Index.Name} · {entry.Version}",
            new PDFlow(6, Verified(listing.IsVerified), action));
    }

    private static PDPill Verified(bool verified) => new(verified ? "Verified" : "Unverified",
        verified ? PDGlyph.Check : PDGlyph.Warning, verified ? PDRole.Done : PDRole.Waiting);

    private PDButton PluginButton(string label, Action click, string tip = "", string? glyph = null)
    {
        var button = Small(label, click, tip, glyph);
        button.IsEnabled = !pluginBusy;
        return button;
    }

    private Task RefreshMarkets() => PluginWork("Refreshing marketplaces…", async stop =>
    {
        try { await model.Plugins.Refresh(stop); }
        finally { refreshedIndexes = true; }
    });

    private async Task Install(MarketplaceListing listing, MarketplaceEntry entry)
    {
        await PluginWork("Reading plugin…", async stop =>
        {
            try { await model.Plugins.Install(listing.Address, entry.Id, stop: stop); }
            catch (PluginConsentRequiredException e) when (!stop.IsCancellationRequested)
            {
                IReadOnlyCollection<Capability>? granted = null;
                ShowSheet("Plugin permissions", 490, close => ConsentSheet(entry.Name, e.Capabilities, true, () =>
                {
                    granted = e.Capabilities;
                    close();
                }, close));
                if (granted is not null) await model.Plugins.Install(listing.Address, entry.Id, granted, stop);
            }
        });
    }

    private async Task<bool> PluginWork(string working, Func<CancellationToken, Task> operation)
    {
        if (pluginBusy || disposed) return false;
        pluginBusy = true;
        pluginStatus = working;
        fillPluginPage?.Invoke();
        var stop = closed.Token;
        try
        {
            await operation(stop);
            pluginStatus = "";
            return true;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return false; }
        catch (ActionException e) { pluginStatus = e.Message; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            pluginStatus = "The plugin operation could not be completed.";
        }
        finally
        {
            pluginBusy = false;
            if (!disposed) fillPluginPage?.Invoke();
        }
        return false;
    }

    private void ReviewPackage(PluginPackage package)
    {
        if (package.Id is null) return;
        IReadOnlyList<Capability> granted = [];
        if (!Try(() => granted = model.Plugins.Capabilities.GrantedCapabilities(package.SourceKey, package.Id),
                "Plugin permissions could not be read.")) return;
        var missing = package.Capabilities.Except(granted).ToArray();
        ShowSheet("Plugin permissions", 490, close => ConsentSheet(package.Name, missing, false, () =>
        {
            if (Try(() => model.Plugins.GrantCapabilities(package, missing), "Plugin permissions could not be saved.")) close();
        }, close));
    }

    internal static FrameworkElement ConsentSheet(string name, IReadOnlyList<Capability> permissions, bool install, Action allow, Action cancel)
    {
        var rows = permissions.Select(permission => new PDLine(permission switch
        {
            Capability.FileRead => "Read files from your PC.",
            Capability.FileWrite => "Write or modify files on your PC.",
            Capability.Network => "Send the text you run it on, which may include passwords, over the network.",
            _ => "Store data persistently on your PC.",
        }, glyph: PDGlyph.Check)).ToArray();
        return new PDSetupSheet($"“{name}” requests permissions",
            install ? "If you install this plugin, it will be able to do the following." : "If you allow this plugin, it will be able to do the following.",
            new PDGroup("", rows),
            [Small("Cancel", cancel).Cancel(), new PDButton(install ? "Install anyway" : "Allow", allow, "", PDButtonKind.Filled)],
            sign: new PDSign(PDRole.Waiting, PDGlyph.Warning, 36));
    }

    internal FrameworkElement MarketplaceSheet(Action close)
    {
        var field = new PDField("Marketplace URL", "", _ => { }, "https://example.com/marketplace.json", width: 240, mono: true);
        PDButton add = null!;
        add = new PDButton("Add", async () =>
        {
            if (!Uri.TryCreate(field.Box.Text.Trim(), UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps ||
                address.Host.Length == 0 || address.UserInfo.Length != 0)
            {
                field.Problem = "Enter a valid HTTPS URL.";
                return;
            }

            add.IsEnabled = false;
            field.IsEnabled = false;
            field.Problem = "";
            var saved = await PluginWork("Adding marketplace…", async stop => await model.Plugins.AddMarketplace(address, stop));
            if (saved) close();
            else
            {
                field.IsEnabled = add.IsEnabled = true;
                field.Problem = pluginStatus;
            }
        }, "", PDButtonKind.Filled).Default();
        return new PDSetupSheet("Add marketplace", "Enter the URL of a marketplace.json index.",
            new PDGroup("", field), [Small("Cancel", close).Cancel(), add],
            sign: new PDSign(PDRole.News, "\uE774", 36));
    }

    private void AddFolder()
    {
        if (owner is null) return;
        var dialog = new OpenFolderDialog { Title = "Choose a local plugin folder" };
        if (dialog.ShowDialog(owner) == true)
            Try(() => model.Plugins.AddFolder(dialog.FolderName), "The local folder could not be added.");
    }
}
