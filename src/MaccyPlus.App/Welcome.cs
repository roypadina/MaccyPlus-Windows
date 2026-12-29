using System.Windows;
using System.Windows.Controls;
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
            void Close() => window?.Close();
            window = new PDWindow("Welcome", Body(model, Close, () =>
            {
                Close();
                model.Kit.Guide.ShowTour();
            }), Width);
            window.Closed += (_, _) => window = null;
        }
        window.Bring();
    }

    internal static PDSetupSheet Body(AppModel model, Action close, Action guide)
    {
        var settings = model.Settings.Current;
        var shortcut = Hotkey.TryParse(settings.PopupShortcut, out var key) &&
            model.Shortcuts.GetValueOrDefault(new(HotkeyPurpose.Popup))?.Problem is null ? $" or press {key.Text}" : "";
        var enter = settings.PasteByDefault ? "paste" : "copy";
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
        return new PDSetupSheet("Welcome to MaccyPlus",
            "Keep what you copy. Open links, look up ticket keys or tidy terminal commands with an action.",
            V(16,
                Point(PDGlyph.Clipboard, "Open your clipboard history",
                    $"Click the MaccyPlus tray icon{shortcut}. Type to search, then press Enter to {enter} the selected item."),
                Point(PDGlyph.Up, "Look by the clock",
                    "If you don't see the icon, click the small arrow in the taskbar corner. You can drag the icon out so it stays visible."),
                Point(PDGlyph.Filter, "Make a rule for your copies",
                    "Right-click an item to see its actions. Set up rules and shortcuts in Settings › Actions."),
                V(6, new PDGroup("", start), startStatus.Margin(6, 0, 6)),
                Box(Fill(Text("Free and open source", PDFont.Title, wrap: true),
                    right: new PDButton(support.Title, () => support.Run?.Invoke(), "Open Ko-fi in your browser", small: true).Margin(8)),
                    PDColor.Soft, PDRadius.Group, 12, 10, PDColor.Stroke)),
            [new PDButton("Done", close, "Close this window", PDButtonKind.Filled).Default().Cancel()],
            leading: new PDButton("MaccyPlus Guide", guide, "Open the seven-page tour") { HorizontalAlignment = HorizontalAlignment.Left },
            sign: new Image { Source = PDLook.AppIcon, Width = 52, Height = 52, VerticalAlignment = VerticalAlignment.Top }.Smooth());
    }

    private static string StartupStatus(SignInState state) => state == SignInState.SwitchedOffInWindows
        ? "MaccyPlus is switched off in Windows Settings › Apps › Startup." : "";

    private static FrameworkElement Point(string glyph, string title, string detail) =>
        Fill(V(2, Text(title, PDFont.Title), Text(detail, PDFont.Body, PDColor.SecondaryInk, wrap: true)),
            left: new PDSign(PDRole.News, glyph, 32) { VerticalAlignment = VerticalAlignment.Top }.Margin(0, 0, 12));
}
