using System.IO;
using System.Windows;
using MaccyPlus.App.Platform;
using MaccyPlus.App.Settings;
using MaccyPlus.Core;
using PadinaDesign;

namespace Pictures;

internal static class SettingsPictures
{
    public static int Save(string folder, bool dark, IReadOnlySet<string> only, double scale)
    {
        var failures = 0;
        var theme = dark ? "dark" : "light";
        foreach (var scene in Scenes())
        {
            if (only.Count > 0 && !only.Contains(scene.Name)) continue;
            try
            {
                using var sample = new Sample();
                scene.Prepare?.Invoke(sample);
                var rule = scene.Rule is { } name ? sample.Model.Rules.Rules.First(rule => rule.Name == name).Id : (Guid?)null;
                using var view = new SettingsPages(sample.Model, page: scene.Page, rule: rule,
                    pictureMarketplaces: scene.Page == "Plugins" ? Marketplaces(sample) : null);
                var body = scene.Sheet?.Invoke(view) ?? view.Pages;
                PDPicture.Save(body, Path.Combine(folder, $"{scene.Name}-{theme}.png"),
                    scene.Width, scene.Height, scale, scene.Title, rounded: true);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"{scene.Name}-{theme}: {e.GetType().Name}");
                failures++;
            }
        }
        return failures;
    }

    private sealed record Scene(string Name, string Page = "General", string? Rule = null, Action<Sample>? Prepare = null,
        Func<SettingsPages, FrameworkElement>? Sheet = null, double Width = SettingsWindow.DefaultWidth,
        double Height = SettingsWindow.DefaultHeight, string Title = "MaccyPlus Settings");

    private static IReadOnlyList<MarketplaceListing> Marketplaces(Sample sample)
    {
        var source = new MarketplacePluginSource("url", Url: "https://example.com/plugin.json");
        var bundled = sample.Model.Plugins.Packages.Where(package => package.Source.Kind == SourceKind.Bundled && package.Id is not null)
            .Select(package => new MarketplaceEntry(package.Id!, package.Name, package.Providers.FirstOrDefault()?.Description ?? "",
                package.Version ?? "1.0.0", null, package.Providers.FirstOrDefault()?.Kind ?? ProviderKind.Action, null, package.Capabilities, source, null));
        return
        [
            new(MarketplaceResolver.OfficialAddress, new("maccyplus-official", "MaccyPlus Official Marketplace", "1.0.0", null, null,
                bundled.ToArray())) { IsVerified = true },
            new(new Uri("https://example.com/marketplace.json"), new("example-tools", "Example Tools", "1.0.0", null, null,
            [
                new("example.paste-notes", "Paste to notes", "Add copied text to a notes file.", "1.0.0", null,
                    ProviderKind.Action, null, [Capability.FileWrite], source, null),
            ])),
        ];
    }

    private static IEnumerable<Scene> Scenes()
    {
        foreach (var page in SettingsWindow.PageNames)
        {
            var name = $"settings-{page.ToLowerInvariant()}";
            var rule = page == "Actions" ? "Open ticket" : null;
            yield return new(name, page, rule);
            yield return new(name + "-whole", page, rule, Height: 0);
        }

        yield return new("settings-appearance-other", "Appearance", Prepare: sample =>
            sample.Model.Settings.Update(s => s with
            {
                PopupPosition = PopupPosition.LastPosition, OpenPreviewAutomatically = false, ShowFooter = false,
            }));
        yield return new("settings-ignore-empty", "Ignore", Prepare: sample =>
            sample.Model.Settings.Update(s => s with { IgnoredFormats = [], IgnoreRegexp = [], IgnoredApps = [] }), Height: 0);
        yield return new("settings-actions-none", "Actions");
        yield return new("settings-actions-command", "Actions", "Format a date", Prepare: sample =>
            sample.Model.Rules.Update(rules => rules.Add(new()
            {
                Name = "Format a date",
                Conditions = [new() { Provider = "builtin.kind", Params = new() { ["kind"] = "text" } }],
                Actions = [new() { Provider = BuiltinProviders.RunCommandId, Params = new() { ["script"] = "$text = [Console]::In.ReadToEnd()\n$text.Trim()" } }],
            })), Height: 0);
        yield return new("settings-sheet-terminal", Sheet: view => view.TerminalAppsSheet(() => { }),
            Width: 480, Height: 0, Title: "Terminal apps");
        yield return new("settings-sheet-add-marketplace", Sheet: view => view.MarketplaceSheet(() => { }),
            Width: 470, Height: 0, Title: "Add marketplace");
        yield return new("settings-sheet-consent", Sheet: _ => SettingsPages.ConsentSheet("Paste to notes",
                [Capability.FileRead, Capability.FileWrite, Capability.Network, Capability.Storage], true, () => { }, () => { }),
            Width: 490, Height: 0, Title: "Plugin permissions");
        yield return new("settings-sheet-programs", Sheet: view => view.ProgramPicker(
                [new InstalledApp("Microsoft Edge", @"C:\Apps\Edge\msedge.exe"),
                 new InstalledApp("Notepad", @"C:\Apps\Notepad\notepad.exe"),
                 new InstalledApp("Windows Terminal", @"C:\Apps\Terminal\WindowsTerminal.exe")], false, _ => { }, () => { }),
            Width: 540, Height: 0, Title: "Choose a program");
    }
}
