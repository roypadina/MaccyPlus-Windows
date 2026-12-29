using System.IO;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Media;
using MaccyPlus.App;
using MaccyPlus.App.Popup;
using MaccyPlus.Core;
using PadinaDesign;

namespace Pictures;

internal static class PopupPictures
{
    private static readonly string[] Scenes =
    [
        "popup", "popup-pinned", "popup-label-selected", "popup-footer", "popup-search", "popup-nothing",
        "preview-text", "preview-link", "preview-image", "preview-label", "preview-long", "popup-stack",
        "editor", "popup-footer-hidden", "popup-narrow", "popup-999", "popup-rtl", "popup-contrast", "popup-paused",
    ];

    public static int Save(string folder, bool dark, IReadOnlySet<string> only, double scale)
    {
        var failures = 0;
        foreach (var scene in Scenes)
        {
            if (only.Count > 0 && !only.Contains(scene)) continue;
            try
            {
                var contrast = scene == "popup-contrast";
                PDLook.Use(dark, highContrast: contrast);
                if (contrast && !HasContrastGround(dark))
                {
                    Console.WriteLine($"Skipping popup-contrast-{(dark ? "dark" : "light")}: the active Windows contrast colors do not supply that background.");
                    continue;
                }
                using var sample = new Sample();
                var model = sample.Model;
                model.Settings.Update(s => s with
                {
                    ShowApplicationIcons = true,
                    ShowFooter = scene != "popup-footer-hidden",
                    HighlightMatch = HighlightMatch.Bold,
                    PinTo = scene == "popup-pinned" ? PinTo.Bottom : PinTo.Top,
                    Size = scene == "popup-999" ? 999 : s.Size,
                    WindowSize = scene is "popup-narrow" ? new(300, 400) : new(450, 520),
                });
                var label = model.History.Items.Single(clip => clip.Label == "orders-debug");
                var link = model.History.Items.Single(clip => clip.Title == "https://example.com/docs/getting-started");
                var image = model.History.Items.Single(clip => clip.Content(ClipFormat.Image) is not null);
                var ticket = model.History.Items.Single(clip => clip.Title == "ABC-123");
                var file = Path.Combine(folder, $"{scene}-{(dark ? "dark" : "light")}.png");
                if (scene == "editor")
                {
                    PDPicture.Save(ItemEditorWindow.Picture(model, label), file, 540, scale: scale, rounded: true);
                    continue;
                }

                var many = scene == "popup-999";
                if (many)
                    for (var i = 11; i <= 999; i++)
                        sample.Add($"Meeting note {i} from the sample project", "notepad.exe");
                if (scene == "popup-stack")
                    Complete(model.StartStack([ticket, link, label, image], ItemModifiers.None));
                if (scene is "popup-paused" or "popup-narrow") model.SetPaused(true);
                var longText = scene == "preview-long"
                    ? sample.Add("Can you send me the address of the print shop again? I want to pick up the posters before they close at six this evening", "OUTLOOK.EXE")
                    : null;
                var rtl = scene == "popup-rtl"
                    ? sample.Add(string.Join(' ', Enumerable.Repeat("שלום, נפגשים מחר בעשר ליד הכניסה הראשית. כאן נמצאות הערות הפגישה לדוגמה.", 24)), "ms-teams.exe")
                    : null;
                var view = new PopupView(model, picture: true);
                view.Begin(false, ItemModifiers.None);
                if (scene == "popup-search") view.PictureSearch("re");
                if (scene == "popup-nothing") view.PictureSearch("zzzz");
                if (scene == "popup-footer")
                {
                    view.Key(0x22, ItemModifiers.None);
                    view.Key(0x22, ItemModifiers.None);
                    view.Key(0x28, ItemModifiers.None);
                }
                var selected = scene switch
                {
                    "preview-text" => ticket,
                    "preview-link" => link,
                    "preview-image" => image,
                    "preview-label" or "popup-label-selected" or "popup-pinned" => label,
                    "preview-long" => longText,
                    "popup-rtl" => rtl,
                    _ => null,
                };
                var showPreview = scene.StartsWith("preview-", StringComparison.Ordinal) || scene == "popup-rtl";
                if (selected is not null) view.PictureSelection(selected.Id, showPreview);
                var previewWidth = showPreview ? model.Settings.Current.PreviewWidth : 0;
                view.PreviewLayout(false, previewWidth);
                var width = model.Settings.Current.WindowSize.Width + previewWidth;
                var height = scene == "popup-search" ? Math.Max(360, view.DesiredHeight) : showPreview ? Math.Max(420, view.DesiredHeight) : view.DesiredHeight;
                PDPicture.Save(view, file, width, height, scale);
                view.End();
            }
            catch (Exception error)
            {
                failures++;
                Console.WriteLine($"{scene}: {error.GetType().Name}");
            }
            finally { PDLook.Use(dark); }
        }
        return failures;
    }

    private static bool HasContrastGround(bool dark)
    {
        var ground = ((SolidColorBrush)Application.Current.FindResource(PDColor.Window)).Color;
        if (dark) return ground == Colors.Black;
        var ink = ((SolidColorBrush)Application.Current.FindResource(PDColor.Ink)).Color;
        return ground.R + ground.G + ground.B > ink.R + ink.G + ink.B;
    }

    private static void Complete(Task task)
    {
        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            var dispatcher = Dispatcher.CurrentDispatcher;
            task.GetAwaiter().OnCompleted(() => dispatcher.BeginInvoke(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
        task.GetAwaiter().GetResult();
    }
}
