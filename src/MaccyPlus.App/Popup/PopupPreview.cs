using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MaccyPlus.Core;
using PadinaDesign;

namespace MaccyPlus.App.Popup;

internal sealed partial class PopupView
{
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
        var content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        }.Named("Clip preview");
        var facts = PD.V(1);
        var actions = PD.V(0);
        var details = new ScrollViewer
        {
            Content = PD.V(0, facts, actions),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        }.Named("Clip details and actions");
        column.SizeChanged += (_, _) => details.MaxHeight = Math.Max(0, column.ActualHeight * .53);
        var footer = PD.Fill(details, top: PD.Hairline().Margin(0, 4, 0, 11));
        column.Children.Add(PD.Fill(content, top: tools, bottom: footer).Margin(15, 3, 16, 15));
        if (!picture) column.Children.Add(Grip(isPreview: true));
        preview.Child = column;
        if (preview.Visibility != Visibility.Visible) animatePreview = true;

        if (lead.Stack is { } stack)
        {
            tools.Children.Add(PDButton.OnlyIcon(PDGlyph.Close, "End paste stack", model.EndStack));
            var queue = PD.V(4, PD.Text("Paste Stack", PDFont.BodyStrong).Heading(2));
            var toPaste = stack.Items;
            for (var index = 0; index < toPaste.Count; index++)
                queue.Children.Add(PD.Said($"{index + 1}. {Title(toPaste[index])}", PDFont.Meta, wrap: true));
            content.Content = queue;
            footer.Visibility = Visibility.Collapsed;
            return;
        }
        if (lead.Clip is not { } clip) return;

        var pinButton = PDButton.OnlyIcon(Pin, clip.IsPinned ? "Unpin clip" : "Pin clip", TogglePins);
        var selection = SelectedClips();
        pinButton.IsEnabled = selection.All(c => c.IsPinned == clip.IsPinned);
        var editButton = PDButton.OnlyIcon(PDGlyph.Edit, "Edit clip", () => model.EditItem(clip));
        editButton.IsEnabled = selection.Length == 1;
        tools.Children.Add(pinButton);
        tools.Children.Add(editButton);
        tools.Children.Add(PDButton.OnlyIcon(PDGlyph.Delete, "Delete selected clips", DeleteSelection));

        var result = lead.Result!;
        if (clip.Label is { } label)
            facts.Children.Add(PD.Fill(Words(label, PDFont.SmallStrong,
                result.Ranges.Where(r => r.Field == SearchField.Label), Settings.HighlightMatch, wrap: true),
                left: PD.Text("Label", PDFont.Small, PDColor.SecondaryInk).Margin(0, 0, 4)));
        if (clip.Note is { } note)
            facts.Children.Add(Words(note, PDFont.Small, result.Ranges.Where(r => r.Field == SearchField.Note),
                Settings.HighlightMatch, wrap: true).Margin(0, 0, 0, 4));
        if (AppName(clip) is { Length: > 0 } app)
            facts.Children.Add(Fact("Application", app));
        facts.Children.Add(Fact("First copy time", CopyTime(clip.FirstCopiedAt)));
        facts.Children.Add(Fact("Last copy time", CopyTime(clip.LastCopiedAt)));
        facts.Children.Add(Fact("Number of copies", clip.Copies.ToString(System.Globalization.CultureInfo.CurrentCulture)));
        content.Content = PD.Said(Title(clip), PDFont.Meta, wrap: true);
        _ = LoadContent();
        _ = LoadActions();

        async Task LoadContent()
        {
            if (clip.Content(ClipFormat.Image) is { } png)
            {
                var bitmap = await Picture(png, 960);
                if (!IsCurrent()) return;
                if (bitmap is not null)
                {
                    content.Content = new Image
                    {
                        Source = bitmap.Source, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
                        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
                    }.Smooth().Named("Clipboard image");
                    var index = Math.Max(0, facts.Children.Count - 3);
                    facts.Children.Insert(index, Fact("Dimensions", $"{bitmap.Width}×{bitmap.Height}"));
                    facts.Children.Insert(index + 1, Fact("Size", $"{Math.Max(1, png.Length / 1024)} KB"));
                    return;
                }
                content.Content = PD.Text("The stored image is unavailable.", PDFont.Meta, PDColor.SecondaryInk, wrap: true);
                return;
            }

            var contents = clip.Contents;
            var title = clip.Title;
            var text = picture ? ClipText.PlainText(contents, title) : await Task.Run(() => ClipText.PlainText(contents, title));
            if (!IsCurrent()) return;
            var length = Math.Min(text.Length, 10_000);
            if (length > 0 && length < text.Length && char.IsHighSurrogate(text[length - 1])) length--;
            content.Content = PD.Said(length == text.Length ? text : text[..length] + "…", PDFont.Meta, wrap: true);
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
                    PD.Fill(PD.Text(name, PDFont.Meta), left: PD.Icon(Bolt, 12, PDColor.Accent).Margin(0, 0, 6)),
                    PD.Text(ActionKey(i), PDFont.Small, PDColor.SecondaryInk), () => model.Run(action, clip), 21);
                actions.Children.Add(button);
            }
        }

        bool IsCurrent() => active && version == previewRevision;
    }

    private static TextBlock Fact(string name, string value) => PD.Said($"{name}: {value}", PDFont.Small, PDColor.SecondaryInk, wrap: true);

    private static string CopyTime(DateTimeOffset time) => time == default ? "Unknown" : time.ToLocalTime().ToString("g");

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
        if (confirmation is not null || Child is not Grid surface) return;
        var suppress = new CheckBox { Content = "Do not ask again", Margin = new Thickness(0, 5, 0, 8) };
        var title = all ? "Clear all history?" : "Clear unpinned clips?";
        var yes = new PDButton("Clear", Confirm, "Clear clipboard history", PDButtonKind.Danger);
        var no = new PDButton("Cancel", CancelClear, "Keep clipboard history");
        var buttons = PD.H(8, no, yes);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        var box = PD.Box(PD.V(8, PD.Text(title, PDFont.Headline, wrap: true).Heading(2),
            PD.Text("You can’t undo this action.", PDFont.Body, wrap: true), suppress, buttons),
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
        confirm = async () =>
        {
            if (suppress.IsChecked == true) model.Settings.Update(settings => settings with { SuppressClearAlert = true });
            CancelClear();
            await model.Clear(all);
        };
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
        if (confirm is { } action) await action();
    }
}
