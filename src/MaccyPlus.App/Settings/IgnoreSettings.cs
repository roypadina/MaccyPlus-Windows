using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using MaccyPlus.App.Platform;
using MaccyPlus.Core;
using Microsoft.Win32;
using PadinaDesign;
using static PadinaDesign.PD;

namespace MaccyPlus.App.Settings;

internal sealed partial class SettingsPages
{
    private PDPane Ignore()
    {
        PDList apps = null!;
        apps = new("Programs", _ => { }, "Add Program", () => ChooseProgram(app =>
        {
            Set(x => x with { IgnoredApps = AddUnique(x.IgnoredApps, app) });
            FillApps(app);
        }), "Remove Program", app =>
        {
            Set(x => x with { IgnoredApps = Remove(x.IgnoredApps, app) });
            FillApps();
        }) { MinHeight = 100, MaxHeight = 230 };
        FillApps();

        return new(
            new PDGroup("Programs", apps,
                Switch("Ignore all programs except these", model.Settings.Current.IgnoreAllAppsExceptListed, (s, on) => s with { IgnoreAllAppsExceptListed = on }),
                Note("It's possible to ignore copies coming from certain programs. Clipboard formats are more reliable when a program supplies them.")),
            IgnoredValues("Clipboard formats", "clipboard format", "xxx.yyy.zzz",
                x => x.IgnoredFormats, (x, values) => x with { IgnoredFormats = values },
                "By default, some known application-specific formats are defined. You can remove them and add any custom formats you want. Privacy marks from password managers are always respected.",
                reset: new AppSettings().IgnoredFormats),
            IgnoredValues("Regular expressions", "regular expression", "^[a-zA-Z0-9]{50}$",
                x => x.IgnoreRegexp, (x, values) => x with { IgnoreRegexp = values },
                "It's possible to ignore certain copies from remembering based on defined regular expressions.", regularExpression: true));

        void FillApps(string? selected = null) => apps.Set(model.Settings.Current.IgnoredApps.OfType<string>().Select(app => new PDListItem(app, app)), selected);
    }

    private PDGroup IgnoredValues(string title, string singular, string example, Func<AppSettings, ImmutableArray<string>> select,
        Func<AppSettings, ImmutableArray<string>, AppSettings> replace, string note, ImmutableArray<string>? reset = null,
        bool regularExpression = false)
    {
        var compare = regularExpression ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        PDList list = null!;
        PDButton edit = null!;
        list = new(title, _ => { }, "Add " + singular, () => Edit(null), "Remove " + singular, old =>
        {
            Set(x => replace(x, [.. select(x).Where(value => !compare.Equals(value, old))]));
            Fill();
        }, opened: Edit) { MinHeight = 100, MaxHeight = 295 };
        edit = Small("Edit…", () => { if (list.Selected is { } selected) Edit(selected); }, "Edit the selected " + singular);
        // Selection is owned by the list. The button also works for users who do not know the Enter/F2 shortcut.
        edit.IsEnabled = false;
        list.AddHandler(ListBox.SelectionChangedEvent, new SelectionChangedEventHandler((_, _) => edit.IsEnabled = list.Selected is not null));
        list.End = new PDFlow(6, edit, reset is { } defaults ? Small("Reset", () =>
        {
            Set(x => replace(x, defaults));
            Fill();
        }) : null);
        Fill();
        return new(title, list, Note(note));

        void Fill(string? selected = null)
        {
            var values = select(model.Settings.Current);
            IEnumerable<string> ordered = regularExpression ? values : values.Order(compare);
            list.Set(ordered.OfType<string>().Select(value => new PDListItem(value, value)), selected);
            edit.IsEnabled = list.Selected is not null;
        }

        void Edit(string? old)
        {
            var label = (old is null ? "Add " : "Edit ") + singular;
            ShowSheet(label, 480, close =>
            {
                var field = new PDField(title, old ?? example, _ => { }, mono: true);
                var save = new PDButton("Save", () =>
                {
                    var value = field.Box.Text;
                    if (string.IsNullOrWhiteSpace(value)) { field.Problem = "Enter a " + singular + "."; return; }
                    if (regularExpression)
                    {
                        try { _ = new Regex(value, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)); }
                        catch (ArgumentException) { field.Problem = "Enter a valid regular expression."; return; }
                    }
                    if (!Set(x =>
                    {
                        var current = select(x);
                        if (current.Any(item => compare.Equals(item, value) && !compare.Equals(item, old))) return x;
                        var index = old is null ? -1 : current.IndexOf(old, 0, compare);
                        return replace(x, index < 0 ? current.Add(value) : current.SetItem(index, value));
                    })) return;
                    Fill(value);
                    close();
                }, "", PDButtonKind.Filled).Default();
                field.Box.Loaded += (_, _) => { field.Box.Focus(); field.Box.SelectAll(); };
                return new PDSetupSheet(label, "", new PDGroup("", field), [Small("Cancel", close).Cancel(), save]);
            });
        }
    }

    private void ChooseProgram(Action<string> choose, bool allowAppId = false) =>
        ShowSheet("Choose a program", 540, close => ProgramPicker(LoadPrograms(), allowAppId, choose, close));

    internal FrameworkElement ProgramPicker(IEnumerable<InstalledApp> apps, bool allowAppId, Action<string> choose, Action close)
    {
        var options = apps.Select(app => (Id: allowAppId ? app.Path ?? app.AppId : Path.GetFileName(app.Path), app.Name))
            .Where(app => !string.IsNullOrEmpty(app.Id)).DistinctBy(app => app.Id, StringComparer.OrdinalIgnoreCase)
            .OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var list = new ListBox { MinHeight = 150, MaxHeight = 305, HorizontalContentAlignment = HorizontalAlignment.Stretch }
            .Named("Installed and running programs");
        list.SetResourceReference(FrameworkElement.StyleProperty, "PD.List");
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var accept = new PDButton("Choose", Accept, "", PDButtonKind.Filled).Default();
        list.SelectionChanged += (_, _) => accept.IsEnabled = list.SelectedItem is not null;
        list.MouseDoubleClick += (_, _) => Accept();
        var search = new PDSearch("Find a program", Fill, "Find a program");
        var browse = Small("Browse…", () =>
        {
            if (owner is null) return;
            var dialog = new OpenFileDialog { Title = "Choose a program", Filter = "Programs (*.exe)|*.exe", CheckFileExists = true };
            if (dialog.ShowDialog(owner) == true)
            {
                choose(allowAppId ? dialog.FileName : Path.GetFileName(dialog.FileName));
                close();
            }
        });
        Fill("");
        return new PDSetupSheet("Choose a program", "Choose from installed and running programs, or browse for an executable.",
            V(8, search, list), [Small("Cancel", close).Cancel(), accept], leading: browse);

        void Fill(string filter)
        {
            list.Items.Clear();
            foreach (var app in options.Where(app => app.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase) ||
                         app.Id!.Contains(filter, StringComparison.OrdinalIgnoreCase)))
            {
                var words = V(2, Text(app.Name, PDFont.BodyStrong, wrap: true), Text(app.Id!, PDFont.Small, PDColor.SecondaryInk, wrap: true));
                list.Items.Add(new ListBoxItem { Content = words, Tag = app.Id }.Named($"{app.Name}, {app.Id}"));
            }
            list.SelectedIndex = list.Items.Count > 0 ? 0 : -1;
            accept.IsEnabled = list.SelectedIndex >= 0;
        }

        void Accept()
        {
            if (list.SelectedItem is not ListBoxItem { Tag: string app }) return;
            choose(app);
            close();
        }
    }

    private IReadOnlyList<InstalledApp> LoadPrograms()
    {
        var apps = new List<InstalledApp>();
        if (owner is null) return apps;
        try { apps.AddRange(model.Apps.Installed()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException or System.Runtime.InteropServices.COMException)
        {
            model.Notices.Show("Some installed programs could not be listed.");
        }
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (SourceApps.ForWindow(process.MainWindowHandle) is { } app)
                        apps.Add(new(Path.GetFileNameWithoutExtension(app.FileName), app.Path));
                }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException) { }
            }
        }
        return apps;
    }

    private static ImmutableArray<string> AddUnique(ImmutableArray<string> values, string value) =>
        values.Contains(value, StringComparer.OrdinalIgnoreCase) ? values : values.Add(value);

    private static ImmutableArray<string> Remove(ImmutableArray<string> values, string value) =>
        [.. values.Where(item => !string.Equals(item, value, StringComparison.OrdinalIgnoreCase))];
}
