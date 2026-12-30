using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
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
        var guide = Link("MaccyPlus Guide", () => { close(); kit.Guide.ShowTour(); });
        guide.ToolTip = "A short tour of the history, actions, rules and shortcuts";
        var group = V(12,
            new Image { Source = PDLook.AppIcon, Width = 96, Height = 96 }.Smooth(),
            V(2, Center("MaccyPlus", PDFont.Sentence, PDColor.Ink).Heading(1),
                Center($"Version {kit.App.Version} ({KitParts.Build}) · Beta", PDFont.Meta),
                new PDButton(update.Title, () => update.Run?.Invoke(), "Check for a new MaccyPlus version", small: true)
                {
                    IsEnabled = update.Enabled, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0),
                }),
            V(8, Center("Made by Roy Padina", PDFont.Title, PDColor.Ink).Heading(2),
                Center("I'm a software engineer from Israel who builds small, focused tools to fix the little annoyances in my own day — then shares them free and open source.",
                    PDFont.Body, PDColor.Ink),
                Center("If this app saves you time, a coffee on Ko-fi keeps the next one coming. ☕", PDFont.Body, PDColor.Ink)),
            Row(8, new PDButton(support.Title, () => support.Run?.Invoke(), "Open Ko-fi in your browser", PDButtonKind.Filled, small: true) { MinWidth = 162 },
                ProjectButton("GitHub", "", "Open the project page in your browser", 92)),
            Row(12,
                LinkLine(PDFont.Meta, WebLink("Report an issue", KitParts.Repository + "/issues")),
                LinkLine(PDFont.Meta, Link("Welcome Guide…", () => { close(); model.ShowWelcome(); })),
                LinkLine(PDFont.Meta, guide)),
            Hairline(),
            V(8, Center("Have an idea, or want to help build it?", PDFont.Title, PDColor.Ink).Heading(2),
                Center("Feature requests and pull requests are welcome. Ko-fi supporters go to the front of the queue.", PDFont.Meta),
                Row(8, ProjectButton("Request a feature", "/issues/new?template=feature_request.yml", "Open a feature request on GitHub", 142),
                    ProjectButton("Contribute", "/blob/main/CONTRIBUTING.md", "How to help build MaccyPlus", 112))),
            Hairline().Margin(0, 4, 0, 4),
            V(3,
                LinkLine(PDFont.Small, new Run("Based on "), WebLink("Maccy", "https://github.com/p0deje/Maccy"),
                    new Run(" by Alexey Rodionov · "), WebLink("maccy.app", "https://maccy.app")),
                LinkLine(PDFont.Small, new Run("Kudos to "), WebLink("Sasha Koss", "https://koss.nocorp.me"), new Run(" for help!")),
                Center("Special thank you to Tonia, Anna & Guy! ❤️", PDFont.Small),
                Center("MaccyPlus © Roy Padina · Maccy © Alexey Rodionov · MIT", PDFont.Small)));
        return new Border { Child = group, Padding = new Thickness(24, 32, 24, 24) };
    }

    private static PDButton ProjectButton(string title, string path, string tip, double width) =>
        new(title, () => Open(new Uri(KitParts.Repository + path)), tip, small: true) { MinWidth = width };

    private static Hyperlink WebLink(string title, string address)
    {
        var uri = new Uri(address);
        var link = Link(title, () => Open(uri));
        link.NavigateUri = uri;
        return link;
    }

    private static Hyperlink Link(string title, Action run)
    {
        var link = new Hyperlink(new Run(title));
        link.SetResourceReference(TextElement.ForegroundProperty, PDColor.Accent);
        link.Click += (_, _) => run();
        return link;
    }

    private static void Open(Uri url) => new ShellActions().OpenUrl(url);

    private static TextBlock LinkLine(PDFont font, params Inline[] inlines)
    {
        var label = Center("", font);
        label.Inlines.AddRange(inlines);
        return label;
    }

    private static TextBlock Center(string text, PDFont font, string color = PDColor.SecondaryInk)
    {
        var label = Text(text, font, color, wrap: true);
        label.TextAlignment = TextAlignment.Center;
        return label;
    }

    private static PDFlow Row(double gap, params UIElement[] children) => new(gap, children)
    {
        HorizontalAlignment = HorizontalAlignment.Center,
    };
}
