using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using MaccyPlus.App;
using MaccyPlus.App.Platform;
using MaccyPlus.App.Settings;
using MaccyPlus.Core;
using PadinaDesign;
using Pictures;

namespace MaccyPlus.App.Tests;

public sealed class SettingsPagesTests
{
    [Theory]
    [InlineData(490, 1, false)]
    [InlineData(720, 2, true)]
    public void ConsentShowsTheWholeNetworkPermission(int width, int scale, bool highContrast)
    {
        Ui.Run(() =>
        {
            PDLook.Use(dark: highContrast, highContrast: highContrast);
            try
            {
                var consent = SettingsPages.ConsentSheet("Paste to notes", [Capability.Network, Capability.FileRead],
                    install: true, () => { }, () => { });
                consent.LayoutTransform = new ScaleTransform(scale, scale);
                using var view = new HiddenView(consent, width, 440);
                var network = Assert.Single(Elements<TextBlock>(consent), text => text.Text.EndsWith("over the network.", StringComparison.Ordinal));
                var read = Assert.Single(Elements<TextBlock>(consent), text => text.Text == "Read files from your PC.");
                Assert.Equal(TextWrapping.Wrap, network.TextWrapping);
                Assert.Equal(TextTrimming.None, network.TextTrimming);
                Assert.True(network.ActualHeight > read.ActualHeight);
                var check = Elements<Ellipse>(consent).Last(e => e.ActualWidth is > 13 and < 15);
                var difference = check.TranslatePoint(new Point(), consent).Y - network.TranslatePoint(new Point(), consent).Y;
                Assert.InRange(difference, 0, 4);
            }
            finally { PDLook.Use(dark: false); }
        });
    }

    [Fact]
    public void EmptyActionPaneCentresItsContent()
    {
        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false, rules: false);
            using var settings = new SettingsPages(sample.Model, page: "Actions");
            using var view = new HiddenView(settings.Pages, 1010, 620);
            var empty = Assert.Single(Elements<PDEmpty>(settings.Pages));
            var middle = empty.TranslatePoint(new Point(0, empty.ActualHeight / 2), settings.Pages).Y;
            Assert.InRange(middle, 310, 350);
        });
    }

    [Fact]
    public void ProgramPickerSearchAndButtonsUseTheSelectedProgram()
    {
        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false, rules: false);
            using var settings = new SettingsPages(sample.Model);
            string? chosen = null;
            var sheet = settings.ProgramPicker(
                [new InstalledApp("Bay Browser", @"C:\Apps\bay.exe"), new InstalledApp("Field Notes", @"C:\Apps\notes.exe")],
                false, value => chosen = value, () => { });
            using var view = new HiddenView(sheet, 540, 360);
            var search = Ui.Find<TextBox>(sheet, "Find a program");
            var list = Ui.Find<ListBox>(sheet, "Installed and running programs");
            var browse = Ui.Find<PDButton>(sheet, "Browse…");
            var cancel = Ui.Find<PDButton>(sheet, "Cancel");
            var choose = Ui.Find<PDButton>(sheet, "Choose");
            Assert.True(search.TranslatePoint(new Point(), sheet).Y < list.TranslatePoint(new Point(), sheet).Y);
            Assert.True(browse.ActualWidth < 120);
            Assert.InRange(cancel.TranslatePoint(new Point(cancel.ActualWidth, 0), sheet).X -
                choose.TranslatePoint(new Point(), sheet).X, -9, -7);
            Assert.True(cancel.TranslatePoint(new Point(), sheet).X - browse.ActualWidth > 150);
            Assert.All(list.Items.OfType<ListBoxItem>(), item =>
            {
                Assert.Same(sheet.FindResource("PD.CardItem"), item.Style);
                Assert.Single(Elements<PDSign>(item), sign => sign.Width == 18);
            });
            search.Text = "notes";
            Assert.Single(list.Items);
            list.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, view.Source, 0, Key.Enter)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Assert.Equal("notes.exe", chosen);
        });
    }

    [Fact]
    public void ReleaseSettingsShowUsageAndTheHiddenFooterWarning()
    {
        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false, rules: false);
            sample.Model.Settings.Update(s => s with { PopupPosition = PopupPosition.LastPosition, ShowFooter = false });
            using var settings = new SettingsPages(sample.Model, pictureRelease: true);
            using var view = new HiddenView(settings.Pages, 1010, 870);
            var guide = Ui.Find<PDButton>(settings.Pages, "MaccyPlus Guide");
            var update = Ui.Find<CheckBox>(settings.Pages, "Check for updates automatically");
            var install = Ui.Find<CheckBox>(settings.Pages, "Install updates automatically");
            var share = Ui.Find<CheckBox>(settings.Pages, "Share anonymous usage data");
            Assert.True(guide.ActualWidth < 150);
            Assert.True(update.IsEnabled && install.IsEnabled && share.IsEnabled);
            Assert.False(share.IsChecked);
            Assert.False(sample.Model.Kit.Usage.HasEndpoint);
            Assert.DoesNotContain("Updates are off in this build.", Ui.Words(settings.Pages));
            _ = Ui.Find<PDButton>(settings.Pages, "Last Usage Report");
            share.IsChecked = true;
            Assert.False(sample.Model.Kit.Usage.Enabled);

            settings.Pages.Go("Appearance");
            settings.Pages.UpdateLayout();
            var popup = Ui.Find<ComboBox>(settings.Pages, "Popup at");
            Assert.Equal("Last position (Active screen)", Assert.IsType<ComboBoxItem>(popup.SelectedItem).Content);
            Assert.Equal(Visibility.Visible, Ui.Find<PDButton>(settings.Pages, "Reset position").Visibility);
            _ = Ui.Find<CheckBox>(settings.Pages, "Show search field");
            _ = Ui.Find<ComboBox>(settings.Pages, "Search field visibility");
            var warning = Assert.Single(Elements<TextBlock>(settings.Pages), word => word.Text.StartsWith("Press Ctrl+,", StringComparison.Ordinal));
            Assert.True(warning.IsVisible);
            Ui.Find<CheckBox>(settings.Pages, "Show footer").IsChecked = true;
            Assert.False(warning.IsVisible);
        });
    }

    [Fact]
    public void ActionFieldsFitAndImportedShortcutsStayUnavailable()
    {
        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false);
            var rule = sample.Model.Rules.Rules.First(rule => rule.Name == "Open ticket");
            var imported = new ActionConfig { Provider = BuiltinProviders.RunShortcutId, Params = new() { ["shortcutName"] = "Example" } };
            sample.Model.Rules.Update(rules =>
            {
                var index = rules.FindIndex(existing => existing.Id == rule.Id);
                rules[index] = rule with { Actions = [.. rule.Actions, imported] };
            });
            using var settings = new SettingsPages(sample.Model, page: "Actions", rule: rule.Id);
            using var view = new HiddenView(settings.Pages, 1010, 1200);
            var ruleList = Ui.Find<ListBox>(settings.Pages, "Rules");
            Assert.All(ruleList.Items.OfType<ListBoxItem>(), item =>
                Assert.Single(Elements<Ellipse>(item), sign => sign.Width == 9 && sign.Height == 9));
            Assert.InRange(Ui.Find<TextBox>(settings.Pages, "Pattern").ActualWidth, 239, 241);
            Assert.InRange(Ui.Find<TextBox>(settings.Pages, "Search URL").ActualWidth, 299, 301);
            Assert.Contains("Apple Shortcuts is unavailable on Windows.", Ui.Words(settings.Pages));
            Assert.Contains(sample.Model.Rules.Rules.Single(saved => saved.Id == rule.Id).Actions,
                action => action.Provider == BuiltinProviders.RunShortcutId && action.Id == imported.Id);
            settings.Pages.Go("Plugins");
            Assert.DoesNotContain("Run Shortcut", Ui.Words(settings.Pages));
        });
    }

    [Fact]
    public void AnImportedRuleStartsAProgramByItselfOnlyAfterTheUserSawIt()
    {
        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false, rules: false);
            var action = new ActionConfig { Provider = BuiltinProviders.OpenInAppId, Params = new() { ["bundleID"] = "sample.exe" } };
            var rule = new ActionRule { Name = "Open by itself", AutoRunDefault = true, Actions = [action] };
            sample.Model.Rules.Update(rules => { rules.Clear(); rules.Add(rule); });
            using var settings = new SettingsPages(sample.Model, page: "Actions", rule: rule.Id);
            using var view = new HiddenView(settings.Pages, 1010, 1200);
            const string target = @"C:\Program Files\Sample\sample.exe";
            Assert.False(sample.Model.Approvals.IsAppApproved(action.Id, target));
            Assert.Contains(target, Ui.Words(settings.Pages));
            Ui.Find<PDButton>(settings.Pages, "Allow This App").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Ui.Pump();
            Assert.True(sample.Model.Approvals.IsAppApproved(action.Id, target));
            Assert.DoesNotContain(target, Ui.Words(settings.Pages));
        });
    }

    [Fact]
    public void MarketplaceAddressEnablesAddOnlyWhenValidAndTerminalListScrolls()
    {
        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false, rules: false);
            using var settings = new SettingsPages(sample.Model);
            var marketplace = settings.MarketplaceSheet(() => { });
            using var view = new HiddenView(marketplace, 470, 260);
            var field = Ui.Find<TextBox>(marketplace, "Marketplace URL");
            var add = Ui.Find<PDButton>(marketplace, "Add");
            Assert.InRange(field.ActualWidth, 421, 423);
            Assert.False(add.IsEnabled);
            field.Text = "example.com/marketplace.json";
            Assert.False(add.IsEnabled);
            Assert.Contains("That doesn't look like a valid URL.", Ui.Words(marketplace));
            field.Text = "https://example.com/marketplace.json";
            Assert.True(add.IsEnabled);
            Assert.DoesNotContain("That doesn't look like a valid URL.", Ui.Words(marketplace));

            var terminal = settings.TerminalAppsSheet(() => { });
            using var terminalView = new HiddenView(terminal, 480, 480);
            var rows = Assert.Single(Elements<ScrollViewer>(terminal));
            var done = Ui.Find<PDButton>(terminal, "Done");
            Assert.True(rows.ScrollableHeight > 0);
            Assert.InRange(terminal.ActualHeight, 1, 440);
            Assert.True(done.TranslatePoint(new Point(), terminal).Y >= rows.TranslatePoint(new Point(0, rows.ActualHeight), terminal).Y);
        });
    }

    [Fact]
    public void PagesEditTheLiveModelAndKeepAnUnapprovedCommandDraft()
    {
        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false, rules: false);
            var action = new ActionConfig
            {
                Provider = BuiltinProviders.RunCommandId,
                Params = new() { ["script"] = "Get-Date", ["extra"] = new System.Text.Json.Nodes.JsonArray(1, 2) },
            };
            var password = sample.Model.Secrets.Protect("made-up-password", "https://example.com", "sam");
            var ntfy = new ActionConfig
            {
                Provider = BuiltinProviders.NtfyId,
                Params = new() { ["server"] = "https://example.com", ["username"] = "sam", ["password"] = password },
            };
            var unknown = new ActionConfig { Provider = "example.provider", Params = new() { ["mode"] = "archived" } };
            var rule = new ActionRule { Name = "Format a date", Actions = [action, ntfy, unknown] };
            sample.Model.Rules.Update(rules => { rules.Clear(); rules.Add(rule); });
            using var settings = new SettingsPages(sample.Model, rule: rule.Id);
            Assert.Equal("General", settings.Pages.Open);
            var sidebar = Assert.Single(Elements<ListBox>(settings.Pages), box => AutomationProperties.GetName(box) == "Pages");
            Assert.Equal(new[] { "General", "Storage", "Appearance", "Ignore", "Advanced", "Actions", "Plugins" },
                sidebar.Items.OfType<ListBoxItem>().Select(item => AutomationProperties.GetName(item)));

            foreach (var page in SettingsWindow.PageNames)
            {
                settings.Pages.Go(page);
                Assert.Equal(page, settings.Pages.Open);
                settings.Pages.Measure(new Size(650, 380));
                settings.Pages.Arrange(new Rect(0, 0, 650, 380));
            }

            settings.Pages.Go("General");
            var paste = Assert.Single(Elements<CheckBox>(settings.Pages), box => AutomationProperties.GetName(box) == "Paste automatically");
            paste.IsChecked = true;
            Assert.True(sample.Model.Settings.Current.PasteByDefault);

            settings.Pages.Go("Actions");
            Assert.False(sample.Model.Approvals.IsApproved(action.Id, "Get-Date"));
            Assert.Empty(Assert.Single(Elements<PasswordBox>(settings.Pages)).Password);
            Assert.Contains(Elements<TextBlock>(settings.Pages), word => word.Text == "mode");
            Assert.Contains(Elements<Button>(settings.Pages), b => AutomationProperties.GetName(b) == "Allow This Command");
            var command = Assert.Single(Elements<PDEditor>(settings.Pages));
            // Text assignment on the kit editor is silent. Editing its text box is the user's entry point.
            Assert.Single(Elements<TextBox>(command)).Text = "Get-ChildItem";
            Assert.True(settings.HasDraft);
            Assert.False(sample.Model.Approvals.IsApproved(action.Id, "Get-ChildItem"));
            settings.Pages.Go("Ignore");
            settings.Pages.Go("Actions");
            Assert.Equal("Get-ChildItem", Assert.Single(Elements<PDEditor>(settings.Pages)).Text);
            var save = Assert.Single(Elements<Button>(settings.Pages), b => AutomationProperties.GetName(b) == "Save Command");
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var savedActions = Assert.Single(sample.Model.Rules.Rules).Actions;
            var saved = Assert.Single(savedActions, item => item.Id == action.Id);
            Assert.Equal(password, (string?)Assert.Single(savedActions, item => item.Id == ntfy.Id).Params["password"]);
            Assert.Equal("archived", (string?)Assert.Single(savedActions, item => item.Id == unknown.Id).Params["mode"]);
            Assert.Equal("Get-ChildItem", (string?)saved.Params["script"]);
            Assert.Equal("[1,2]", saved.Params["extra"]!.ToJsonString());
            Assert.True(sample.Model.Approvals.IsApproved(action.Id, "Get-ChildItem"));
            Assert.False(settings.HasDraft);
        });
    }

    private static IEnumerable<T> Elements<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T item) yield return item;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var match in Elements<T>(child)) yield return match;
    }
}
