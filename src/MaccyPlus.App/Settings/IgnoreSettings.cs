using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MaccyPlus.App.Platform;
using MaccyPlus.Core;
using Microsoft.Win32;
using PadinaDesign;
using PadinaKit;
using static PadinaDesign.PD;

namespace MaccyPlus.App.Settings;

internal sealed partial class SettingsPages
{
    private PDPane Ignore()
    {
        IgnoreList apps = null!;
        apps = new("Programs", "Program", () => ChooseProgram(app =>
        {
            if (Set(x => x with { IgnoredApps = AddUnique(x.IgnoredApps, app) })) FillApps(app);
        }), app =>
        {
            if (Set(x => x with { IgnoredApps = Remove(x.IgnoredApps, app) })) FillApps();
        });
        FillApps();

        return new(
            new PDGroup("Programs", apps,
                Switch("Ignore all programs except these", model.Settings.Current.IgnoreAllAppsExceptListed, (s, on) => s with { IgnoreAllAppsExceptListed = on }),
                Note("It's possible to ignore copies coming from certain programs. Clipboard formats are more reliable when a program supplies them.")),
            IgnoredValues("Clipboard formats", "clipboard format", "",
                x => x.IgnoredFormats, (x, values) => x with { IgnoredFormats = values },
                "You can remove formats or add your own. Privacy marks from password managers are always respected.",
                reset: new AppSettings().IgnoredFormats),
            IgnoredValues("Regular expressions", "regular expression", "^[a-zA-Z0-9]{50}$",
                x => x.IgnoreRegexp, (x, values) => x with { IgnoreRegexp = values },
                "It's possible to ignore certain copies from remembering based on defined regular expressions.", regularExpression: true));

        void FillApps(string? selected = null)
        {
            apps.Set(model.Settings.Current.IgnoredApps.OfType<string>().Select(id =>
            {
                var program = owner is null ? null : ResolveProgram(id);
                return AppRow(id, program?.Name ?? picturePrograms?.GetValueOrDefault(id).Name ?? id, program?.Path, showId: false);
            }), selected);
        }
    }

    private InstalledApp? ResolveProgram(string id)
    {
        try { return model.Apps.Resolve(id); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    private PDGroup IgnoredValues(string title, string singular, string example, Func<AppSettings, ImmutableArray<string>> select,
        Func<AppSettings, ImmutableArray<string>, AppSettings> replace, string note, ImmutableArray<string>? reset = null,
        bool regularExpression = false)
    {
        var compare = regularExpression ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        IgnoreList list = null!;
        list = new(title, singular, () => Edit(null), old =>
        {
            if (Set(x => replace(x, [.. select(x).Where(value => !compare.Equals(value, old))]))) Fill();
        }, Edit, reset is { } defaults ? () =>
        {
            if (Set(x => replace(x, defaults))) Fill();
        } : null);
        Fill();
        return new(title, list, Note(note));

        void Fill(string? selected = null)
        {
            var values = select(model.Settings.Current);
            IEnumerable<string> ordered = regularExpression ? values : values.Order(compare);
            list.Set(ordered.OfType<string>().Select(value => CardItem(value, value, Words(value, PDFont.Body))), selected);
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
                }, "", PDButtonKind.Filled, small: true).Default();
                field.Box.Loaded += (_, _) => { field.Box.Focus(); field.Box.SelectAll(); };
                return Sheet(label, "", new PDGroup("", field), [Small("Cancel", close).Cancel(), save]);
            });
        }
    }

    private void ChooseProgram(Action<string> choose, bool allowAppId = false) =>
        ShowSheet("Choose a program", 540, close => ProgramPicker(LoadPrograms(), allowAppId, choose, close));

    internal FrameworkElement ProgramPicker(IEnumerable<InstalledApp> apps, bool allowAppId, Action<string> choose, Action close)
    {
        var options = apps.Select(app => (Id: allowAppId ? app.Path ?? app.AppId : Path.GetFileName(app.Path), App: app))
            .Where(app => !string.IsNullOrEmpty(app.Id)).DistinctBy(app => app.Id, StringComparer.OrdinalIgnoreCase)
            .OrderBy(app => app.App.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(option => (Id: option.Id!, option.App.Name, Row: AppRow(option.Id!, option.App.Name, option.App.Path, showId: true)))
            .ToArray();
        var list = SettingsList("Installed and running programs", min: 150, max: 305);
        var accept = new PDButton("Choose", Accept, "", PDButtonKind.Filled, small: true).Default();
        list.SelectionChanged += (_, _) => accept.IsEnabled = list.SelectedItem is not null;
        list.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(list, source) is ListBoxItem)
                Accept();
        };
        list.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || list.SelectedItem is null) return;
            e.Handled = true;
            Accept();
        };
        var search = new PDSearch("Find a program", Fill, "Find a program") { Next = list };
        search.Loaded += (_, _) => search.Focus();
        var browse = Small("Browse…", () =>
        {
            if (owner is null) return;
            var dialog = new OpenFileDialog { Title = "Choose a program", Filter = "Programs (*.exe)|*.exe", CheckFileExists = true,
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) };
            if (FileWindow.Show(dialog, owner))
            {
                choose(allowAppId ? dialog.FileName : Path.GetFileName(dialog.FileName));
                close();
            }
        });
        browse.HorizontalAlignment = HorizontalAlignment.Left;
        Fill("");
        return Sheet("Choose a program", "Choose from installed and running programs, or browse for an executable.",
            V(8, search, list), [Small("Cancel", close).Cancel(), accept], browse);

        void Fill(string filter)
        {
            var selected = list.SelectedItem;
            list.Items.Clear();
            foreach (var app in options.Where(app => app.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase) ||
                         app.Id.Contains(filter, StringComparison.OrdinalIgnoreCase)))
                list.Items.Add(app.Row);
            list.SelectedItem = selected;
            if (list.SelectedIndex < 0 && list.Items.Count > 0) list.SelectedIndex = 0;
            accept.IsEnabled = list.SelectedIndex >= 0;
        }

        void Accept()
        {
            if (list.SelectedItem is not ListBoxItem { Tag: string app }) return;
            choose(app);
            close();
        }
    }

    private ListBoxItem AppRow(string id, string title, string? path, bool showId)
    {
        var glyph = picturePrograms?.GetValueOrDefault(Path.GetFileName(id)).Glyph;
        var place = owner is not null && model.Apps.Icon(path) is { } icon
            ? (FrameworkElement)new Image { Source = icon, Width = 18, Height = 18 }.Smooth()
            : new PDSign(PDRole.Quiet, glyph ?? "\uE8A7", 18);
        place.VerticalAlignment = VerticalAlignment.Center;
        var name = Words(title, showId ? PDFont.BodyStrong : PDFont.Body);
        UIElement content = showId ? V(1, name, Words(id, PDFont.Small, PDColor.SecondaryInk)) : name;
        return CardItem(id, showId ? $"{title}, {id}" : title,
            Fill(content, left: place.Margin(0, 0, 8)), compact: !showId);
    }

    private static ListBox SettingsList(string title, double min, double max)
    {
        var list = new ListBox { MinHeight = min, MaxHeight = max }.Named(title);
        list.SetResourceReference(FrameworkElement.StyleProperty, "PD.List");
        PassWheelOn(list, () => list.Template?.FindName("PART_ScrollViewer", list) is not ScrollViewer { ScrollableHeight: > 0 });
        return list;
    }

    private static ListBoxItem CardItem(string id, string title, FrameworkElement content, bool compact = true)
    {
        var item = (compact ? new LowRow() : new ListBoxItem()).Named(title);
        (item.Content, item.Tag, item.MinHeight) = (content, id, 26);
        item.SetResourceReference(FrameworkElement.StyleProperty, "PD.CardItem");
        return item;
    }

    /// <summary>Less room above and below. A negative margin on the content looks the same, until a row misses its height by a
    /// fraction of a pixel, as at 125 %: then WPF cuts off all that stands out.</summary>
    private sealed class LowRow : ListBoxItem
    {
        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            if (GetTemplateChild("Back") is Border back) back.Padding = new Thickness(8, 2, 8, 2);
        }
    }

    private sealed class IgnoreList : DockPanel
    {
        private readonly ListBox list;

        public IgnoreList(string title, string singular, Action add, Action<string> remove,
            Action<string?>? edit = null, Action? reset = null)
        {
            list = SettingsList(title, 46, 210);
            var plus = PDButton.OnlyIcon(PDGlyph.Add, "Add " + singular, add, PDButtonKind.Quiet, size: 13);
            var minus = PDButton.OnlyIcon(PDGlyph.Remove, "Remove " + singular, () =>
            {
                if (Selected is { } value) remove(value);
            }, PDButtonKind.Quiet, size: 13);
            var change = edit is null ? null : Small("Edit…", () => edit(Selected), "Edit the selected " + singular);
            var bar = V(4, Divider(), Fill(H(8, plus, minus),
                right: H(8, change, reset is null ? null : Small("Reset", reset)))).Margin(16, 1, 16, 4);
            SetDock(bar, Dock.Bottom);
            Children.Add(bar);
            Children.Add(list);
            list.SelectionChanged += (_, _) => Update();
            list.PreviewKeyDown += (_, e) =>
            {
                if (Selected is not { } value) return;
                if (e.Key == Key.Delete) { e.Handled = true; remove(value); }
                if (e.Key is Key.Enter or Key.F2 && edit is not null) { e.Handled = true; edit(value); }
            };
            list.MouseDoubleClick += (_, e) =>
            {
                if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(list, source) is ListBoxItem { Tag: string value })
                    edit?.Invoke(value);
            };
            Update();

            void Update()
            {
                minus.IsEnabled = Selected is not null;
                if (change is not null) change.IsEnabled = minus.IsEnabled;
            }
        }

        private string? Selected => (list.SelectedItem as ListBoxItem)?.Tag as string;

        public void Set(IEnumerable<ListBoxItem> rows, string? selected)
        {
            var focused = list.IsKeyboardFocusWithin;
            list.Items.Clear();
            foreach (var row in rows)
            {
                list.Items.Add(row);
                if (Equals(row.Tag, selected)) list.SelectedItem = row;
            }
            if (focused)
            {
                list.UpdateLayout();
                (list.SelectedItem as ListBoxItem ?? (Control)list).Focus();
            }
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
