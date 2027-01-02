using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using MaccyPlus.Core;
using PadinaDesign;
using PadinaKit;
using static PadinaDesign.PD;

namespace MaccyPlus.App;

internal static class GuidePages
{
    internal const string BoltGlyph = "\uE945";
    private const string PinGlyph = "\uE718", TerminalGlyph = "\uE756";

    private static readonly IReadOnlyList<GuidePage> TourPages =
    [
        Page("history", "Your clipboard, one key away",
            "",  // HistoryText
            "The history pop-up with a search and a few copied items.", () => History(search: true)),
        Page("actions", "Act on what you copied",
            $"The Actions list beside the history shows what fits the selected item: open it, search for it, send it on. Press {HotkeySpec.DisplayText("ctrl+alt+1")} to {HotkeySpec.DisplayText("ctrl+alt+9")}, or click an action.",
            "A copied link selected in the history, with its three actions beside it.", Actions),
        Page("rules", "Rules decide what fits",
            "In Settings › Actions, a rule matches what you copy, such as a link, a ticket key, a file path, a pattern or the app it came from, and lists the actions for it. The top action is the default.",
            "Two rules in Settings › Actions, each with a condition and actions.", Rules),
        Page("shortcuts", "One key per action",
            "Give any action its own global shortcut to run it on your latest copy from any app. A rule can also run its default action by itself whenever a matching value is copied.",
            "Two actions with their own shortcuts and the run-automatically switch.", Shortcuts),
        Page("plugins", "Add your own actions",
            "Settings › Plugins adds conditions and actions without rebuilding the app. Use a JSON transform or a small sandboxed script. Plugins you add can work on text without access to files or the network.",
            "The Plugins list with three example plugins switched on.", Plugins),
        Page("agents", "Scripts can leave you values",
            "Scripts and AI agents can add, label and read history items with the MaccyPlus history command, so a value they made is waiting at the top of your history.",
            "PowerShell adding a labelled item to history.", Agents),
        Page("menu", "Right-click for the rest",
            "Right-click the tray icon for updates, Settings, About, Report a Bug, Request a Feature, this guide and What's New. Alt-click the icon to pause recording copies. Drag an update pop-up to move it.",
            "The MaccyPlus tray icon and its right-click menu.", () => Menu("Check for Updates…"))
    ];

    public static readonly IReadOnlyList<GuidePage> News =
    [
        Page("guide", "New: the MaccyPlus Guide",
            "A short guide walks through the history, actions, rules and shortcuts. Open it any time from the bottom of the history, the right-click menu or About.",
            "The clipboard history pop-up shown in the MaccyPlus Guide.", () => History(search: true)) with { ShowInGuide = "history" },
        Page("update-notices", "Choose when updates appear",
            "Choose when updates appear in Settings › General. Drag the pop-up to move it. Use Later for a reminder.",
            "The MaccyPlus tray menu with an update ready to install.", () => Menu("Install Update 2.16.0…")) with { Introduced = "2.15.0" },
    ];

    /// <summary>The guide's pages with the user's own keys. The guide asks for a page each time it shows one.</summary>
    public static IReadOnlyList<GuidePage> Tour(AppModel model) => new LiveTour(model);

    internal static string HistoryText(AppModel model)
    {
        var settings = model.Settings.Current;
        var open = model.PopupKey is { } key ? $"Press {key} or click" : "Click";
        var (enter, other) = settings.PasteByDefault ? ("pastes", "copies") : ("copies", "pastes");
        var altEnter = HotkeySpec.DisplayText("alt+enter");
        var rest = Hotkey.TryParse(settings.PinShortcut, out var pin)
            ? $"Enter {enter} the item, {altEnter} {other} it, and {pin.Text} pins it to the top."
            : $"Enter {enter} the item, and {altEnter} {other} it.";
        return $"{open} the tray icon, then type to search. {rest}";
    }

    /// <summary>An open guide or Welcome follows a changed setting: both draw their words only once.</summary>
    internal static void Follow(AppModel model)
    {
        Func<AppModel, string>[] texts = [HistoryText, Welcome.OpenText];
        var shown = texts.Select(text => text(model)).ToArray();
        model.ShortcutsApplied += () =>
        {
            for (var i = 0; i < texts.Length; i++)
            {
                var now = texts[i](model);
                if (now == shown[i]) continue;
                if (Application.Current?.CheckAccess() == true)
                    foreach (Window window in Application.Current.Windows) Replace(window, shown[i], now);
                shown[i] = now;
            }
        };
    }

    internal static void Replace(DependencyObject part, string old, string now)
    {
        if (part is TextBlock block && block.Text == old) block.Text = now;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(part); i++) Replace(VisualTreeHelper.GetChild(part, i), old, now);
    }

    private sealed class LiveTour(AppModel model) : IReadOnlyList<GuidePage>
    {
        public int Count => TourPages.Count;
        public GuidePage this[int index] => index == 0 ? TourPages[0] with { Text = HistoryText(model) } : TourPages[index];
        public IEnumerator<GuidePage> GetEnumerator() => Enumerable.Range(0, Count).Select(index => this[index]).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static GuidePage Page(string id, string title, string text, string picture, Func<FrameworkElement> art) =>
        new()
        {
            Id = id, Introduced = "2.14.0", Title = title, Text = text, Picture = picture,
            Art = () => new Viewbox { Child = art(), StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(id == "rules" ? 21 : 12) }
        };

    private static FrameworkElement History(bool search)
    {
        var rows = Card(search ? 330 : 258, V(3,
            search ? Box(Fill(Text("rep", PDFont.Meta),
                    left: Icon(PDGlyph.Search, 14, PDColor.SecondaryInk).Margin(0, 0, 7)),
                PDColor.Soft, PDRadius.Chip, 8, 6) : null,
            Row(PDGlyph.File, search ? "Meeting notes for Thursday" : "Meeting notes", "ctrl+n", pinned: true),
            Row(PDGlyph.Link, search ? "https://example.com/report.pdf" : "https://example.com", "ctrl+1", selected: true),
            Row(PDGlyph.File, "ABC-123", "ctrl+2"),
            Row(TerminalGlyph, "git status --short", "ctrl+3")));
        rows.VerticalAlignment = VerticalAlignment.Top;
        return rows;
    }

    private static FrameworkElement Actions() => H(10, History(search: false),
        Card(218, V(3, Text("Actions", PDFont.SmallStrong, PDColor.SecondaryInk).Margin(8, 1, 0, 3),
            Row(PDGlyph.Globe, "Open as URL", "ctrl+alt+1", selected: true),
            Row(PDGlyph.Search, "Web search", "ctrl+alt+2"),
            Row(PDGlyph.Send, "Send to ntfy", "ctrl+alt+3"))));

    private static FrameworkElement Rules() => Card(414, V(8,
        Rule("Open ticket", "Matches the pattern [A-Z]+-[0-9]+", "Web search: example.com/browse/{query}"),
        Rule("Reveal paths in Explorer", "Copied value is a file or folder path", "Reveal in Explorer", "Open file")));

    private static FrameworkElement Rule(string name, string condition, params string[] actions) => Box(
        V(4, [Text(name, PDFont.Title), Row(PDGlyph.Filter, condition),
            .. actions.Select(action => Row(BoltGlyph, action))]), PDColor.Soft, PDRadius.Card, 10, 6);

    private static FrameworkElement Shortcuts() => Card(428, V(4,
        Shortcut("Web search", "win+ctrl+alt+j"),
        Shortcut("Reveal in Explorer", "win+ctrl+alt+f"),
        Hairline(),
        new PDToggle("Run the default action automatically", true, _ => { },
            "When a matching value is copied.").Margin(-16, 0, -16, 0)));

    private static FrameworkElement Shortcut(string name, string key) => Fill(Text(name, PDFont.Meta),
        left: Icon(BoltGlyph, 13, PDColor.SecondaryInk).Margin(0, 0, 7),
        right: H(8, Text("Shortcut:", PDFont.Small, PDColor.SecondaryInk),
            Box(Text(HotkeySpec.DisplayText(key), PDFont.Code), PDColor.Surface, PDRadius.Chip, 8, 3, PDColor.Stroke))).Margin(8, 3, 8, 3);

    private static FrameworkElement Plugins() => Card(380, V(4,
        Text("Plugins", PDFont.Title).Margin(8, 4, 0, 3),
        Plugin("Strip tracking parameters", "Declarative · action", "{ }"),
        Plugin("Title Case", "JavaScript · action", "</>"),
        Plugin("Looks like an order number", "JavaScript · condition", "</>")));

    private static FrameworkElement Plugin(string name, string description, string symbol)
    {
        var icon = Text(symbol, PDFont.Code with { Weight = FontWeights.SemiBold }, PDColor.Accent);
        icon.Width = 28;
        icon.TextAlignment = TextAlignment.Center;
        var toggle = new CheckBox { IsChecked = true, Focusable = false, VerticalAlignment = VerticalAlignment.Center };
        toggle.SetResourceReference(FrameworkElement.StyleProperty, "PD.Switch");
        return Fill(V(1, Text(name, PDFont.BodyStrong), Text(description, PDFont.Meta, PDColor.SecondaryInk)),
            left: icon.Margin(0, 0, 9), right: toggle.Margin(8)).Margin(8, 4, 8, 4);
    }

    private static FrameworkElement Agents() => Card(470, V(6,
        Text("PowerShell", PDFont.SmallStrong, PDColor.SecondaryInk),
        Text("PS> $bin = Join-Path $env:LOCALAPPDATA `\n    'Programs\\MaccyPlus\\bin\\maccyplus.exe'\n\n" +
            "PS> & $bin history add --text 'SELECT 1;' `\n    --label orders-debug --note 'Test database'\n\nPS> & $bin history list --label orders-debug",
            PDFont.Code, wrap: true)).Margin(6));

    private static FrameworkElement Menu(string update)
    {
        var tray = Box(H(8, Icon(PDGlyph.Up, 12),
            new Image { Source = PDLook.AppIcon, Width = 18, Height = 18 }.Smooth(),
            Text("10:30", PDFont.Meta)), PDColor.Soft, PDRadius.Chip, 8, 3);
        tray.HorizontalAlignment = HorizontalAlignment.Right;
        return V(5, Card(246, V(0,
            Row(null, "Open History"),
            Row(null, "Turn Off Recording"),
            MenuDivider(),
            Row(null, update),
            MenuDivider(),
            Row(null, "Settings…", "ctrl+,"),
            Row(null, "About MaccyPlus"),
            Row(null, "Report a Bug…"),
            Row(null, "Request a Feature…"),
            Row(null, "MaccyPlus Guide", selected: true),
            Row(null, "What's New in MaccyPlus"),
            MenuDivider(),
            Row(null, "Quit MaccyPlus", "ctrl+q"))), tray);
    }

    private static Border MenuDivider() => Hairline().Margin(8, 5, 8, 5);

    private static FrameworkElement Row(string? glyph, string title, string? key = null, bool selected = false, bool pinned = false)
    {
        var ink = selected ? PDColor.OnAccent : PDColor.Ink;
        var secondary = selected ? PDColor.OnAccent : PDColor.SecondaryInk;
        var line = Fill(Text(title, PDFont.Meta, ink, wrap: true), left: glyph is null ? null : Icon(glyph, 13, secondary).Margin(0, 0, 7),
            right: key is null ? null : H(5, pinned ? Icon(PinGlyph, 12, secondary) : null,
                Text(HotkeySpec.DisplayText(key), PDFont.Code with { Size = 12 }, secondary)).Margin(7));
        return selected ? Box(line, PDColor.Accent, PDRadius.Chip, 8, 3) : line.Margin(8, 3, 8, 3);
    }

    private static Border Card(double width, UIElement body)
    {
        var card = Box(body, PDColor.Window, PDRadius.Group, 8, 8, PDColor.Stroke);
        card.Width = width;
        if (!PDLook.HighContrast) card.Effect = new DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Direction = 270, Opacity = 0.18 };
        return card;
    }
}
