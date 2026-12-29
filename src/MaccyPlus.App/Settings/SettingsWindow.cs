using System.Collections.Specialized;
using System.Globalization;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using Windows.UI.ViewManagement;
using MaccyPlus.Core;
using PadinaDesign;
using static PadinaDesign.PD;

namespace MaccyPlus.App.Settings;

internal sealed class SettingsWindow : PDWindow
{
    internal const double DefaultWidth = 1010, DefaultHeight = 680;
    internal static readonly string[] PageNames = ["General", "Storage", "Appearance", "Ignore", "Advanced", "Actions", "Plugins"];
    private static SettingsWindow? current;
    private readonly AppModel model;
    private readonly SettingsPages content;
    private readonly string placement;
    private readonly DispatcherTimer keepPlace;
    private readonly UISettings textSettings = new();
    private readonly ScrollViewer scroller;

    public static string? BusyWith => current?.content.BusyWith;

    public static void Show(AppModel model, string? page = null)
    {
        if (current is not { } window)
        {
            current = window = new(model);
            window.Closed += (_, _) => current = null;
        }
        if (PageNames.FirstOrDefault(name => name.Equals(page, StringComparison.OrdinalIgnoreCase)) is { } title)
            window.content.Pages.Go(title);
        window.Bring();
    }

    private SettingsWindow(AppModel model) : base("MaccyPlus Settings", new Border(), DefaultWidth, DefaultHeight)
    {
        this.model = model;
        placement = Path.Combine(model.DataFolder, "settings-window.txt");
        var saved = ReadPlace();
        content = new(model, this, saved.Page);
        Content = scroller = new ScrollViewer
        {
            Content = content.Pages,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };
        scroller.SizeChanged += (_, _) => FitPageWidth();
        ApplyTextScale();
        textSettings.TextScaleFactorChanged += TextScaleChanged;
        MinWidth = 0;
        MinHeight = 0;
        RestorePlace(saved);
        keepPlace = new() { Interval = TimeSpan.FromMilliseconds(400) };
        keepPlace.Tick += (_, _) => { keepPlace.Stop(); Fit(clamp: true); SavePlace(); };
        SourceInitialized += (_, _) => Fit(clamp: true);
        LocationChanged += (_, _) => PlaceChanged();
        SizeChanged += (_, _) => PlaceChanged();
        StateChanged += (_, _) => PlaceChanged();
        SystemParameters.StaticPropertyChanged += SystemChanged;
        Closing += (_, e) =>
        {
            if (content.HasDraft && !model.IsEnding &&
                !Ask(this, "Discard unsaved commands?", "Edited commands will be lost when Settings closes.", "Discard Changes", danger: true))
                e.Cancel = true;
        };
        Closed += (_, _) =>
        {
            keepPlace.Stop();
            SavePlace();
            SystemParameters.StaticPropertyChanged -= SystemChanged;
            textSettings.TextScaleFactorChanged -= TextScaleChanged;
            content.Dispose();
        };
    }

    internal double TextScale => Math.Max(1, textSettings.TextScaleFactor);

    private void TextScaleChanged(UISettings settings, object args) => Dispatcher.BeginInvoke(ApplyTextScale);

    private void ApplyTextScale()
    {
        var factor = TextScale;
        content.Pages.LayoutTransform = factor == 1 ? Transform.Identity : new ScaleTransform(factor, factor);
        FitPageWidth();
    }

    private void FitPageWidth()
    {
        const double least = 400;
        var needsScroll = scroller.ActualWidth > 0 && scroller.ActualWidth < least * TextScale;
        scroller.HorizontalScrollBarVisibility = needsScroll ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        content.Pages.Width = needsScroll ? least : double.NaN;
    }

    private void SystemChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.WorkArea)) PlaceChanged();
    }

    private void PlaceChanged()
    {
        Fit(clamp: false);
        keepPlace.Stop();
        keepPlace.Start();
    }

    private void Fit(bool clamp)
    {
        var room = PDScreen.Room(this);
        MinWidth = Math.Min(520, room.Width);
        MinHeight = Math.Min(320, room.Height);
        MaxWidth = room.Width;
        MaxHeight = room.Height;
        if (!clamp || WindowState != WindowState.Normal ||
            System.Windows.Forms.Control.MouseButtons.HasFlag(System.Windows.Forms.MouseButtons.Left)) return;
        var left = Math.Clamp(Left, room.Left, Math.Max(room.Left, room.Right - ActualWidth));
        var top = Math.Clamp(Top, room.Top, Math.Max(room.Top, room.Bottom - ActualHeight));
        if (double.IsFinite(left) && left != Left) Left = left;
        if (double.IsFinite(top) && top != Top) Top = top;
    }

    private (string Page, Rect Bounds) ReadPlace()
    {
        try
        {
            var lines = File.ReadAllLines(placement);
            if (lines.Length == 5 &&
                lines.Skip(1).All(value => double.TryParse(value, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)))
            {
                var values = lines.Skip(1).Select(value => double.Parse(value, CultureInfo.InvariantCulture)).ToArray();
                if (values[2] > 0 && values[3] > 0) return (lines[0], new(values[0], values[1], values[2], values[3]));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return ("General", Rect.Empty);
    }

    private void RestorePlace((string Page, Rect Bounds) saved)
    {
        if (saved.Bounds.IsEmpty) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        (Left, Top, Width, Height) = (saved.Bounds.Left, saved.Bounds.Top, saved.Bounds.Width, saved.Bounds.Height);
    }

    private void SavePlace()
    {
        var bounds = RestoreBounds;
        if (bounds.IsEmpty) return;
        try
        {
            File.WriteAllLines(placement, [content.Pages.Open, .. new[] { bounds.Left, bounds.Top, bounds.Width, bounds.Height }
                .Select(value => value.ToString(CultureInfo.InvariantCulture))]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            model.Log.Error("The Settings window position could not be saved.");
        }
    }
}

internal sealed partial class SettingsPages : IDisposable
{
    private readonly AppModel model;
    private readonly Window? owner;
    private readonly IReadOnlyList<MarketplaceListing>? pictureMarketplaces;
    private readonly bool pictureRelease;
    private readonly IReadOnlyDictionary<string, (string Name, string Glyph)>? picturePrograms;
    private readonly CancellationTokenSource closed = new();
    private bool disposed;

    public SettingsPages(AppModel model, Window? owner = null, string page = "General", Guid? rule = null,
        IReadOnlyList<MarketplaceListing>? pictureMarketplaces = null, bool pictureRelease = false,
        IReadOnlyDictionary<string, (string Name, string Glyph)>? picturePrograms = null)
    {
        this.model = model;
        this.owner = owner;
        this.pictureMarketplaces = pictureMarketplaces;
        this.pictureRelease = pictureRelease;
        this.picturePrograms = picturePrograms;
        selectedRule = rule;
        Pages = new([
            new("General", "\uE713", General),
            new("Storage", "\uE7B8", Storage),
            new("Appearance", "\uE790", Appearance),
            new("Ignore", "\uE733", Ignore),
            new("Advanced", PDGlyph.Gear, Advanced),
            new("Actions", "\uE945", Actions),
            new("Plugins", "\uEA86", Plugins),
        ], page);
        Pages.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Pages.RowDefinitions.Add(new());
        foreach (UIElement child in Pages.Children) Grid.SetRowSpan(child, 2);
        Pages.SizeChanged += (_, e) => UseNarrowSidebar(e.NewSize.Width < 620);
        UseSettingsIcons();
        model.Changed += ModelChanged;
        model.Rules.Changed += RulesChanged;
        model.Plugins.Changed += PluginsChanged;
    }

    public PDSettings Pages { get; }
    public bool HasDraft => commandDrafts.Values.Any(draft => draft.IsDirty);
    public string? BusyWith => HasDraft ? "there are unsaved changes to a command" :
        pluginBusy ? "a plugin operation is still running" : null;

    private void UseSettingsIcons()
    {
        if (Pages.Children[1] is not DockPanel sidebar || sidebar.Children.OfType<ListBox>().FirstOrDefault() is not { } list)
            return;
        SetIcons(list.Items.OfType<ListBoxItem>());
        ((INotifyCollectionChanged)list.Items).CollectionChanged += (_, e) =>
        {
            if (e.NewItems is not null) SetIcons(e.NewItems.OfType<ListBoxItem>());
        };

        void SetIcons(IEnumerable<ListBoxItem> items)
        {
            foreach (var item in items)
            {
                var name = AutomationProperties.GetName(item);
                if (name is not ("Ignore" or "Advanced") || item.Content is not DockPanel row ||
                    row.Children.OfType<Border>().FirstOrDefault() is not { Child: TextBlock icon } circle)
                    continue;
                if (name == "Ignore")
                {
                    icon.RenderTransformOrigin = new Point(0.5, 0.5);
                    icon.RenderTransform = new ScaleTransform(-1, 1);
                    continue;
                }
                var ink = Pages.Open == name ? PDColor.OnAccent : PDColor.Accent;
                var large = Icon(PDGlyph.Gear, 13, ink).Margin(3, 0, 0, 4);
                var small = Icon(PDGlyph.Gear, 9, ink).Margin(0, 4, 3, 0);
                (large.HorizontalAlignment, large.VerticalAlignment) = (HorizontalAlignment.Left, VerticalAlignment.Bottom);
                (small.HorizontalAlignment, small.VerticalAlignment) = (HorizontalAlignment.Right, VerticalAlignment.Top);
                circle.Child = new Grid { Children = { large, small } };
            }
        }
    }

    private void UseNarrowSidebar(bool narrow)
    {
        // PDSettings supplies the same sidebar navigation when the content goes underneath it.
        var body = Pages.Children[0];
        var navigation = (FrameworkElement)Pages.Children[1];
        Pages.ColumnDefinitions[0].Width = new GridLength(narrow ? 0 : 208);
        Grid.SetColumn(navigation, narrow ? 1 : 0);
        Grid.SetRowSpan(navigation, narrow ? 1 : 2);
        Grid.SetRow(body, narrow ? 1 : 0);
        Grid.SetRowSpan(body, narrow ? 1 : 2);
        navigation.MaxHeight = narrow ? 104 : double.PositiveInfinity;
    }

    private bool Set(Func<AppSettings, AppSettings> edit)
    {
        if (model.Settings.Update(edit)) return true;
        model.Notices.Show("Settings could not be saved.");
        return false;
    }

    private bool Try(Action action, string problem)
    {
        try { action(); return true; }
        catch (ActionException e) { model.Notices.Show(e.Message); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            model.Notices.Show(problem);
        }
        return false;
    }

    private void ModelChanged()
    {
        UpdateShortcutStates();
        UpdateGeneralStatus();
    }

    private void PluginsChanged(object? sender, EventArgs e) =>
        Pages.Dispatcher.BeginInvoke(() =>
        {
            if (disposed) return;
            ShowRule();
            if (!pluginBusy) fillPluginPage?.Invoke();
        });

    private void ShowSheet(string title, double width, Func<Action, FrameworkElement> make)
    {
        PDWindow? sheet = null;
        var usable = PDScreen.Room(owner).Width;
        var body = make(() => sheet!.Close());
        var factor = owner is SettingsWindow settings ? settings.TextScale : 1;
        body.LayoutTransform = factor == 1 ? Transform.Identity : new ScaleTransform(factor, factor);
        sheet = new(title, body, Math.Min(width * factor, Math.Max(1, usable - 20)))
        {
            Owner = owner,
            ShowInTaskbar = false,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        sheet.ShowDialog();
    }

    private static PDButton Small(string label, Action click, string tip = "", string? glyph = null) =>
        new(label, click, tip, small: true, glyph: glyph);

    private static PDBlock Note(string words) => new(Text(words, PDFont.Small, PDColor.SecondaryInk, wrap: true));

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        model.Changed -= ModelChanged;
        model.Rules.Changed -= RulesChanged;
        model.Plugins.Changed -= PluginsChanged;
        closed.Cancel();
        closed.Dispose();
    }
}
