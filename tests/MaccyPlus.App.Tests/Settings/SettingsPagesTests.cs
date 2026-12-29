using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using MaccyPlus.App;
using MaccyPlus.App.Settings;
using MaccyPlus.Core;
using PadinaDesign;
using Pictures;

namespace MaccyPlus.App.Tests;

public sealed class SettingsPagesTests
{
    [Fact]
    public void PagesEditTheLiveModelAndKeepAnUnapprovedCommandDraft()
    {
        OnSta(() =>
        {
            if (Application.Current is null) Theme.Start(new Application());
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

    private static void OnSta(Action run)
    {
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try { run(); }
            catch (Exception e) { error = ExceptionDispatchInfo.Capture(e); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        error?.Throw();
    }
}
