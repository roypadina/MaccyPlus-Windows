using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Shapes;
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
        var builtInCount = Text("", PDFont.SmallStrong, PDColor.SecondaryInk).Margin(0, 0, 12);
        var installedCount = Text("", PDFont.SmallStrong, PDColor.SecondaryInk).Margin(0, 0, 12);
        var builtIn = new PDGroup("Built-in", "Core conditions and actions that ship with MaccyPlus. Always available.", builtInCount);
        var installed = new PDGroup("Plugins", "Providers supplied by installed plugin packages, grouped by package.", installedCount);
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
            if (disposed) return; // Loaded can come after the window was closed
            var descriptors = Providers(ProviderKind.Condition).Concat(Providers(ProviderKind.Action));
            var builtins = descriptors.Where(d => d.Source.Kind == SourceKind.Builtin && d.Id != BuiltinProviders.RunShortcutId)
                .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            var builtInRows = builtins.Where(d => Matches(d.Name, d.Description))
                .Select(d => ProviderRow(d).Margin(16, 0, 16, 0)).ToArray();
            builtInCount.Text = $"{builtins.Length}";
            builtIn.Set(builtInRows.Length > 0 ? builtInRows : [new PDNothing("No built-in providers match your search.")]);
            var packages = model.Plugins.Packages;
            var indices = pictureMarketplaces ?? model.Plugins.Marketplaces;
            var packageRows = packages.Select(p => (Package: p, Description: PackageDescription(p, indices)))
                .Where(p => Matches(p.Package.Name, p.Description) || Matches("", p.Package.Problem ?? "") ||
                    p.Package.Providers.Select(WindowsProviderWords).Any(d => Matches(d.Name, d.Description)))
                .OrderBy(p => p.Package.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(p => PackageRow(p.Package, p.Description)).ToArray();
            installedCount.Text = $"{packages.Count}";
            installed.Set(packageRows.Length > 0 ? packageRows :
                [new PDNothing(pluginFilter.Length == 0 ? "No plugins installed yet. Browse a marketplace below to add some." : "No installed plugins match your search.")]);

            var addresses = pictureMarketplaces?.Select(listing => listing.Address).ToArray() ?? PluginRead(() => model.Plugins.MarketplaceAddresses);
            var marketRows = addresses.Select(address => (UIElement)MarketplaceRow(address, indices.FirstOrDefault(index => index.Address == address),
                model.Plugins.RefreshProblems.GetValueOrDefault(address))).ToList();
            marketRows.Add(Buttons(
                PluginButton("Refresh", () => _ = RefreshMarkets(), "Check for available plugins", PDGlyph.Refresh),
                PluginButton("Add marketplace…", () => ShowSheet("Add marketplace", 470, close => MarketplaceSheet(close)), glyph: PDGlyph.Add),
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

    private static ProviderDescriptor WindowsProviderWords(ProviderDescriptor provider) =>
        provider.Id == "com.maccyplus.terminal-source" && provider.Source.Kind == SourceKind.Bundled
            ? provider with
            {
                Description = "Matches text copied from a known terminal, such as Windows Terminal, PowerShell, or Warp.",
                LongHelp = "Matches the copy source against your Terminal apps list. Pair it with Soft-wrapped text to unwrap only command output.",
            }
            : provider;

    private FrameworkElement ProviderRow(ProviderDescriptor provider)
    {
        var about = ProviderInfo(provider);
        if (about is not null) about.Width = 18;
        return V(0,
            new PDFlow(8, Words(provider.Name, PDFont.BodyStrong),
                new PDPill(provider.Kind.ToString(), provider.Kind == ProviderKind.Action ? "\uE945" : PDGlyph.Filter,
                    provider.Kind == ProviderKind.Action ? PDRole.News : PDRole.Quiet),
                Text(provider.Engine == ProviderEngine.JavaScript ? "JavaScript" : provider.Engine.ToString(), PDFont.Small, PDColor.SecondaryInk), about),
            Words(provider.Description, PDFont.Small, PDColor.SecondaryInk).Margin(0, 0, 0, 3)).Margin(0, 3, 0, 3);
    }

    private static string PackageDescription(PluginPackage package, IReadOnlyList<MarketplaceListing> indices) => package.Source.Kind switch
    {
        SourceKind.Bundled => SettingsPackageText.BundledDescription(package.Id),
        SourceKind.Marketplace => indices.FirstOrDefault(index => index.Address.AbsoluteUri == package.SourceKey)?.Index.Plugins
            .FirstOrDefault(entry => string.Equals(entry.Id, package.Id, StringComparison.OrdinalIgnoreCase))?.Description ?? "",
        _ => "",
    };

    private FrameworkElement PackageRow(PluginPackage package, string description)
    {
        var bundled = package.Source.Kind == SourceKind.Bundled;
        var marketplace = package.Source.Kind == SourceKind.Marketplace;
        var source = bundled ? "Bundled" : marketplace ? "Installed" : "Local";
        var heading = new PDFlow(8, Words(package.Name, PDFont.BodyStrong), new PDPill(source, PDGlyph.Folder, PDRole.Quiet),
            package.Source.IsVerified || bundled ? null : Verified(false));
        var enable = package.Id is { } packageId ? Check($"Enable {package.Name}", package.Enabled, value =>
        {
            if (!Try(() => model.Plugins.SetEnabled(packageId, value), "The plugin could not be changed."))
                fillPluginPage?.Invoke();
        }) : null;
        if (enable is not null) enable.IsEnabled = !pluginBusy;
        var controls = new PDFlow(8, enable,
            package.State == PluginState.NeedsConsent ? PluginButton("Review Permissions", () => ReviewPackage(package)) : null,
            (marketplace || bundled && package.Enabled) && package.Id is { } id ? PluginButton("Uninstall", () =>
            {
                if (PDWindow.Ask(owner, "Uninstall plugin?", $"Uninstall {package.Name}?", "Uninstall", danger: true))
                    Try(() => model.Plugins.Uninstall(id), "The plugin could not be uninstalled.");
            }, glyph: PDGlyph.Delete) : null);
        var problem = package.Problem ?? (package.State == PluginState.NeedsConsent
            ? "This plugin needs your permission before it can run." : "");
        var path = package.Source.Kind == SourceKind.Local ? package.Source.Payload :
            marketplace && Uri.TryCreate(package.SourceKey, UriKind.Absolute, out var address) ? address.AbsoluteUri : null;
        var header = V(3, PackageHeading(heading, controls),
            description.Length > 0 && package.Providers.All(d => d.Description != description) ? Words(description, PDFont.Small, PDColor.SecondaryInk) : null,
            path is not null ? Words(path, PDFont.Small, PDColor.SecondaryInk) : null,
            problem.Length > 0 ? ProblemLine(problem) : null).Margin(16, 5, 16, 4);
        var providers = package.Providers.Select(WindowsProviderWords)
            .Where(d => Matches(package.Name, description) || Matches(d.Name, d.Description)).Select(ProviderRow).ToArray();
        return V(0, header, providers.Length == 0 ? null : InsetRows(providers, indent: 32, leadingDivider: true));
    }

    private static Grid PackageHeading(PDFlow title, PDFlow actions)
    {
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(actions, 1);
        return new Grid
        {
            ColumnDefinitions = { new() { Width = new GridLength(3, GridUnitType.Star) }, new() { Width = new GridLength(2, GridUnitType.Star) } },
            Children = { title, actions },
        };
    }

    private PDLine MarketplaceRow(Uri address, MarketplaceListing? listing, string? problem = null)
    {
        var official = address == MarketplaceResolver.OfficialAddress;
        var row = new PDLine(listing?.Index.Name ?? (official ? "MaccyPlus Official Marketplace" : "Marketplace"), address.AbsoluteUri,
            new PDFlow(6, Verified(official), !official ? PluginButton("Remove",
                () => Try(() => model.Plugins.RemoveMarketplace(address), "The marketplace could not be removed.")).Named("Remove marketplace") : null));
        row.Problem = problem ?? (refreshedIndexes && listing is null && !pluginBusy ? "This marketplace could not be loaded." : "");
        return row;
    }

    private PDLine AvailableRow(MarketplaceListing listing, MarketplaceEntry entry, IReadOnlyList<PluginPackage> packages)
    {
        var installed = packages.FirstOrDefault(package => string.Equals(package.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
        var bundled = installed?.Source.Kind == SourceKind.Bundled && listing.IsVerified;
        var sameSource = bundled || installed?.SourceKey == listing.Address.AbsoluteUri;
        var update = !bundled && sameSource && Version.TryParse(entry.Version, out var next) &&
            Version.TryParse(installed?.Version, out var current) && next > current;
        UIElement action = bundled && installed is { Enabled: false }
            ? PluginButton("Install", () => Try(() => model.Plugins.SetEnabled(entry.Id, true), "The plugin could not be installed."))
            : installed is null || update
                ? PluginButton(update ? "Update" : "Install", () => _ = Install(listing, entry))
                : new PDPill(sameSource ? "Installed" : "Installed from another source", PDGlyph.Check, PDRole.Done);
        return new PDLine(entry.Name, $"{entry.Description}\n{listing.Index.Name} · {entry.Version}",
            new PDFlow(6, listing.IsVerified ? null : Verified(false), action));
    }

    private static PDPill Verified(bool verified) => new(verified ? "Verified" : "Unverified",
        verified ? PDGlyph.Check : PDGlyph.Warning, verified ? PDRole.Ready : PDRole.Turn);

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
        var ink = PDColor.RoleInk(PDRole.Turn);
        var rows = permissions.Distinct().OrderBy(permission => permission.ToString(), StringComparer.Ordinal).Select(permission =>
        {
            var words = Words(permission switch
            {
                Capability.FileRead => "Read files from your PC.",
                Capability.FileWrite => "Write or modify files on your PC.",
                Capability.Network => "Send the text you run it on, which may include passwords, over the network.",
                _ => "Store data persistently on your PC.",
            }, PDFont.Body);
            var mark = new Grid
            {
                Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,
                Children =
                {
                    new Ellipse { StrokeThickness = 1 }.Color(Shape.StrokeProperty, ink),
                    Icon(PDGlyph.Check, 9, ink),
                },
            }.Margin(0, 2, 8);
            return Fill(words, left: mark);
        }).ToArray();
        return Sheet($"“{name}” requests permissions",
            install ? "If you install this plugin, it will be able to:" : "If you allow this plugin, it will be able to:",
            V(6, rows),
            [Small("Cancel", cancel).Cancel(), new PDButton(install ? "Install anyway" : "Allow", allow, "", PDButtonKind.Filled, small: true)],
            sign: new PDSign(PDRole.Turn, PDGlyph.Shield, 36));
    }

    internal FrameworkElement MarketplaceSheet(Action close, string initialAddress = "")
    {
        const string invalid = "That doesn't look like a valid URL.";
        var field = Entry("Marketplace URL", initialAddress, "https://example.com/marketplace.json", _ => { });
        var error = ProblemLine("", out var errorText);
        PDButton add = null!;
        add = new PDButton("Add", async () =>
        {
            if (!Address(out var address)) return;
            add.IsEnabled = field.IsEnabled = false;
            ShowProblem("");
            var saved = await PluginWork("Adding marketplace…", async stop => await model.Plugins.AddMarketplace(address!, stop));
            if (saved) close();
            else
            {
                field.IsEnabled = true;
                add.IsEnabled = Address(out _);
                ShowProblem(pluginStatus);
            }
        }, "", PDButtonKind.Filled, small: true).Default();
        field.TextChanged += (_, _) => Validate();
        field.Loaded += (_, _) => field.Focus();
        Validate();
        return Sheet("Add marketplace", "Enter the URL of a marketplace.json index.",
            V(6, field, error), [Small("Cancel", close).Cancel(), add], sign: new PDSign(PDRole.News, PDGlyph.Globe, 36));

        bool Address(out Uri? address) => Uri.TryCreate(field.Text.Trim(), UriKind.Absolute, out address) &&
            address.Scheme == Uri.UriSchemeHttps && address.Host.Length > 0 && address.UserInfo.Length == 0;

        void Validate()
        {
            add.IsEnabled = Address(out _) && !pluginBusy;
            ShowProblem(field.Text.Length > 0 && !add.IsEnabled ? invalid : "");
        }

        void ShowProblem(string text)
        {
            errorText.Text = text;
            error.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetItemStatus(field, text);
        }
    }

    private void AddFolder()
    {
        if (owner is null) return;
        var dialog = new OpenFolderDialog { Title = "Choose a local plugin folder" };
        if (dialog.ShowDialog(owner) == true)
            Try(() => model.Plugins.AddFolder(dialog.FolderName), "The local folder could not be added.");
    }
}
