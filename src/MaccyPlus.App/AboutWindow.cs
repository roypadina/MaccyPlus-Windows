using System.Windows;
using System.Windows.Controls;
using MaccyPlus.App.Platform;
using PadinaDesign;
using static PadinaDesign.PD;

namespace MaccyPlus.App;

internal static class AboutWindow
{
    public const double Width = 430;
    private static PDWindow? window;

    public static void Show(AppModel model)
    {
        model.Kit.MakeWay();
        if (window is null)
        {
            window = new PDWindow("About MaccyPlus", Body(model, () => window?.Close()), Width);
            window.Closed += (_, _) => window = null;
        }
        window.Bring();
    }

    internal static FrameworkElement Body(AppModel model, Action close)
    {
        var kit = model.Kit;
        var update = kit.UpdateEntry();
        var support = kit.SupportEntry();
        var group = V(12,
            new Image { Source = PDLook.AppIcon, Width = 88, Height = 88 }.Smooth(),
            V(2, Center("MaccyPlus", PDFont.Sentence, PDColor.Ink).Heading(1),
                Center($"Version {kit.App.Version} ({KitParts.Build})", PDFont.Meta)),
            Centered(Button(update)),
            Hairline(),
            Center("Made by Roy Padina", PDFont.Title, PDColor.Ink),
            Center("A free, open-source clipboard history and automation tool for Windows.", PDFont.Body),
            Centered(new PDFlow(8, Link("GitHub", ""), Link("Contribute", "/blob/main/CONTRIBUTING.md"), Button(support))),
            Centered(new PDFlow(8,
                new PDButton("Welcome…", () => { close(); model.ShowWelcome(); }, "See how to get started", small: true),
                new PDButton("MaccyPlus Guide", () => { close(); kit.Guide.ShowTour(); }, "Open the seven-page tour", small: true))),
            Centered(new PDFlow(8, kit.ReportEntries().Select(entry => Button(entry with { Run = () =>
            {
                close();
                entry.Run?.Invoke();
            } })).ToArray())),
            Hairline(),
            Center("Based on Maccy by Alex Rodionov. MIT.", PDFont.Small));
        return group.Margin(24);

        PDButton Link(string title, string path) => new(title,
            () => new ShellActions().OpenUrl(new Uri(KitParts.Repository + path)), "Open " + title + " in your browser", small: true);
    }

    private static PDButton Button(PDMenuEntry entry) =>
        new(entry.Title, () => entry.Run?.Invoke(), entry.Title, small: true) { IsEnabled = entry.Enabled };

    private static TextBlock Center(string text, PDFont font, string color = PDColor.SecondaryInk)
    {
        var label = Text(text, font, color, wrap: true);
        label.TextAlignment = TextAlignment.Center;
        return label;
    }

    private static FrameworkElement Centered(FrameworkElement element)
    {
        element.HorizontalAlignment = HorizontalAlignment.Center;
        return element;
    }
}
