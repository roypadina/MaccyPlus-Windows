using System.IO;
using System.Windows;
using MaccyPlus.App.Platform;
using MaccyPlus.App.Settings;
using MaccyPlus.Core;
using PadinaDesign;

namespace Pictures;

internal static class SettingsPictures
{
    private static readonly IReadOnlyDictionary<string, (string Name, string Glyph)> Programs =
        new Dictionary<string, (string Name, string Glyph)>(StringComparer.OrdinalIgnoreCase)
        {
            ["bay-browser.exe"] = ("Bay Browser", PDGlyph.Globe),
            ["field-notes.exe"] = ("Field Notes", PDGlyph.Text),
            ["pocket-terminal.exe"] = ("Pocket Terminal", PDGlyph.Keyboard),
        };

    public static int Save(string folder, bool dark, IReadOnlySet<string> only, double scale)
    {
        var failures = 0;
        var theme = dark ? "dark" : "light";
        foreach (var scene in Scenes())
        {
            if (only.Count > 0 && !only.Contains(scene.Name)) continue;
            try
            {
                using var sample = new Sample(offeredUpdate: scene.Page == "General" ? "2.15.0" : null);
                using var view = scene.View(sample, out var body);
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

    internal sealed record Scene(string Name, string Page = "General", string? Rule = null, Action<Sample>? Prepare = null,
        Func<SettingsPages, FrameworkElement>? Sheet = null, double Width = SettingsWindow.DefaultWidth,
        double Height = SettingsWindow.DefaultHeight, string Title = "MaccyPlus Settings")
    {
        public SettingsPages View(Sample sample, out FrameworkElement body)
        {
            Prepare?.Invoke(sample);
            var rule = Rule is { } name ? sample.Model.Rules.Rules.First(rule => rule.Name == name).Id : (Guid?)null;
            var view = new SettingsPages(sample.Model, page: Page, rule: rule,
                pictureMarketplaces: Page == "Plugins" ? Marketplaces(sample) : null,
                pictureRelease: true, picturePrograms: Programs);
            body = Sheet?.Invoke(view) ?? view.Pages;
            return view;
        }
    }

    private static IReadOnlyList<MarketplaceListing> Marketplaces(Sample sample)
    {
        var source = new MarketplacePluginSource("url", Url: "https://example.com/plugin.json");
        var bundled = sample.Model.Plugins.Packages.Where(package => package.Source.Kind == SourceKind.Bundled && package.Id is not null)
            .Select(package => new MarketplaceEntry(package.Id!, package.Name, SettingsPackageText.BundledDescription(package.Id),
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

    internal static IEnumerable<Scene> Scenes()
    {
        foreach (var page in SettingsWindow.PageNames)
        {
            var name = $"settings-{page.ToLowerInvariant()}";
            var rule = page == "Actions" ? "Open ticket" : null;
            Action<Sample>? prepare = page == "Ignore" ? PrepareIgnore : null;
            yield return new(name, page, rule, Prepare: prepare);
            yield return new(name + "-whole", page, rule, Prepare: prepare, Height: 0);
        }

        yield return new("settings-appearance-other", "Appearance", Prepare: sample =>
            sample.Model.Settings.Update(s => s with
            {
                PopupPosition = PopupPosition.LastPosition, OpenPreviewAutomatically = false, ShowFooter = false,
            }), Height: 0);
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
        yield return new("settings-sheet-add-marketplace", Sheet: view => view.MarketplaceSheet(() => { }, "example.com/marketplace.json"),
            Width: 470, Height: 0, Title: "Add marketplace");
        yield return new("settings-sheet-consent", Sheet: _ => SettingsPages.ConsentSheet("Paste to notes",
                [Capability.FileRead, Capability.FileWrite, Capability.Network, Capability.Storage], true, () => { }, () => { }),
            Width: 490, Height: 0, Title: "Plugin permissions");
        yield return new("settings-sheet-programs", Sheet: view => view.ProgramPicker(
                Programs.Select(app => new InstalledApp(app.Value.Name, $@"C:\Apps\{app.Key}")), false, _ => { }, () => { }),
            Width: 540, Height: 0, Title: "Choose a program");
    }

    private static void PrepareIgnore(Sample sample) => sample.Model.Settings.Update(s => s with
    {
        IgnoredApps = [.. Programs.Keys],
        IgnoredFormats = ["ExcludeClipboardContentFromMonitorProcessing", "Clipboard Viewer Ignore"],
        IgnoreRegexp = ["^private-note:.*$", "[0-9]{16}"],
    });
}
