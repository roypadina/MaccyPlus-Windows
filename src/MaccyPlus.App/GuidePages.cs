using System.Windows;
using System.Windows.Controls;
using PadinaDesign;
using PadinaKit;
using static PadinaDesign.PD;

namespace MaccyPlus.App;

internal static class GuidePages
{
    public static readonly IReadOnlyList<GuidePage> Tour =
    [
        Page("history", "Your clipboard, one key away",
            "Press Win+Alt+C or click the tray icon, then type to search. Enter copies the item, Alt+Enter pastes it, and Alt+P pins it to the top.",
            "The history pop-up with a search and a few copied items.", () => History(search: true)),
        Page("actions", "Act on what you copied",
            "The Actions list beside the history shows what fits the selected item. Open it, search for it or send it on. Press Ctrl+Alt+1 through Ctrl+Alt+9, or click an action.",
            "A copied link selected in the history, with its three actions beside it.", Actions),
        Page("rules", "Rules decide what fits",
            "In Settings › Actions, a rule matches what you copy, such as a link, a ticket key, a file path, a pattern or the app it came from. The top action is the default.",
            "Two rules in Settings › Actions, each with a condition and actions.", Rules),
        Page("shortcuts", "One key per action",
            "Give an action its own global shortcut to run it on your latest copy from any app. A rule can also run its default action automatically when a matching value is copied.",
            "Two actions with their own shortcuts and the run-automatically switch.", Shortcuts),
        Page("plugins", "Add your own actions",
            "Settings › Plugins adds conditions and actions without rebuilding the app. Use a JSON transform or a small sandboxed script. Plugins you add can work on text without access to files or the network.",
            "The Plugins list with three example plugins switched on.", Plugins),
        Page("agents", "Scripts can leave you values",
            "Scripts and AI agents can add, label and read history items with the MaccyPlus history command. A value they made waits at the top of your history.",
            "PowerShell adding a labelled item to history.", Agents),
        Page("menu", "Right-click for the rest",
            "Right-click the tray icon for updates, Settings, About, Report a Bug, Request a Feature and this guide. Alt-click the icon to pause or resume recording.",
            "The MaccyPlus tray icon and its right-click menu.", Menu)
    ];

    public static readonly IReadOnlyList<GuidePage> News = [];

    private static GuidePage Page(string id, string title, string text, string picture, Func<FrameworkElement> art) =>
        new()
        {
            Id = id, Introduced = "2.14.0", Title = title, Text = text, Picture = picture,
            Art = () => new Viewbox
            {
                Child = art(), StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(12)
            }
        };

    private static FrameworkElement History(bool search)
    {
        var rows = Card(search ? 330 : 258, V(3,
            search ? Box(Fill(Text("Search history", PDFont.Meta, PDColor.SecondaryInk),
                    left: Icon(PDGlyph.Search, 14, PDColor.SecondaryInk).Margin(0, 0, 7)),
                PDColor.Soft, PDRadius.Chip, 8, 6) : null,
            Row(PDGlyph.File, "Meeting notes for Thursday", "Ctrl+N"),
            Row(PDGlyph.Link, search ? "https://example.com/report.pdf" : "https://example.com", "Ctrl+1", selected: true),
            Row(PDGlyph.Text, "ABC-123", "Ctrl+2"),
            Row(PDGlyph.Text, "git status --short", "Ctrl+3")));
        rows.VerticalAlignment = VerticalAlignment.Top;
        return rows;
    }

    private static FrameworkElement Actions() => H(8, History(search: false),
        Card(218, V(3, Text("Actions", PDFont.SmallStrong, PDColor.SecondaryInk).Margin(8, 1, 0, 3),
            Row(PDGlyph.Globe, "Open as URL", "Ctrl+Alt+1", selected: true),
            Row(PDGlyph.Search, "Web search", "Ctrl+Alt+2"),
            Row(PDGlyph.Send, "Send to ntfy", "Ctrl+Alt+3"))));

    private static FrameworkElement Rules() => Card(414, V(8,
        Rule("Open ticket", "Matches the pattern [A-Z]+-[0-9]+", "Web search"),
        Rule("Reveal paths in Explorer", "Copied value is a file or folder path", "Reveal in Explorer", "Open file")));

    private static FrameworkElement Rule(string name, string condition, params string[] actions) => Box(
        V(4, [Text(name, PDFont.Title), Row(PDGlyph.Filter, condition),
            .. actions.Select(action => Row(PDGlyph.Right, action))]), PDColor.Soft, PDRadius.Card, 10, 6);

    private static FrameworkElement Shortcuts() => Card(428, V(4,
        Row(PDGlyph.Search, "Web search", "Ctrl+Alt+Win+J"),
        Row(PDGlyph.Folder, "Reveal in Explorer", "Ctrl+Alt+Win+F"),
        Hairline(),
        new PDToggle("Run the default action automatically", true, _ => { },
            "When a matching value is copied.")));

    private static FrameworkElement Plugins() => Card(380, V(4,
        Text("Plugins", PDFont.Title).Margin(8, 4, 0, 3),
        Plugin("Strip tracking parameters", "Declarative · action"),
        Plugin("Title Case", "JavaScript · action"),
        Plugin("Looks like an order number", "JavaScript · condition")));

    private static FrameworkElement Plugin(string name, string description) => Fill(
        V(1, Text(name, PDFont.BodyStrong), Text(description, PDFont.Meta, PDColor.SecondaryInk)),
        left: new PDSign(PDRole.News, PDGlyph.Gear, 29).Margin(0, 0, 9),
        right: Icon(PDGlyph.Check, 16, PDColor.RoleInk(PDRole.Ready)).Margin(8)).Margin(8, 4, 8, 4);

    private static FrameworkElement Agents() => Card(470, V(6,
        Text("PowerShell", PDFont.SmallStrong, PDColor.SecondaryInk),
        Text("PS> $bin = Join-Path $env:LOCALAPPDATA `\n    'Programs\\MaccyPlus\\bin\\maccyplus.exe'\n\n" +
            "PS> & $bin history add --text 'SELECT 1;' `\n    --label orders-debug --note 'Test database'\n\nPS> & $bin history list --label orders-debug",
            PDFont.Code, wrap: true)).Margin(6));

    private static FrameworkElement Menu()
    {
        var tray = Box(H(8, Icon(PDGlyph.Up, 12),
            new Image { Source = PDLook.AppIcon, Width = 18, Height = 18 }.Smooth(),
            Text("10:30", PDFont.Meta)), PDColor.Soft, PDRadius.Chip, 8, 3);
        tray.HorizontalAlignment = HorizontalAlignment.Right;
        return V(5, Card(236, V(0,
            Row(null, "Open History"),
            Row(null, "Turn Off Recording"),
            Hairline(),
            Row(null, "Check for Updates…"),
            Row(null, "Settings…"),
            Row(null, "About MaccyPlus"),
            Row(null, "Report a Bug…"),
            Row(null, "Request a Feature…"),
            Row(null, "MaccyPlus Guide", selected: true),
            Hairline(),
            Row(null, "Quit MaccyPlus"))), tray);
    }

    private static FrameworkElement Row(string? glyph, string title, string? key = null, bool selected = false)
    {
        var ink = selected ? PDColor.OnAccent : PDColor.Ink;
        var secondary = selected ? PDColor.OnAccent : PDColor.SecondaryInk;
        var line = Fill(Text(title, PDFont.Meta, ink), left: glyph is null ? null : Icon(glyph, 13, secondary).Margin(0, 0, 7),
            right: key is null ? null : Text(key, PDFont.Small, secondary).Margin(7));
        return selected ? Box(line, PDColor.Accent, PDRadius.Chip, 8, 3) : line.Margin(8, 3, 8, 3);
    }

    private static Border Card(double width, UIElement body)
    {
        var card = Box(body, PDColor.Window, PDRadius.Group, 8, 8, PDColor.Stroke);
        card.Width = width;
        return card;
    }
}
