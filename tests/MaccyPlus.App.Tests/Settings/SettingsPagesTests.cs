using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using MaccyPlus.App;
using MaccyPlus.App.Platform;
using MaccyPlus.App.Settings;
using MaccyPlus.Core;
using PadinaDesign;
using Pictures;
using Path = System.IO.Path;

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

    /// <summary>Every page and sheet the picture tool draws. With MACCYPLUS_PICTURES set, the Ignore page is saved at each scale.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    public void NoTextInSettingsIsCutAtThisDisplayScale(double scale) => Ui.Run(() =>
    {
        var cut = new List<string>();
        foreach (var scene in SettingsPictures.Scenes())
        {
            using var sample = new Sample();
            using var settings = scene.View(sample, out var body);
            using var view = new HiddenView(body, scene.Width, scene.Height, scale);
            Assert.Equal(scale, VisualTreeHelper.GetDpi(Ui.Parts<TextBlock>(body).Last()).DpiScaleY);
            cut.AddRange(CutTexts(body).Select(text => $"{scene.Name}: {text}"));
            if (scene.Page == "Ignore" && scene.Height == 0 && Environment.GetEnvironmentVariable("MACCYPLUS_PICTURES") is { Length: > 0 } folder)
                view.Save(Path.Combine(folder, $"{scene.Name}-at-{scale * 100:0}.png"), scale);
        }
        Assert.Empty(cut);
    });

    /// <summary>What was wrong on a PC at 125 %, so the check above is known to see it.</summary>
    [Fact]
    public void TheCheckSeesALineThatWpfCuts() => Ui.Run(() =>
    {
        var row = new ListBoxItem { MinHeight = 26, Content = new TextBlock { Text = "Clipboard Viewer Ignore", FontSize = 14, Margin = new Thickness(0, -5, 0, -5) } };
        row.SetResourceReference(FrameworkElement.StyleProperty, "PD.CardItem");
        var rows = new StackPanel { Children = { row } };
        using var view = new HiddenView(rows, 400, 0, 1.25);
        Assert.Equal(["Clipboard Viewer Ignore"], CutTexts(rows));
    });

    private static IEnumerable<string> CutTexts(FrameworkElement root)
    {
        foreach (var text in Ui.Parts<TextBlock>(root).Where(text => text.ActualHeight > 0 && text.Text.Length > 0))
        {
            var whole = new Rect(text.RenderSize);
            for (DependencyObject? part = text; part is not null and not ScrollContentPresenter; part = VisualTreeHelper.GetParent(part))
            {
                if (part is not FrameworkElement element || LayoutInformation.GetLayoutClip(element)?.Bounds is not { } room) continue;
                var place = part == text ? whole : text.TransformToAncestor(element).TransformBounds(whole);
                if (place.Top >= room.Top - 1 && place.Bottom <= room.Bottom + 1 && place.Left >= room.Left - 1 && place.Right <= room.Right + 1) continue;
                yield return text.Text;
                break;
            }
        }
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
            using var sample = new Sample(clips: false, rules: false, offeredUpdate: "2.16.0");
            sample.Model.Settings.Update(s => s with { PopupPosition = PopupPosition.LastPosition, ShowFooter = false });
            using var settings = new SettingsPages(sample.Model, pictureRelease: true);
            using var view = new HiddenView(settings.Pages, 1010, 870);
            var guide = Ui.Find<PDButton>(settings.Pages, "MaccyPlus Guide");
            var update = Ui.Find<CheckBox>(settings.Pages, "Check for new versions every day");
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
    public void UpdateChoiceAndOfferFollowTheUpdater() => Ui.Run(() =>
    {
        using var sample = new Sample(clips: false, rules: false, offeredUpdate: "2.16.0");
        using var settings = new SettingsPages(sample.Model);
        using var view = new HiddenView(settings.Pages, 1010, 870);
        var group = Assert.Single(Ui.Parts<PDGroup>(settings.Pages), item => item.Title == "Updates");
        const string daily = "Check for new versions every day", popUp = "Pop-up about a new version";
        FrameworkElement[] rows =
        [
            Ui.Find<PDButton>(group, "What's New and Install…"), Ui.Find<CheckBox>(group, daily),
            Ui.Find<ComboBox>(group, popUp), Ui.Find<CheckBox>(group, "Install updates automatically"),
            Ui.Find<PDButton>(group, "All Versions…"), Ui.Find<PDButton>(group, "Check for Updates…")
        ];
        Assert.True(rows.Zip(rows.Skip(1)).All(pair =>
            pair.First.TranslatePoint(new Point(), group).Y < pair.Second.TranslatePoint(new Point(), group).Y));
        Assert.Contains("Version 2.16.0 is ready", Ui.Words(group));
        Assert.Contains("A new version always shows in the tray menu and here.", Ui.Words(group));

        Ui.Select(group, popUp, "Never");
        Assert.Equal(PadinaKit.UpdatePopUp.Never, sample.Model.Kit.Updater.PopUp);
        Ui.Find<CheckBox>(group, daily).IsChecked = false;
        Ui.Pump();
        Assert.False(Ui.Find<ComboBox>(group, popUp).IsEnabled);
        Assert.Contains("The app looks for a new version only when you ask it to.", Ui.Words(group));
        Assert.Contains("Version 2.16.0 is ready", Ui.Words(group));
        Assert.Equal("Install Update 2.16.0…", sample.Model.Kit.UpdateEntry().Title);
    });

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
            Assert.InRange(Ui.Find<TextBox>(settings.Pages, "Search URL").ActualWidth, 285, 301);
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
    public void TypingAProgramWaitsForFocusLossAndNeverApprovesIt()
    {
        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false, rules: false);
            var action = new ActionConfig { Provider = BuiltinProviders.OpenInAppId, Params = new() { ["bundleID"] = "sample.exe" } };
            var rule = new ActionRule { Name = "Open by itself", AutoRunDefault = true, Actions = [action] };
            sample.Model.Rules.Update(rules => { rules.Clear(); rules.Add(rule); });
            using var settings = new SettingsPages(sample.Model, page: "Actions", rule: rule.Id);
            using var view = new HiddenView(settings.Pages, 1010, 1200);
            var application = Ui.Find<TextBox>(settings.Pages, "Application");
            const string target = @"C:\Program Files\Sample\viewer.exe";
            Type(application, "viewer.exe");
            Assert.Equal("sample.exe", (string?)sample.Model.Rules.Rules.Single().Actions.Single().Params["bundleID"]);
            Assert.True(settings.HasDraft);
            Assert.NotNull(settings.BusyWith);
            MoveFocus(application, Ui.Find<TextBox>(settings.Pages, "Rule name"));
            Assert.Equal("viewer.exe", (string?)sample.Model.Rules.Rules.Single().Actions.Single().Params["bundleID"]);
            Assert.False(sample.Model.Approvals.IsAppApproved(action.Id, target));
            Assert.False(sample.Model.Approvals.IsAppApproved(action.Id, @"C:\Program Files\Sample\viewer"));
            Assert.Contains(target, Ui.Words(settings.Pages));
            Ui.Click(settings.Pages, "Allow This App");
            Assert.True(sample.Model.Approvals.IsAppApproved(action.Id, target));
        });
    }

    [Fact]
    public void OnlyACompletedProgramChoiceSavesAndApprovesTheSelection()
    {
        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false, rules: false);
            var action = new ActionConfig { Provider = BuiltinProviders.OpenInAppId, Params = new() { ["bundleID"] = "sample.exe" } };
            var rule = new ActionRule { Name = "Open by itself", AutoRunDefault = true, Actions = [action] };
            sample.Model.Rules.Update(rules => { rules.Clear(); rules.Add(rule); });
            Action<string>? choose = null;
            using var settings = new SettingsPages(sample.Model, page: "Actions", rule: rule.Id)
            {
                ProgramChoice = (picked, allowAppId) => { Assert.True(allowAppId); choose = picked; },
            };
            using var view = new HiddenView(settings.Pages, 1010, 1200);
            const string target = @"C:\Program Files\Sample\viewer.exe";
            Ui.Click(settings.Pages, "Choose Application");
            Assert.False(sample.Model.Approvals.IsAppApproved(action.Id, target));
            Assert.Equal("sample.exe", (string?)sample.Model.Rules.Rules.Single().Actions.Single().Params["bundleID"]);
            Assert.NotNull(choose);
            choose("viewer.exe");
            Assert.True(sample.Model.Approvals.IsAppApproved(action.Id, target));
            Assert.Equal("viewer.exe", Ui.Find<TextBox>(settings.Pages, "Application").Text);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RemovingAPrivateServerAsksOnceAboutTheDraftTopic(bool sendPublicly)
    {
        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false, rules: false);
            var rule = AddNtfyRule(sample);
            var asked = 0;
            using var settings = new SettingsPages(sample.Model, page: "Actions", rule: rule.Id)
            {
                Confirmation = (title, question, _) =>
                {
                    asked++;
                    Assert.Equal("Send to ntfy.sh instead?", title);
                    Assert.Contains("team-updates", question);
                    Assert.Equal("https://example.com", RouteValue(sample, "server"));
                    Assert.Equal("demo", RouteValue(sample, "topic"));
                    return sendPublicly;
                },
            };
            using var view = new HiddenView(settings.Pages, 1010, 1200);
            var server = Ui.Find<TextBox>(settings.Pages, "Server");
            var topic = Ui.Find<TextBox>(settings.Pages, "Topic");
            var user = Ui.Find<TextBox>(settings.Pages, "Username");
            var name = Ui.Find<TextBox>(settings.Pages, "Rule name");
            Type(server, "https:/");
            Assert.Equal("https://example.com", RouteValue(sample, "server"));
            MoveFocus(server, name);
            Assert.Contains("valid server address", AutomationProperties.GetItemStatus(server));
            Assert.Equal("https://example.com", RouteValue(sample, "server"));
            Assert.Equal(0, asked);

            server.Clear();
            MoveFocus(server, topic);
            Type(topic, "team-updates");
            MoveFocus(topic, user);
            Type(user, "sam");
            Assert.Equal("demo", RouteValue(sample, "topic"));
            Assert.Equal("", RouteValue(sample, "username"));
            Assert.True(settings.HasDraft);
            MoveFocus(user, name);
            MoveFocus(server, name);
            Assert.Equal(1, asked);
            var expectedServer = sendPublicly ? "" : "https://example.com";
            Assert.Equal(expectedServer, RouteValue(sample, "server"));
            Assert.Equal(expectedServer, server.Text);
            Assert.Equal("team-updates", RouteValue(sample, "topic"));
            Assert.Equal("sam", RouteValue(sample, "username"));
            Assert.False(settings.HasDraft);
        });
    }

    [Fact]
    public void EnterNavigationAndClosingSaveOpenRuleFields()
    {
        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false, rules: false);
            var rule = AddNtfyRule(sample);
            var window = new SettingsWindow(sample.Model, "Actions");
            var content = (FrameworkElement)window.Content;
            window.Content = null;
            using var view = new HiddenView(content, 1010, 880);
            var pages = Assert.Single(Ui.Parts<PDSettings>(view.Content));
            Ui.Find<ListBox>(pages, "Rules").SelectedIndex = 0;
            var pattern = Ui.Find<TextBox>(pages, "Pattern");
            Type(pattern, "^demo");
            Assert.Equal("^sample", (string?)sample.Model.Rules.Rules.Single().Conditions.Single().Params["pattern"]);
            pattern.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, view.Source, 0, Key.Enter)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Assert.Equal("^demo", (string?)sample.Model.Rules.Rules.Single().Conditions.Single().Params["pattern"]);
            Type(Ui.Find<TextBox>(pages, "Rule name"), "New name");
            Assert.Equal(rule.Name, sample.Model.Rules.Rules.Single().Name);
            pages.Go("Ignore");
            Assert.Equal("New name", sample.Model.Rules.Rules.Single().Name);
            pages.Go("Actions");
            Type(Ui.Find<TextBox>(pages, "Server"), "https://example.net");
            Assert.Equal("https://example.com", RouteValue(sample, "server"));
            window.Close();
            Assert.Equal("https://example.net", RouteValue(sample, "server"));
        });
    }

    [Fact]
    public void APauseThatCannotBeSavedHoldsUntilTheAppQuitsAndSaysSo()
    {
        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false, rules: false);
            Assert.True(sample.Model.Settings.Update(s => s with { Size = 42 }));
            var backup = Path.Combine(sample.Folder, "settings.json.bak");
            File.Delete(backup);
            Directory.CreateDirectory(backup);
            using var settings = new SettingsPages(sample.Model, page: "Advanced");
            using var view = new HiddenView(settings.Pages, 1010, 620);
            Ui.Find<CheckBox>(settings.Pages, "Turn off").IsChecked = true;
            Assert.True(Ui.Find<CheckBox>(settings.Pages, "Turn off").IsChecked);
            Assert.True(sample.Model.Settings.Current.IgnoreEvents);
            Assert.Contains(Ui.Words(settings.Pages), text => text.Contains("paused until MaccyPlus quits", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void RepairIsOfferedOnEveryPageAndExplainsTheResult()
    {
        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false, rules: false);
            File.WriteAllText(Path.Combine(sample.Folder, "settings.json"), "{");
            File.Delete(Path.Combine(sample.Folder, "settings.json.bak"));
            Assert.False(sample.Model.Settings.Reload());
            var asked = 0;
            using var settings = new SettingsPages(sample.Model)
            {
                Confirmation = (_, message, _) =>
                {
                    asked++;
                    Assert.Contains("keep the damaged file", message);
                    Assert.Contains("start with new settings", message);
                    Assert.Contains("Recording stays off", message);
                    return false;
                },
            };
            using var view = new HiddenView(settings.Pages, 1010, 620);
            foreach (var page in SettingsWindow.PageNames)
            {
                settings.Pages.Go(page);
                Ui.Click(settings.Pages, "Repair Settings…");
            }
            Assert.Equal(SettingsWindow.PageNames.Length, asked);
            Assert.True(sample.Model.Settings.Broken);
        });
    }

    [Fact]
    public void ChangingDisplaysAndResettingPositionSaveIndependently()
    {
        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false, rules: false);
            var position = new WindowPosition(0.2, 0.3);
            sample.Model.Settings.Update(s => s with { PopupPosition = PopupPosition.LastPosition, PopupScreen = 1, WindowPosition = position });
            using var settings = new SettingsPages(sample.Model, page: "Appearance");
            using var view = new HiddenView(settings.Pages, 1010, 820);
            Ui.Select(settings.Pages, "Popup at", "Last position (Display 2)");
            Assert.Equal(2, sample.Model.Settings.Current.PopupScreen);
            Assert.Equal(position, sample.Model.Settings.Current.WindowPosition);
            Ui.Click(settings.Pages, "Reset position");
            Assert.Equal(new AppSettings().WindowPosition, sample.Model.Settings.Current.WindowPosition);
            Assert.Equal(2, sample.Model.Settings.Current.PopupScreen);
        });
    }

    private static ActionRule AddNtfyRule(Sample sample)
    {
        var action = new ActionConfig
        {
            Provider = BuiltinProviders.NtfyId,
            Params = new() { ["server"] = "https://example.com", ["topic"] = "demo" },
        };
        var condition = new RuleCondition { Provider = "builtin.regex", Params = new() { ["pattern"] = "^sample" } };
        var rule = new ActionRule { Name = "Send a sample", AutoRunDefault = true, Actions = [action], Conditions = [condition] };
        sample.Model.Rules.Update(rules => { rules.Clear(); rules.Add(rule); });
        return rule;
    }

    private static string RouteValue(Sample sample, string key) => (string?)sample.Model.Rules.Rules.Single().Actions.Single().Params[key] ?? "";

    [Fact]
    public void ProviderSelectionsStoreTheDefaultsShownByTheirPickers()
    {
        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false, rules: false);
            var descriptor = new ProviderDescriptor("example.action", "Example action", "", null, ProviderKind.Action,
                ProviderEngine.Native, [new("kind", "Kind", ParamKind.ValueKind, "email"), new("type", "Path type", ParamKind.PathType)], [],
                new(SourceKind.Builtin));
            sample.Model.Registry.Add(new TestAction(descriptor));
            var rule = new ActionRule { Conditions = [new() { Provider = "builtin.regex" }], Actions = [new() { Provider = "builtin.openURL" }] };
            sample.Model.Rules.Update(rules => { rules.Clear(); rules.Add(rule); });
            using var settings = new SettingsPages(sample.Model, page: "Actions", rule: rule.Id);
            using var view = new HiddenView(settings.Pages, 1010, 1200);
            Ui.Select(settings.Pages, "Condition", "Path type");
            Assert.Equal("file", (string?)sample.Model.Rules.Rules.Single().Conditions.Single().Params["type"]);
            Ui.Select(settings.Pages, "Condition", "Value kind");
            Assert.Equal("url", (string?)sample.Model.Rules.Rules.Single().Conditions.Single().Params["kind"]);
            Ui.Select(settings.Pages, "Action", "Example action");
            var parameters = sample.Model.Rules.Rules.Single().Actions.Single().Params;
            Assert.Equal("email", (string?)parameters["kind"]);
            Assert.Equal("file", (string?)parameters["type"]);
        });
    }

    private sealed class TestAction(ProviderDescriptor descriptor) : IActionProvider
    {
        public ProviderDescriptor Descriptor => descriptor;
        public Task<ActionOutcome> Run(PluginInput input, System.Text.Json.Nodes.JsonObject parameters, CancellationToken stop = default) =>
            Task.FromResult<ActionOutcome>(new ActionOutcome.SideEffect());
    }

    private static void Type(TextBox box, string text)
    {
        box.Clear();
        foreach (var key in text) box.AppendText(key.ToString());
    }

    private static void MoveFocus(UIElement from, UIElement to) =>
        from.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, from, to)
            { RoutedEvent = Keyboard.LostKeyboardFocusEvent });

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
