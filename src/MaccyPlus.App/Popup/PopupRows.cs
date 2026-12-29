using System.Buffers.Binary;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Effects;
using ShapePath = System.Windows.Shapes.Path;
using System.Windows.Threading;
using MaccyPlus.App.Platform;
using MaccyPlus.Core;
using PadinaDesign;

namespace MaccyPlus.App.Popup;

internal sealed partial class PopupView
{
    private readonly Dictionary<(ClipContent Content, int Pixels), Task<ClipPicture?>> pictures = [];
    private ItemModifiers shownModifiers;

    internal bool Dragging { get; private set; }

    internal void ShowModifiers(ItemModifiers modifiers)
    {
        if (shownModifiers == modifiers) return;
        shownModifiers = modifiers;
        list.PaintVisible();
        if (footerRows.TryGetValue(footerIds[0], out var clear))
        {
            var all = ShowsClearAll(modifiers);
            clear.Title.Text = all ? "Clear all" : "Clear";
            clear.Key.Text = KeyText(all ? "Ctrl+Alt+Shift+Backspace" : "Ctrl+Alt+Backspace");
            AutomationProperties.SetName(clear.Button, clear.Title.Text);
        }
    }

    private async Task<IReadOnlyList<ActionEngine.ResolvedAction>> Actions(Clip clip)
    {
        try { return await model.Actions(clip); }
        catch (OperationCanceledException) { return []; }
        catch (Exception error)
        {
            model.Log.Error($"Could not load clip actions ({error.GetType().Name}).");
            return [];
        }
    }

    private Task<ClipPicture?> Picture(ClipContent content, int pixels)
    {
        var key = (content, pixels);
        if (pictures.TryGetValue(key, out var result)) return result;
        if (pictures.Count >= 96) pictures.Remove(pictures.Keys.First());
        return pictures[key] = picture ? Task.FromResult(Decode(content, pixels)) : Task.Run(() => Decode(content, pixels));
    }

    private sealed record ClipPicture(BitmapSource Source, int Width, int Height);

    private static ClipPicture? Decode(ClipContent content, int pixels)
    {
        try
        {
            if (content.Data() is not { Length: >= 24 } bytes ||
                !bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return null;
            var width = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16, 4));
            var height = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20, 4));
            if (width < 1 || height < 1) return null;
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = stream;
            image.CacheOption = BitmapCacheOption.OnLoad;
            if (width >= height) image.DecodePixelWidth = Math.Min(width, pixels);
            else image.DecodePixelHeight = Math.Min(height, pixels);
            image.EndInit();
            image.Freeze();
            return new(image, width, height);
        }
        catch (Exception e) when (e is IOException or NotSupportedException or ArgumentException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static TextBlock Words(string text, PDFont font, IEnumerable<ClipMatchRange> matches,
        HighlightMatch kind, string ink = PDColor.Ink, bool wrap = false)
    {
        var words = PD.Said(text, font, ink, wrap);
        HighlightWords(words, text, matches.OrderBy(r => r.Start), kind);
        return words;
    }

    internal static void HighlightWords(TextBlock words, string text, IEnumerable<ClipMatchRange> matches, HighlightMatch kind)
    {
        var end = 0;
        foreach (var range in matches)
        {
            var start = Math.Max(end, range.Start);
            var finish = Math.Min(text.Length, range.Start + range.Length);
            if (start >= finish) continue;
            if (end == 0) words.Inlines.Clear();
            if (start > end) words.Inlines.Add(new Run(text[end..start]));
            var hit = new Run(text[start..finish]);
            switch (kind)
            {
                case HighlightMatch.Bold: hit.FontWeight = FontWeights.Bold; break;
                case HighlightMatch.Italic: hit.FontStyle = FontStyles.Italic; break;
                case HighlightMatch.Underline: hit.TextDecorations = TextDecorations.Underline; break;
                case HighlightMatch.Color:
                    hit.SetResourceReference(TextElement.BackgroundProperty, PDColor.AccentPale);
                    hit.SetResourceReference(TextElement.ForegroundProperty, PDColor.Ink);
                    break;
            }
            words.Inlines.Add(hit);
            end = finish;
        }
        if (end > 0 && end < text.Length) words.Inlines.Add(new Run(text[end..]));
    }

    private static Brush? Swatch(string text)
    {
        if (!text.StartsWith('#')) return null;
        var hex = text.AsSpan(1);
        if (hex.Length == 3)
            hex = string.Concat(hex[0], hex[0], hex[1], hex[1], hex[2], hex[2]);
        if (hex.Length != 6 || !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb)) return null;
        return new SolidColorBrush(System.Windows.Media.Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
    }

    private static string Title(Clip clip) => clip.Title.Length > 0 ? clip.Title :
        clip.Content(ClipFormat.Image) is not null ? "Image" : "Untitled clip";

    private static string AppName(Clip clip) => Path.GetFileNameWithoutExtension(clip.SourceApp ?? clip.SourcePath) ?? "";

    private static string RowName(Clip clip, int? count) => string.Join(", ", new[]
    {
        Title(clip), clip.Label, AppName(clip), clip.IsPinned ? "Pinned" : null,
        count switch { null => null, 1 => "1 action", _ => $"{count} actions" },
    }.Where(part => !string.IsNullOrEmpty(part)));

    private static string KeyText(string? key) => Hotkey.TryParse(key, out var hotkey) ? hotkey.Text : "";
    private static string ActionKey(int index) => index < 9 ? new Hotkey(HotkeySpec.Control | HotkeySpec.Alt, (uint)('1' + index)).Text : "";
    private static string ActionName(ActionEngine.ResolvedAction action, int index) =>
        index == 0 ? $"{action.Descriptor.Name}  •  default" : action.Descriptor.Name;

    private static Button LineButton(string label, FrameworkElement title, FrameworkElement key, Action action, double height = RowHeight, bool inset = true)
    {
        var chrome = new FrameworkElementFactory(typeof(Border));
        chrome.SetValue(CornerRadiusProperty, new CornerRadius(PDRadius.Field));
        chrome.SetBinding(BackgroundProperty, new System.Windows.Data.Binding(nameof(Control.Background))
        {
            RelativeSource = new(System.Windows.Data.RelativeSourceMode.TemplatedParent)
        });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
        chrome.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = chrome };
        var focus = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension(PDColor.Accent)));
        focus.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        chrome.SetBinding(BorderBrushProperty, new System.Windows.Data.Binding(nameof(Control.BorderBrush))
        {
            RelativeSource = new(System.Windows.Data.RelativeSourceMode.TemplatedParent)
        });
        chrome.SetBinding(BorderThicknessProperty, new System.Windows.Data.Binding(nameof(Control.BorderThickness))
        {
            RelativeSource = new(System.Windows.Data.RelativeSourceMode.TemplatedParent)
        });
        template.Triggers.Add(focus);
        var columns = new Grid();
        columns.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        columns.Children.Add(title);
        columns.Children.Add(key.Margin(6, 0, 0));
        Grid.SetColumn(key, 1);
        var button = new Button
        {
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Template = template, Height = height,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = inset ? columns.Margin(5, 0, 9) : columns,
        }.Named(label);
        button.Click += (_, _) => action();
        return button;
    }

    private ClipRow? Hit(object source) => source is DependencyObject element
        ? ItemsControl.ContainerFromElement(list, element) as ClipRow : null;

    private static bool OverButton(object source)
    {
        for (var node = source as DependencyObject; node is not null; node = node is Visual v
            ? VisualTreeHelper.GetParent(v) : (node as FrameworkContentElement)?.Parent)
        {
            if (node is ButtonBase) return true;
            if (node is ClipRow) return false;
        }
        return false;
    }

    private void PressRow(object sender, MouseButtonEventArgs e)
    {
        if (OverButton(e.OriginalSource) || Hit(e.OriginalSource)?.Entry is not { } row) return;
        pressed = row;
        pressAt = e.GetPosition(list);
        FocusSearch();
        e.Handled = true;
    }

    private async void ReleaseRow(object sender, MouseButtonEventArgs e)
    {
        var wasPressed = pressed;
        pressed = null;
        pressAt = null;
        if (wasPressed is null || Hit(e.OriginalSource)?.Entry is not { } row || wasPressed.Id != row.Id) return;
        e.Handled = true;
        var held = PopupWindow.HeldModifiers;
        if (row.Stack is not null)
        {
            var toggle = state.Lead == row.Id || !WantsPreview;
            Select(row.Id);
            if (toggle) TogglePreview();
        }
        else if (row.Clip is { } clip)
        {
            if (held == ItemModifiers.Shift)
            {
                if (state.Lead is not { } current || !rows.Any(r => r.Id == current && r.Clip is not null))
                    state.Select(row.Id);
                else
                    state.Select(row.Id, add: current != row.Id);
                PaintSelection();
                return;
            }
            Select(row.Id, scroll: false);
            await Pick([clip], held);
        }
    }

    private void ContextRow(object sender, MouseButtonEventArgs e)
    {
        if (Hit(e.OriginalSource) is not { Entry: { } row } host) return;
        e.Handled = true;
        Select(row.Id, scroll: false);
        ShowMenu(host, row);
    }

    private bool PointerMoved()
    {
        if (picture || !DesktopNative.GetCursorPos(out var mouse)) return false;
        var current = new Point(mouse.X, mouse.Y);
        var moved = pointer is { } previous && previous != current;
        pointer = current;
        return moved;
    }

    internal void RememberPointer()
    {
        if (DesktopNative.GetCursorPos(out var mouse)) pointer = new Point(mouse.X, mouse.Y);
    }

    private void MoveOverRows(object sender, MouseEventArgs e)
    {
        if (!PointerMoved() || MenuOpen) return;
        var at = e.GetPosition(list);
        if (pressed?.Clip is { IsPinned: true } pin && e.LeftButton == MouseButtonState.Pressed && pressAt is { } start &&
            (Math.Abs(at.X - start.X) >= SystemParameters.MinimumHorizontalDragDistance ||
             Math.Abs(at.Y - start.Y) >= SystemParameters.MinimumVerticalDragDistance))
        {
            pressed = null;
            Dragging = true;
            try { DragDrop.DoDragDrop(list, new DataObject(PinDrag, pin.Id.ToString()), DragDropEffects.Move); }
            finally { Dragging = false; }
        }
        else if (e.LeftButton == MouseButtonState.Released && state.Selected.Count <= 1 &&
            Hit(e.OriginalSource)?.Entry is { } row)
            Select(row.Id, scroll: false);
    }

    private void DragPinOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(PinDrag) && Hit(e.OriginalSource)?.Entry?.Clip?.IsPinned == true
            ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private async void DropPin(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(PinDrag) is not string value || !Guid.TryParse(value, out var id) ||
            Hit(e.OriginalSource)?.Entry?.Clip is not { IsPinned: true } target) return;
        e.Handled = true;
        while (model.History.WritesPending) await model.History.WaitForWrites();
        var pins = model.History.Items.Where(clip => clip.IsPinned).ToList();
        if (model.History.MovePin(id, pins.IndexOf(target))) Select(id);
    }

    private async void ShowMenu(FrameworkElement target, Entry row)
    {
        var version = revision;
        var actions = row.Clip is { } clip ? await Actions(clip) : [];
        if (!active || version != revision || !target.IsLoaded || state.Lead != row.Id ||
            !picture && Window.GetWindow(this)?.IsActive != true) return;
        if (menu is not null) menu.IsOpen = false;
        var entries = new List<PDMenuEntry?>();
        if (row.Clip is { } item)
        {
            entries.AddRange(actions.Select((action, index) => new PDMenuEntry(ActionName(action, index),
                () => model.Run(action, item), ActionKey(index), Bolt)));
            if (entries.Count > 0) entries.Add(null);
            entries.AddRange([
                new("Edit Clip…", () => model.EditItem(item), KeyText("Ctrl+Shift+E"), PDGlyph.Edit),
                new(item.IsPinned ? "Unpin" : "Pin", async () => await model.History.TogglePinsAsync([item.Id]), KeyText(Settings.PinShortcut), Pin),
                new("Delete", async () => await DeleteClips([item.Id]), KeyText(Settings.DeleteShortcut), PDGlyph.Delete),
            ]);
        }
        else entries.AddRange([new("Show Paste Stack", TogglePreview), new("End Paste Stack", model.EndStack)]);
        var opened = PDMenu.Make(entries);
        menu = opened;
        opened.PlacementTarget = target;
        opened.Placement = target.IsMouseOver ? PlacementMode.MousePoint : PlacementMode.Bottom;
        opened.Closed += (_, _) =>
        {
            if (!ReferenceEquals(menu, opened)) return;
            menu = null;
            if (active && Window.GetWindow(this) is { IsActive: true }) FocusSearch();
            MenuClosed?.Invoke();
        };
        opened.IsOpen = true;
    }

    private sealed class ClipList : ListBox
    {
        private readonly PopupView view;
        private readonly HashSet<ClipRow> visible = [];

        public ClipList(PopupView view)
        {
            this.view = view;
            Background = Brushes.Transparent;
            BorderThickness = new Thickness(0);
            Padding = new Thickness(0);
            SelectionMode = SelectionMode.Extended;
            IsTabStop = false;
            SetValue(ScrollViewer.CanContentScrollProperty, true);
            SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            VirtualizingPanel.SetIsVirtualizing(this, true);
            VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);
            VirtualizingPanel.SetScrollUnit(this, ScrollUnit.Pixel);
            VirtualizingPanel.SetCacheLength(this, new VirtualizationCacheLength(0));
            var panel = new FrameworkElementFactory(typeof(VirtualizingStackPanel));
            ItemsPanel = new ItemsPanelTemplate(panel);
            var items = new FrameworkElementFactory(typeof(ItemsPresenter));
            var scroll = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ScrollViewer");
            scroll.SetValue(ScrollViewer.CanContentScrollProperty, true);
            scroll.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            scroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            scroll.AppendChild(items);
            Template = new ControlTemplate(typeof(ListBox)) { VisualTree = scroll };
        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            if (GetTemplateChild("PART_ScrollViewer") is ScrollViewer scroll) ClearOfBar(scroll, ScrollGutter + 5);
        }

        protected override DependencyObject GetContainerForItemOverride() => new ClipRow(view);

        protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
        {
            base.PrepareContainerForItemOverride(element, item);
            if (element is not ClipRow row || item is not Entry entry) return;
            visible.Add(row);
            row.Bind(entry);
        }

        protected override void ClearContainerForItemOverride(DependencyObject element, object item)
        {
            if (element is ClipRow row)
            {
                visible.Remove(row);
                row.Unbind();
            }
            base.ClearContainerForItemOverride(element, item);
        }

        internal void PaintVisible()
        {
            foreach (var row in visible) row.Paint();
        }
    }

    private sealed class ClipRow : ListBoxItem
    {
        // Holding Alt or Shift shows longer shortcuts.
        private static double ShortcutWidth(ItemModifiers held) => (held & (ItemModifiers.Alt | ItemModifiers.Shift | ItemModifiers.Win)) == 0 ? 50 : 80;
        private static readonly ControlTemplate Plain = new(typeof(ListBoxItem))
        {
            VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)),
        };

        private readonly PopupView view;
        private Border? face, label;
        private PopupTitleText? title;
        private TextBlock? shortcut, badge, labelText, count;
        private ShapePath? bolt;
        private PDButton? action;
        private Image? image, icon;
        private int binding;
        public Entry? Entry { get; private set; }

        public ClipRow(PopupView view)
        {
            this.view = view;
            Template = Plain;
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            IsTabStop = false;
        }

        public void Unbind()
        {
            binding++;
            Entry = null;
            Content = null;
        }

        public void Bind(Entry entry)
        {
            var version = ++binding;
            Entry = entry;
            var settings = view.Settings;
            var clip = entry.Clip ?? entry.Stack?.Current;
            if (clip is null) return;
            var result = entry.Result;
            var isStack = entry.Stack is not null;
            var hasImage = result is not null && clip.Content(ClipFormat.Image) is not null;
            title = new(Title(clip), result?.Ranges.Where(r => r.Field == SearchField.Title) ?? [], settings.HighlightMatch);
            shortcut = PD.Text("", PDFont.Caption, PDColor.SecondaryInk);
            shortcut.Width = ShortcutWidth(ItemModifiers.None);
            shortcut.TextAlignment = TextAlignment.Right;
            badge = PD.Text("", PDFont.SmallStrong);
            badge.Visibility = Visibility.Collapsed;
            bolt = PopupGlyph.FilledBolt();
            count = PD.Text("", PDFont.Meta, PDColor.SecondaryInk);
            action = new PDButton("", () =>
            {
                view.Select(entry.Id, scroll: false);
                view.ShowMenu(this, entry);
            }, "Actions for this clip", PDButtonKind.Plain)
            {
                Content = PD.H(4, bolt, count), Height = RowHeight, Padding = new Thickness(3, 0, 4, 0),
                Visibility = Visibility.Collapsed,
            }.Named("Actions for this clip");
            label = null;
            labelText = null;
            if (clip.Label is { Length: > 0 } value)
            {
                labelText = Words(value, PDFont.SmallStrong with { Size = 10 }, result?.Ranges.Where(r => r.Field == SearchField.Label) ?? [],
                    settings.HighlightMatch, PDColor.Accent);
                label = PD.Box(labelText, PDColor.AccentPale, 8, 5, 0);
                label.Height = 16;
                label.VerticalAlignment = VerticalAlignment.Center;
                label.Margin = new Thickness(0, 0, 5, 0);
            }
            icon = new Image { Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center }.Smooth();
            var appIcon = settings.ShowApplicationIcons && view.picture ? SampleIcon(clip.SourceApp) : icon;
            var iconSlot = settings.ShowApplicationIcons
                ? new Border { Width = 14, Child = appIcon }.Margin(0, 0, 5)
                : new Border { Width = 5 }; // as on the Mac: a title without an icon starts a little further in
            UIElement? swatch = settings.ShowHexColorSwatch && Swatch(clip.Title) is { } color
                ? new Border { Background = color, Width = 12, Height = 12, VerticalAlignment = VerticalAlignment.Center }.Margin(0, 0, 5)
                : null;
            image = new Image
            {
                Height = hasImage ? settings.ImageMaxHeight : 0, MaxWidth = 340, Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            }.Smooth();
            var pictureBody = new Grid { ClipToBounds = true };
            pictureBody.Children.Add(title);
            if (hasImage) pictureBody.Children.Add(image);
            var right = entry.Stack is { } stack ? view.StackCount(stack.Items.Count) :
                PD.Fill(shortcut, left: action, right: badge.Margin(3, 0, 0));
            var main = new RowContent(label, swatch, pictureBody);
            face = new Border
            {
                Height = isStack ? RowHeight : view.RowExtent(entry) - (entry.Separator ? DividerHeight : 0),
                CornerRadius = new CornerRadius(PDRadius.Field), Padding = new Thickness(5, 0, 12, 0),
                Child = PD.Fill(main, left: iconSlot, right: right),
            };
            var cell = PD.V(0);
            if (entry.Separator) cell.Children.Add(new Border
            {
                Height = DividerHeight, Child = PD.Hairline().Margin(6, 0, 6),
            });
            if (isStack)
            {
                var deck = new Grid { Height = StackHeight };
                for (var i = Math.Min(2, entry.Stack!.Items.Count - 1); i > 0; i--)
                {
                    var card = PD.Box(null, PDColor.Soft, PDRadius.Field);
                    card.Height = RowHeight;
                    card.VerticalAlignment = VerticalAlignment.Top;
                    card.Margin = new Thickness(i * 5, i * 5, i * 5, 0);
                    deck.Children.Add(card);
                }
                face.VerticalAlignment = VerticalAlignment.Top;
                if (view.highContrast)
                    foreach (var card in deck.Children.OfType<Border>()) Outline(card, PDColor.ControlEdge, true);
                else
                {
                    foreach (var card in deck.Children.OfType<Border>()) card.Effect = StackShadow;
                    face.Effect = StackShadow;
                }
                deck.Children.Add(face);
                cell.Children.Add(deck);
            }
            else cell.Children.Add(face);
            Content = cell;
            ToolTip = clip.Note;
            AutomationProperties.SetName(this, isStack ? $"Paste stack, {entry.Stack!.Items.Count} clips, {Title(clip)}" : RowName(clip, null));
            Paint();

            if (view.picture) _ = Load();
            else _ = Dispatcher.InvokeAsync(() => _ = Load(), DispatcherPriority.ContextIdle);

            async Task Load()
            {
                if (version != binding || !view.active || !view.picture && !IsLoaded) return;
                if (hasImage && clip.Content(ClipFormat.Image) is { } png)
                    _ = ShowImage(png);
                if (settings.ShowApplicationIcons && !view.picture && clip.SourcePath is { } path)
                    _ = ShowIcon(path);
                if (isStack) return;
                var actions = await view.Actions(clip);
                if (version != binding || !view.active) return;
                AutomationProperties.SetName(this, RowName(clip, actions.Count));
                if (actions.Count == 0) return;
                count!.Text = actions.Count.ToString(CultureInfo.InvariantCulture);
                AutomationProperties.SetName(action!, actions.Count == 1 ? "1 matching action" : $"{actions.Count} matching actions");
                action!.Visibility = Visibility.Visible;
            }

            async Task ShowImage(ClipContent png)
            {
                var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
                var bitmap = await view.Picture(png, (int)Math.Ceiling(340 * Math.Max(scale, 1)));
                if (bitmap is null || version != binding || !view.active) return;
                image!.Source = bitmap.Source;
                title!.Visibility = Visibility.Collapsed;
            }

            async Task ShowIcon(string path)
            {
                var bitmap = await Task.Run(() => view.model.Apps.Icon(path));
                if (bitmap is null || version != binding || !view.active) return;
                icon!.Source = bitmap;
            }
        }

        public void Paint()
        {
            if (Entry is not { } row || face is null) return;
            var on = view.state.Selected.Contains(row.Id);
            var ink = on ? PDColor.OnAccent : PDColor.Ink;
            var quiet = on ? PDColor.OnAccent : PDColor.SecondaryInk;
            if (on) face.Color(BackgroundProperty, PDColor.Accent);
            else if (row.Stack is not null) face.Color(BackgroundProperty, PDColor.Soft);
            else face.Background = Brushes.Transparent;
            title!.Words.Color(TextBlock.ForegroundProperty, ink);
            shortcut!.Color(TextBlock.ForegroundProperty, quiet);
            badge!.Color(TextBlock.ForegroundProperty, ink);
            bolt!.Color(ShapePath.FillProperty, quiet);
            count!.Color(TextBlock.ForegroundProperty, ink);
            if (label is not null)
            {
                label.Color(BackgroundProperty, on ? PDColor.OnAccent : PDColor.AccentPale);
                labelText!.Color(TextBlock.ForegroundProperty, PDColor.Accent);
                Outline(label, PDColor.ControlEdge, view.highContrast);
            }
            var held = view.shownModifiers;
            var options = KeyShortcut.ForKey(row.Shortcut, view.Settings);
            var hint = options.FirstOrDefault(key => key.IsVisible(options, held));
            shortcut!.Width = ShortcutWidth(held);
            shortcut.Text = hint.Key is { } keyText && Hotkey.TryParse(keyText, out var key)
                ? new Hotkey(key.Modifiers | PopupState.NativeModifiers(hint.Modifiers), key.VirtualKey).Text : "";
            var multi = on && view.state.Selected.Count > 1;
            var number = multi ? view.state.Selected.TakeWhile(id => id != row.Id).Count() : 0;
            badge!.Text = multi ? $"{number + 1}" : "";
            badge.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private static readonly DropShadowEffect StackShadow = MakeStackShadow();

    private static DropShadowEffect MakeStackShadow()
    {
        var shadow = new DropShadowEffect { BlurRadius = 3, ShadowDepth = 1, Direction = 270, Opacity = .18 };
        shadow.Freeze();
        return shadow;
    }

    private FrameworkElement StackCount(int count)
    {
        var text = PD.Text(count.ToString(CultureInfo.InvariantCulture), PDFont.SmallStrong with { Size = 11 });
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.Padding = new Thickness(0);
        var badge = new Border
        {
            MinWidth = 16, Height = 18, CornerRadius = new CornerRadius(9),
            VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(3, 0, 3, 0), Child = text,
        };
        if (highContrast)
        {
            badge.Color(BackgroundProperty, PDColor.Ink);
            text.Color(TextBlock.ForegroundProperty, PDColor.Window);
        }
        else
        {
            badge.Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x53, 0x5D, 0x7E));
            text.Foreground = Brushes.White;
        }
        return badge;
    }

    private sealed class RowContent : DockPanel
    {
        private readonly Border? label;

        internal RowContent(Border? label, UIElement? swatch, UIElement content)
        {
            this.label = label;
            if (label is not null) Children.Add(label);
            if (swatch is not null) Children.Add(swatch);
            Children.Add(content);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            if (label is not null) label.MaxWidth = Math.Min(112, availableSize.Width * .44);
            return base.MeasureOverride(availableSize);
        }
    }

    private static FrameworkElement SampleIcon(string? app, int size = 14)
    {
        var (glyph, role) = app?.ToLowerInvariant() switch
        {
            "msedge.exe" => (PDGlyph.Globe, PDRole.News),
            "windowsterminal.exe" => (PDGlyph.Keyboard, PDRole.Quiet),
            "outlook.exe" => (PDGlyph.Send, PDRole.News),
            "mspaint.exe" => (PDGlyph.Picture, PDRole.Turn),
            "ms-teams.exe" => (PDGlyph.Chat, PDRole.Ready),
            _ => (PDGlyph.File, PDRole.Waiting),
        };
        var icon = PD.Box(PD.Icon(glyph, 9, PDColor.RoleInk(role)), PDColor.RolePill(role), 3);
        icon.Width = icon.Height = size;
        icon.VerticalAlignment = VerticalAlignment.Center;
        return icon;
    }
}
