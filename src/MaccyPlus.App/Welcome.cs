using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MaccyPlus.Core;
using PadinaDesign;
using PadinaKit;
using static PadinaDesign.PD;

namespace MaccyPlus.App;

internal static class Welcome
{
    public const double Width = 488;
    private static PDWindow? window;

    public static void Show(AppModel model)
    {
        model.Kit.MakeWay();
        if (window is null)
        {
            var content = (Border)Body(model, () => window?.Close());
            window = new PDWindow("Welcome", content, Width);
            // The window scrolls as a whole when the screen is too low: the part above the switch and Done gives up that height instead.
            var outer = (ScrollViewer)window.Content;
            var words = ((DockPanel)content.Child).Children.OfType<ScrollViewer>().Single();
            outer.ScrollChanged += (_, _) =>
            {
                if (outer.ScrollableHeight > 0.5) words.MaxHeight = Math.Max(0, words.ActualHeight - outer.ScrollableHeight);
            };
            window.Closed += (_, _) =>
            {
                model.Kit.Usage.AwaitingWelcome = false;
                window = null;
            };
        }
        window.Bring();
    }

    internal static string OpenText(AppModel model) =>
        $"Click its icon{(model.PopupKey is { } key ? $" or press {key}" : "")} to open your history. Type to search, then press Enter to {(model.Settings.Current.PasteByDefault ? "paste" : "copy")} an item.";

    internal static FrameworkElement Body(AppModel model, Action close)
    {
        var state = model.Kit.ReadSignIn();
        var startStatus = Text(StartupStatus(state), PDFont.Meta, PDColor.SecondaryInk, wrap: true);
        PDToggle? start = null;
        start = new PDToggle("Start with Windows", state == SignInState.On, on =>
        {
            var actual = model.Kit.SetSignIn(on);
            start!.On = actual == SignInState.On;
            startStatus.Text = StartupStatus(actual);
            startStatus.Visibility = actual == SignInState.SwitchedOffInWindows ? Visibility.Visible : Visibility.Collapsed;
        });
        startStatus.Visibility = state == SignInState.SwitchedOffInWindows ? Visibility.Visible : Visibility.Collapsed;

        var support = model.Kit.SupportEntry();
        var done = new PDButton("Done", close, "Close this window", PDButtonKind.Filled, small: true).Default().Cancel();
        done.HorizontalAlignment = HorizontalAlignment.Right;
        var words = V(16,
                Fill(V(4, Text("Welcome to MaccyPlus", PDFont.Sentence, wrap: true).Heading(1),
                    Text("You copy a Jira key, a link or a terminal command, then open, search or tidy it by hand. MaccyPlus keeps your clipboard history and does that next step for you.",
                        PDFont.Body, PDColor.SecondaryInk, wrap: true)),
                    left: new Image { Source = PDLook.AppIcon, Width = 56, Height = 56, VerticalAlignment = VerticalAlignment.Top }.Smooth().Margin(0, 0, 12)),
                Point(PDGlyph.Clipboard, "MaccyPlus lives in the system tray.", OpenText(model)),
                Point(GuidePages.BoltGlyph, "Actions work on what you copy.",
                    "Right-click an item to open a Jira key, search a link or unwrap a copied command. Rules and per-action shortcuts live in Settings › Actions."),
                Point("\uE897", "Icon missing?",
                    "Click the arrow near the clock to see the taskbar's hidden icons. Drag MaccyPlus to the taskbar to keep it visible."),
                Box(Fill(V(2, Text("Free and open source", PDFont.Title, wrap: true).Heading(2),
                        Text("If MaccyPlus saves you time, a coffee on Ko-fi keeps the next one coming.", PDFont.Meta, PDColor.SecondaryInk, wrap: true)),
                        right: new PDButton(support.Title, () => support.Run?.Invoke(), "Open Ko-fi in your browser", small: true).Margin(12)),
                    PDColor.Soft, PDRadius.Group, 12, 12, PDColor.Stroke),
                V(6, new PDGroup("", start), startStatus.Margin(6, 0, 6)))
            .Margin(24, 24, 24, 16);
        var body = new ScrollViewer { Content = words, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        // The usage switch stays with Done, under what scrolls: whoever can press it has had the switch on screen.
        var foot = V(16, UsageSettings.WelcomeGroup(model.Kit.Usage, "Settings › General"), done).Margin(24, 0, 24, 24);
        // The foot is docked first, so the keyboard's order has to be said.
        foreach (var (part, order) in new (FrameworkElement, int)[] { (body, 0), (foot, 1) })
        {
            KeyboardNavigation.SetTabNavigation(part, KeyboardNavigationMode.Local);
            KeyboardNavigation.SetTabIndex(part, order);
        }
        DockPanel.SetDock(foot, Dock.Bottom);
        var sheet = new DockPanel();
        sheet.Children.Add(foot);
        sheet.Children.Add(body);
        return new Border { Child = sheet }.Color(Border.BackgroundProperty, PDColor.Window);
    }

    private static string StartupStatus(SignInState state) => state == SignInState.SwitchedOffInWindows
        ? "MaccyPlus is switched off in Windows Settings › Apps › Startup." : "";

    private static FrameworkElement Point(string glyph, string title, string detail) =>
        Fill(V(2, Text(title, PDFont.Title, wrap: true), Text(detail, PDFont.Body, PDColor.SecondaryInk, wrap: true)),
            left: new PDSign(PDRole.News, glyph, 32) { VerticalAlignment = VerticalAlignment.Top }.Margin(0, 0, 12));
}
