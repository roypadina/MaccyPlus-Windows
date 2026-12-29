using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MaccyPlus.App.Platform;
using MaccyPlus.Core;
using PadinaDesign;

namespace MaccyPlus.App.Popup;

internal sealed partial class PopupView
{
    private readonly ConditionalWeakTable<ClipContent, Task<string?>> imageText = new();
    private int previewRevision;
    private bool animatePreview;
    private Grid? confirmation;
    private Func<Task>? confirm;

    private void ClearPreview()
    {
        previewRevision++;
        preview.Child = null;
        preview.Tag = null;
    }

    private void RenderPreview()
    {
        var lead = Lead;
        previewFor = state.Lead;
        ClearPreview();
        if (!previewWanted || lead is null) return;

        var version = previewRevision;
        var column = new Grid();
        var inner = PD.Box(null, PDColor.Window, 0);
        inner.Background = Brushes.Transparent;
        inner.BorderThickness = new Thickness(1, 0, 0, 0);
        inner.Color(BorderBrushProperty, PDColor.Stroke);
        inner.Margin = new Thickness(0, 14, 0, 14);
        column.Children.Add(inner);
        preview.Tag = inner;

        var tools = PD.H(0);
        tools.HorizontalAlignment = HorizontalAlignment.Right;
        var content = Scroller().Named("Clip preview");
        var facts = PD.V(0);
        var actions = PD.V(0);
        var details = Scroller().Named("Clip details and actions");
        details.Content = PD.V(0, facts, actions);
        column.SizeChanged += (_, _) => details.MaxHeight = Math.Max(0, column.ActualHeight * .53);
        var footer = PD.Fill(details, top: PD.Hairline().Margin(0, 4, 0, 11));
        column.Children.Add(PD.Fill(content.Margin(0, 8, 0), top: tools, bottom: footer).Margin(15, 3, 16, 15));
        if (!picture) column.Children.Add(Grip(isPreview: true));
        preview.Child = column;
        if (preview.Visibility != Visibility.Visible) animatePreview = true;

        if (lead.Stack is { } stack)
        {
            tools.Children.Add(ToolbarButton(PDGlyph.Close, "End paste stack", model.EndStack));
            var queue = PD.V(4, PD.Text("Paste Stack", PDFont.BodyStrong).Heading(2));
            var toPaste = stack.Items;
            for (var index = 0; index < toPaste.Count; index++)
                queue.Children.Add(PD.Said($"{index + 1}. {Title(toPaste[index])}", PDFont.Meta, wrap: true));
            content.Content = queue;
            footer.Visibility = Visibility.Collapsed;
            return;
        }
        if (lead.Clip is not { } clip) return;

        var selection = SelectedClips();
        if (selection.Length == 1 && clip.Content(ClipFormat.Image) is { } imageContent)
        {
            string? recognized = null;
            var scan = ToolbarButton(PopupGlyph.ScanIcon(), "Copy text from image", CopyRecognizedText);
            scan.IsEnabled = false;
            tools.Children.Add(scan);
            if (!picture) _ = ReadImageText();

            async Task ReadImageText()
            {
                recognized = await imageText.GetValue(imageContent, static image => Task.Run(async () =>
                    image.Data() is { } png ? await ImageText.Recognize(png) : null));
                if (IsCurrent()) scan.IsEnabled = !string.IsNullOrWhiteSpace(recognized);
            }

            async void CopyRecognizedText()
            {
                if (!IsCurrent() || string.IsNullOrWhiteSpace(recognized)) return;
                var text = new Clip { Contents = [ClipContent.OfText(recognized)], KeepLocal = clip.KeepLocal };
                try { await ((IHistoryCommands)model).Copy(text, CancellationToken.None); }
                catch (ActionException) { /* The clipboard write reports its failure. */ }
            }
        }
        var pinButton = clip.IsPinned
            ? ToolbarButton(PopupGlyph.UnpinIcon(), "Unpin clip", TogglePins)
            : ToolbarButton(Pin, "Pin clip", TogglePins);
        pinButton.IsEnabled = selection.All(c => c.IsPinned == clip.IsPinned);
        var editButton = ToolbarButton(PopupGlyph.EditIcon(), "Edit clip", () => model.EditItem(clip));
        editButton.IsEnabled = selection.Length == 1;
        tools.Children.Add(pinButton);
        tools.Children.Add(editButton);
        tools.Children.Add(ToolbarButton(PDGlyph.Delete, "Delete selected clips", DeleteSelection));

        var result = lead.Result!;
        if (clip.Label is { } label)
            facts.Children.Add(PD.Fill(Words(label, PDFont.SmallStrong,
                result.Ranges.Where(r => r.Field == SearchField.Label), Settings.HighlightMatch, wrap: true),
                left: PD.Text("Label", PDFont.Small, PDColor.SecondaryInk).Margin(0, 0, 4)));
        if (clip.Note is { } note)
            facts.Children.Add(Words(note, PDFont.Small, result.Ranges.Where(r => r.Field == SearchField.Note),
                Settings.HighlightMatch, wrap: true).Margin(0, 0, 0, 4));
        if (AppName(clip) is { Length: > 0 } app)
        {
            var value = Detail(app);
            var icon = new Border { VerticalAlignment = VerticalAlignment.Center };
            var line = PD.Fill(value, left: PD.H(4, Detail("Application:"), icon)).Named("Source application");
            facts.Children.Add(line);
            if (picture)
            {
                value.Text = PictureAppName(clip.SourceApp) ?? app;
                icon.Child = SampleIcon(clip.SourceApp, 10).Margin(0, 0, 4);
            }
            else _ = LoadSource(clip.SourceApp, clip.SourcePath, value, icon);
        }
        facts.Children.Add(Fact("First copy time", CopyTime(clip.FirstCopiedAt)));
        facts.Children.Add(Fact("Last copy time", CopyTime(clip.LastCopiedAt)));
        facts.Children.Add(Fact("Number of copies", clip.Copies.ToString(System.Globalization.CultureInfo.CurrentCulture)));
        content.Content = PreviewText(Title(clip));
        _ = LoadContent();
        _ = LoadActions();

        async Task LoadSource(string? name, string? path, TextBlock value, Border icon)
        {
            try
            {
                var source = await Task.Run(() =>
                {
                    var installed = path is null && name is not null ? model.Apps.Resolve(name) : null;
                    var file = path ?? installed?.Path;
                    return (Name: file is not null ? model.Apps.DisplayName(file) : installed?.Name, Icon: model.Apps.Icon(file));
                });
                if (!IsCurrent()) return;
                if (!string.IsNullOrWhiteSpace(source.Name)) value.Text = source.Name;
                if (source.Icon is not null)
                    icon.Child = new Image { Source = source.Icon, Width = 10, Height = 10 }.Smooth().Margin(0, 0, 4);
            }
            catch (Exception e) when (e is not (OutOfMemoryException or StackOverflowException))
            {
                // A missing or inaccessible executable leaves the process name in place.
            }
        }

        async Task LoadContent()
        {
            if (clip.Content(ClipFormat.Image) is { } png)
            {
                var bitmap = await Picture(png, 960);
                if (!IsCurrent()) return;
                if (bitmap is not null)
                {
                    var image = new Image
                    {
                        Source = bitmap.Source, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
                        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
                    }.Smooth().Named("Clipboard image");
                    image.SizeChanged += (_, args) => image.Clip = new RectangleGeometry(new Rect(args.NewSize), 4, 4);
                    content.Content = image;
                    var index = Math.Max(0, facts.Children.Count - 3);
                    facts.Children.Insert(index, Fact("Dimensions", $"{bitmap.Width}×{bitmap.Height}"));
                    facts.Children.Insert(index + 1, Fact("Size", $"{Math.Max(1, png.Length / 1024)} KB"));
                    return;
                }
                content.Content = PreviewText("The stored image is unavailable.").Color(TextBlock.ForegroundProperty, PDColor.SecondaryInk);
                return;
            }

            var contents = clip.Contents;
            var title = clip.Title;
            var text = picture ? ClipText.PlainText(contents, title) : await Task.Run(() => ClipText.PlainText(contents, title));
            if (!IsCurrent()) return;
            var length = Math.Min(text.Length, 10_000);
            if (length > 0 && length < text.Length && char.IsHighSurrogate(text[length - 1])) length--;
            content.Content = PreviewText(length == text.Length ? text : text[..length] + "…");
        }

        async Task LoadActions()
        {
            if (!picture) await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            if (!IsCurrent()) return;
            var matching = await Actions(clip);
            if (!IsCurrent() || matching.Count == 0) return;
            actions.Children.Add(PD.Hairline().Margin(0, 7, 0, 5));
            actions.Children.Add(PD.Text("Actions", PDFont.BodyStrong).Heading(2));
            for (var i = 0; i < matching.Count; i++)
            {
                var action = matching[i];
                var name = ActionName(action, i);
                var button = LineButton(name,
                    PD.Fill(PD.Text(name, PDFont.Meta, wrap: true), left: PD.Icon(Bolt, 12, PDColor.Accent).Margin(0, 0, 6)),
                    PD.Text(ActionKey(i), PDFont.Small, PDColor.SecondaryInk), () => model.Run(action, clip), double.NaN, inset: false);
                button.MinHeight = 21;
                actions.Children.Add(button);
            }
        }

        bool IsCurrent() => active && version == previewRevision;
    }

    private static PDButton ToolbarButton(string glyph, string name, Action click)
    {
        var button = PDButton.OnlyIcon(glyph, name, click, size: 14);
        button.Width = button.Height = 24;
        return button;
    }

    private static PDButton ToolbarButton(FrameworkElement glyph, string name, Action click)
    {
        var button = ToolbarButton("", name, click);
        button.Content = glyph;
        return button;
    }

    private static TextBlock PreviewText(string text)
    {
        var words = PD.Said(text, PDFont.Meta, wrap: true);
        words.VerticalAlignment = VerticalAlignment.Top;
        return words;
    }

    private static TextBlock Detail(string text)
    {
        var words = PD.Said(text, PDFont.Small, PDColor.SecondaryInk, wrap: true);
        words.LineHeight = 15;
        words.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        return words;
    }

    private static TextBlock Fact(string name, string value) => Detail($"{name}: {value}");

    private static string CopyTime(DateTimeOffset time)
    {
        if (time == default) return "Unknown";
        var local = time.ToLocalTime();
        return $"{local.ToString("D", CultureInfo.CurrentCulture)} {local.ToString("t", CultureInfo.CurrentCulture)}";
    }

    private static string? PictureAppName(string? app) => app?.ToLowerInvariant() switch
    {
        "msedge.exe" => "Microsoft Edge",
        "windowsterminal.exe" => "Windows Terminal",
        "outlook.exe" => "Outlook",
        "mspaint.exe" => "Paint",
        "ms-teams.exe" => "Microsoft Teams",
        "notepad.exe" => "Notepad",
        _ => null,
    };

    private void SlidePreview(bool fromLeft)
    {
        if (!animatePreview) return;
        animatePreview = false;
        if (picture || !PDLook.Motion || preview.Child is not FrameworkElement pane) return;
        var slide = new TranslateTransform();
        pane.RenderTransform = slide;
        slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(fromLeft ? 28 : -28, 0, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
        pane.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
    }

    private async void Clear(bool all)
    {
        if (Settings.SuppressClearAlert)
        {
            await model.Clear(all);
            return;
        }
        var suppress = new CheckBox { Content = "Do not ask again", Margin = new Thickness(0, 5, 0, 8) };
        AskConfirmation(all ? "Clear all history?" : "Clear unpinned clips?", "You can’t undo this action.",
            "Clear", PDButtonKind.Danger, async () =>
            {
                if (suppress.IsChecked == true) model.Settings.Update(settings => settings with { SuppressClearAlert = true });
                await model.Clear(all);
            }, suppress);
    }

    private void AskRepairSettings() =>
        AskConfirmation("Repair Settings?",
            "MaccyPlus will keep the damaged settings files and restore the defaults. Review your ignore rules before resuming recording.",
            "Repair Settings", PDButtonKind.Filled, () =>
            {
                model.RepairSettings();
                return Task.CompletedTask;
            });

    private void AskConfirmation(string title, string message, string label, PDButtonKind kind, Func<Task> action, UIElement? option = null)
    {
        if (confirmation is not null || Child is not Grid surface) return;
        var yes = new PDButton(label, Confirm, label, kind);
        var no = new PDButton("Cancel", CancelClear, "Cancel");
        var buttons = PD.H(8, no, yes);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var words = PD.V(8, PD.Text(title, PDFont.Headline, wrap: true).Heading(2),
            PD.Text(message, PDFont.Body, wrap: true));
        if (option is not null) words.Children.Add(option);
        words.Children.Add(buttons);
        var box = PD.Box(words,
            PDColor.Window, PDRadius.Group, 16, 14, PDColor.Stroke);
        box.MaxWidth = 330;
        box.Margin = new Thickness(12);
        box.HorizontalAlignment = HorizontalAlignment.Center;
        box.VerticalAlignment = VerticalAlignment.Center;
        confirmation = new Grid
        {
            Background = PDLook.HighContrast ? (Brush)FindResource(PDColor.Window) : new SolidColorBrush(System.Windows.Media.Color.FromArgb(100, 0, 0, 0)),
            Children = { box },
        }.Named(title);
        KeyboardNavigation.SetTabNavigation(confirmation, KeyboardNavigationMode.Cycle);
        confirm = action;
        surface.Children.Add(confirmation);
        AutomationProperties.SetLiveSetting(confirmation, AutomationLiveSetting.Assertive);
        no.Focus();
    }

    internal bool Confirming => confirmation is not null;

    internal void CancelClear()
    {
        if (confirmation is null || Child is not Grid surface) return;
        surface.Children.Remove(confirmation);
        confirmation = null;
        confirm = null;
        if (active) FocusSearch();
    }

    private async void Confirm()
    {
        if (confirm is not { } action) return;
        CancelClear();
        await action();
    }
}
