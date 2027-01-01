using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MaccyPlus.App.Platform;
using MaccyPlus.Core;
using PadinaDesign;

namespace MaccyPlus.App.Popup;

internal sealed partial class PopupView : Border
{
    internal const string Bolt = "\uE945", Pin = "\uE718";
    internal const double RowHeight = 24;
    private const double HeaderHeight = 32, FooterHeight = 152, DividerHeight = 12, StackHeight = 36;
    private const double ScrollGutter = 12;
    private const string PinDrag = "MaccyPlus.HistoryPin";
    private readonly AppModel model;
    private readonly bool picture;
    private readonly Grid split = new();
    private readonly Border gradient = new() { Height = 45, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
    private readonly Grid history = new();
    private readonly Border header = new() { ClipToBounds = true };
    private readonly ScrollViewer banner;
    private readonly Grid body = new();
    private readonly ScrollViewer footer;
    private readonly Border preview = new() { Visibility = Visibility.Collapsed };
    private readonly DispatcherTimer autoPreview = new(DispatcherPriority.Background);
    private readonly ClipList list;
    private readonly TextBlock empty = PD.Text("No matching clips", PDFont.Meta, PDColor.SecondaryInk);
    private readonly PDSearch search;
    private readonly TextBox query;
    private readonly TextBlock name = PD.Text("MaccyPlus", PDFont.Meta with { Weight = FontWeights.Medium }, PDColor.SecondaryInk).Margin(11, 0, 9);
    private readonly PDButton previewButton;
    private readonly Dictionary<Guid, (Button Button, TextBlock Title, TextBlock Key)> footerRows = [];
    private readonly Guid[] footerIds = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToArray();
    private readonly PopupState state = new();
    private Point? pointer, pressAt;
    private Entry? pressed;
    private Entry[] rows = [];
    private AppSettings Settings => model.Settings.Current;
    private int revision;
    private bool active, settingSelection, previewWanted, previewSuppressed;
    private bool highContrast = PDLook.HighContrast;
    private Guid? previewFor;
    private string? recordingBanner;
    private bool settingsBroken, deleting;
    private ContextMenu? menu;

    internal event Action? LayoutChanged;
    internal event Action? MenuClosed;
    internal event Action? DismissRequested;
    internal event Action? MoveRequested;
    internal event Action<Thumb, bool>? ResizeRequested;

    internal PopupView(AppModel model, bool picture = false)
    {
        this.model = model;
        this.picture = picture;
        banner = Scroller();
        footer = Scroller();

        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(PDRadius.Group);
        this.Color(BorderBrushProperty, PDColor.Stroke);
        this.Color(BackgroundProperty, PDColor.Window);
        UseLayoutRounding = true;
        SizeChanged += (_, _) => Clip = new RectangleGeometry(new Rect(RenderSize), PDRadius.Group, PDRadius.Group);
        var surface = new Grid();
        surface.Children.Add(gradient);
        surface.Children.Add(split);
        Child = surface;
        split.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new() { Width = new GridLength(0) });
        split.Children.Add(history);
        split.Children.Add(preview);
        Grid.SetColumn(preview, 1);

        search = new PDSearch("Search history", SearchChanged, "type to search…") { Height = 24 };
        query = search.Children.OfType<TextBox>().Single();
        query.MinHeight = 0;
        query.VerticalContentAlignment = VerticalAlignment.Center;
        query.BorderThickness = new Thickness(0);
        query.FontSize = PDFont.Meta.Size;
        query.Color(TextBox.CaretBrushProperty, PDColor.Accent);
        query.TextChanged += (_, _) => SearchPadding();
        SearchPadding();
        query.Color(Control.BackgroundProperty, PDColor.Window);
        if (search.Children.OfType<TextBlock>().FirstOrDefault() is { } glass)
            glass.Margin = new Thickness(5, 0, 0, 0);
        var clear = search.Children.OfType<PDButton>().Single();
        clear.Width = clear.Height = 22;
        clear.Content = PopupGlyph.ClearIcon();
        name.Width = 68;
        previewButton = ToolbarButton(PopupGlyph.SidebarIcon(), "Show or hide preview", TogglePreview);
        previewButton.Width = 28;
        if (picture) PictureCaret();
        header.Child = PD.Fill(search, left: name, right: previewButton).Margin(4, 4, 8, 4);
        name.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) MoveRequested?.Invoke();
        };
        header.Background = Brushes.Transparent;
        header.MouseLeftButtonDown += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, header)) MoveRequested?.Invoke();
        };

        list = new ClipList(this).Named("Clipboard history");
        list.SelectionChanged += OnListSelection;
        list.PreviewMouseLeftButtonDown += PressRow;
        list.PreviewMouseLeftButtonUp += ReleaseRow;
        list.PreviewMouseRightButtonUp += ContextRow;
        list.PreviewMouseMove += MoveOverRows;
        list.DragOver += DragPinOver;
        list.Drop += DropPin;
        list.AllowDrop = true;
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.IsHitTestVisible = false;
        AutomationProperties.SetLiveSetting(empty, AutomationLiveSetting.Polite);
        body.Children.Add(list);
        body.Children.Add(empty);

        history.Children.Add(new HistoryPanel(header, banner, body, footer).Margin(4, 0, 4, 4));
        if (!picture) history.Children.Add(Grip(isPreview: false));
        autoPreview.Tick += (_, _) =>
        {
            autoPreview.Stop();
            if (active && !previewSuppressed && Settings.OpenPreviewAutomatically && CanPreview)
            {
                previewWanted = true;
                RenderPreview();
                LayoutChanged?.Invoke();
            }
        };
        Loaded += (_, _) =>
        {
            PDLook.Changed += ThemeChanged;
            ThemeChanged();
        };
        Unloaded += (_, _) => PDLook.Changed -= ThemeChanged;
        PreviewTextInput += (_, e) =>
        {
            if (query.IsKeyboardFocused || MenuOpen || e.Text.Length == 0 || e.Text.All(char.IsControl)) return;
            FocusSearch();
            query.SelectedText = e.Text;
            query.CaretIndex = query.SelectionStart + query.SelectionLength;
            e.Handled = true;
        };
    }

    private void SearchPadding()
    {
        var end = query.Text.Length == 0 ? 5 : 24;
        query.Padding = query.FlowDirection == FlowDirection.LeftToRight
            ? new Thickness(24, 0, end, 0) : new Thickness(end, 0, 24, 0);
    }

    internal bool MenuOpen => menu?.IsOpen == true;
    internal PopupCycle Cycle => state.Cycle;
    internal bool WantsPreview => previewWanted && CanPreview;
    private Entry? Lead => rows.FirstOrDefault(r => r.Id == state.Lead);
    private bool CanPreview => Lead is not null;

    internal double NaturalHeight(double width)
    {
        var bannerHeight = 0d;
        if (banner.Content is FrameworkElement message)
        {
            message.Measure(new Size(Math.Max(0, width - 10), double.PositiveInfinity));
            bannerHeight = message.DesiredSize.Height;
        }
        return 6 + (HeaderVisible ? HeaderHeight : 0) + bannerHeight +
            (Settings.ShowFooter ? FooterHeight : 0) + Math.Max(48, rows.Sum(RowExtent));
    }

    internal double DesiredHeight => Math.Min(Settings.WindowSize.Height, NaturalHeight(Settings.WindowSize.Width));

    internal void Begin(bool fromShortcut, ItemModifiers held)
    {
        active = true;
        previewWanted = previewSuppressed = false;
        state.Open(fromShortcut, held);
        Refresh(reset: true);
    }

    internal void End()
    {
        active = false;
        CancelClear();
        revision++;
        autoPreview.Stop();
        if (menu is not null) menu.IsOpen = false;
        pressed = null;
        pressAt = pointer = null;
        previewWanted = false;
        previewFor = null;
        state.Open(false, ItemModifiers.None);
        ClearPreview();
    }

    internal void FocusSearch() => search.Focus();

    internal void Refresh(bool reset = false)
    {
        if (!active) return;
        if (menu is not null) menu.IsOpen = false;
        revision++;
        var result = ClipSearch.Search(state.Search, model.History.Items, Settings.SearchMode);
        var pins = result.Where(r => r.Clip.IsPinned);
        var unpinned = result.Where(r => !r.Clip.IsPinned);
        var ordered = Settings.PinTo == PinTo.Top ? pins.Concat(unpinned) : unpinned.Concat(pins);
        var next = new List<Entry>();
        if (model.Stack is { Current: not null } stack) next.Add(new(stack.Id, Stack: stack));
        var digit = 0;
        bool? priorPin = null;
        foreach (var hit in ordered)
        {
            var clip = hit.Clip;
            var shortcut = clip.IsPinned ? clip.Pin ?? "" : ++digit < 10 ? digit.ToString(CultureInfo.InvariantCulture) : "";
            var separator = priorPin != clip.IsPinned && next.Count > 0;
            next.Add(new(clip.Id, hit, Shortcut: shortcut, Separator: separator));
            priorPin = clip.IsPinned;
        }
        rows = [.. next];
        var first = state.Search.Length == 0
            ? rows.FirstOrDefault(r => r.Clip is { IsPinned: false }) ?? rows.FirstOrDefault(r => r.Clip is not null)
            : rows.FirstOrDefault(r => r.Clip is not null);

        settingSelection = true;
        try
        {
            list.ItemsSource = rows;
            state.SetRows([.. rows.Select(r => r.Id), .. (Settings.ShowFooter ? footerIds : [])],
                first?.Id ?? rows.FirstOrDefault()?.Id, reset, selectFirst: false,
                deletionCandidate: deleting ? id => rows.Any(row => row.Id == id && row.Clip is not null) : null);
        }
        finally { settingSelection = false; }

        empty.Visibility = result.Count == 0 && model.Stack is null ? Visibility.Visible : Visibility.Collapsed;
        empty.Text = state.Search.Length == 0 ? "No clips yet" : "No matching clips";
        UpdateHeader();
        UpdateBanner();
        if (footer.Content is null) BuildFooter();
        else ShowUpdateEntry();
        footer.Visibility = Settings.ShowFooter ? Visibility.Visible : Visibility.Collapsed;
        PaintSelection(scroll: reset || deleting || first?.Id == state.Lead, refreshPreview: true);
        LayoutChanged?.Invoke();
    }

    private bool HeaderVisible => Settings.ShowSearch &&
        (Settings.SearchVisibility == SearchVisibility.Always || state.Search.Length > 0);

    private void SearchChanged(string value)
    {
        state.Search = value;
        Refresh(reset: true);
    }

    private void UpdateHeader()
    {
        header.Height = HeaderVisible ? HeaderHeight : 0;
        gradient.Visibility = HeaderVisible ? Visibility.Visible : Visibility.Collapsed;
        name.Visibility = Settings.ShowTitle ? Visibility.Visible : Visibility.Collapsed;
        previewButton.IsEnabled = CanPreview;
    }

    private void UpdateBanner()
    {
        if (recordingBanner == model.NotRecording && settingsBroken == model.Settings.Broken) return;
        recordingBanner = model.NotRecording;
        settingsBroken = model.Settings.Broken;
        banner.Content = recordingBanner is null ? null : new PDBanner(recordingBanner,
            role: settingsBroken ? PDRole.Fix : PDRole.Waiting,
            action: settingsBroken ? new PDButton("Repair Settings", AskRepairSettings, "Repair Settings", small: true) :
                model.Settings.PausedForSession ? null :
                new PDButton("Resume", () => model.SetPaused(false), "Turn on recording", small: true)).Margin(0, 2, 0, 2);
    }

    private void ThemeChanged()
    {
        var changed = highContrast != PDLook.HighContrast;
        highContrast = PDLook.HighContrast;
        name.Opacity = highContrast ? 1 : .82;
        query.BorderThickness = new Thickness(highContrast ? 1 : 0);
        query.Color(Control.BorderBrushProperty, PDColor.ControlEdge);
        this.Color(BorderBrushProperty, highContrast ? PDColor.Ink : PDColor.Stroke);
        if (changed) Refresh();
        if (highContrast)
        {
            gradient.Background = null;
            return;
        }
        if (TryFindResource(PDColor.HeroTop) is SolidColorBrush top &&
            TryFindResource(PDColor.HeroBottom) is SolidColorBrush middle &&
            TryFindResource(PDColor.Window) is SolidColorBrush bottom)
            gradient.Background = new LinearGradientBrush(new GradientStopCollection
            {
                new(top.Color, 0), new(middle.Color, .48), new(bottom.Color, 1)
            }, 90);
    }

    private void BuildFooter()
    {
        var lines = PD.V(0, PD.Hairline().Margin(6, 2, 6, 5));
        var update = model.Kit.UpdateEntry();
        string[] titles = ["Clear", "Settings…", update.Title, "MaccyPlus Guide", "About", "Quit"];
        string[] keys = ["Ctrl+Alt+Backspace", "Ctrl+,", update.Key, "", "", "Ctrl+Q"];
        for (var i = 0; i < footerIds.Length; i++)
        {
            var id = footerIds[i];
            var title = PD.Text(titles[i], PDFont.Meta);
            var key = PD.Text(KeyText(keys[i]), PDFont.Caption, PDColor.SecondaryInk);
            key.TextAlignment = TextAlignment.Right;
            var button = LineButton(titles[i], title, key, () => InvokeFooter(id, PopupWindow.HeldModifiers));
            button.MouseMove += (_, _) =>
            {
                if (PointerMoved() && state.Selected.Count <= 1) Select(id, scroll: false);
            };
            footerRows[id] = (button, title, key);
            lines.Children.Add(button);
        }
        footer.Content = new GroupBox
        {
            Content = lines,
            Template = new ControlTemplate(typeof(GroupBox)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) },
        }.Named("History commands");
    }

    // The footer is built once, and a version can be found, skipped or withdrawn later.
    private void ShowUpdateEntry()
    {
        var (button, title, _) = footerRows[footerIds[2]];
        title.Text = model.Kit.UpdateEntry().Title;
        button.Named(title.Text);
    }

    private static bool ShowsClearAll(ItemModifiers modifiers) =>
        (modifiers & (ItemModifiers.Shift | ItemModifiers.Win)) == ItemModifiers.Shift;

    private void InvokeFooter(Guid id, ItemModifiers modifiers)
    {
        switch (Array.IndexOf(footerIds, id))
        {
            case 0: Clear(ShowsClearAll(modifiers)); break;
            case 1: model.ShowSettings(); break;
            case 2: DismissRequested?.Invoke(); model.Kit.UpdateEntry().Run?.Invoke(); break;
            case 3: DismissRequested?.Invoke(); model.Kit.Guide.ShowTour(); break;
            case 4: model.ShowAbout(); break;
            case 5: model.QuitByUser(); break;
        }
    }

    private double RowExtent(Entry entry) => (entry.Stack is not null ? StackHeight :
        entry.Clip?.Content(ClipFormat.Image) is not null ? Math.Max(RowHeight, Settings.ImageMaxHeight + 8) : RowHeight)
        + (entry.Separator ? DividerHeight : 0);

    private void PaintSelection(bool scroll = false, bool refreshPreview = false)
    {
        settingSelection = true;
        try
        {
            foreach (var item in list.SelectedItems.OfType<Entry>().ToArray())
                if (!state.Selected.Contains(item.Id)) list.SelectedItems.Remove(item);
            foreach (var item in rows)
                if (state.Selected.Contains(item.Id) && !list.SelectedItems.Contains(item)) list.SelectedItems.Add(item);
        }
        finally { settingSelection = false; }

        foreach (var (id, row) in footerRows)
        {
            var on = id == state.Lead;
            row.Button.Color(Control.BackgroundProperty, on ? PDColor.Accent : PDColor.Window);
            row.Title.Color(TextBlock.ForegroundProperty, on ? PDColor.OnAccent : PDColor.Ink);
            row.Title.Margin = new Thickness(Settings.ShowApplicationIcons ? 0 : 5, 0, 0, 0); // in line with the titles above
            row.Key.Color(TextBlock.ForegroundProperty, on ? PDColor.OnAccent : PDColor.SecondaryInk);
        }
        list.PaintVisible();
        previewButton.IsEnabled = CanPreview;
        if (scroll)
        {
            if (Lead is { } current) list.ScrollIntoView(current);
            else if (state.Lead is { } id && footerRows.TryGetValue(id, out var row)) row.Button.BringIntoView();
        }
        if (refreshPreview || previewFor != state.Lead)
        {
            RenderPreview();
            StartAutoPreview();
            if (previewWanted && !refreshPreview) LayoutChanged?.Invoke();
        }
    }

    private void Select(Guid id, bool add = false, bool scroll = true)
    {
        if (state.Lead == id && !add && state.Selected.Count == 1) return;
        state.Select(id, add);
        PaintSelection(scroll);
    }

    private void OnListSelection(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, list) || settingSelection) return;
        state.Select(null);
        foreach (var row in list.SelectedItems.OfType<Entry>()) state.Select(row.Id, add: true);
        PaintSelection();
    }

    internal void PressShortcut(ItemModifiers held) => Execute(new(state.ShortcutPressed(held)), ItemModifiers.None, wrapping: true);
    internal void ReleaseShortcut(ItemModifiers held) => Execute(new(state.Release(held)), ItemModifiers.None);

    private IEnumerable<(Clip Clip, string Key)> RowShortcuts() => rows.Where(r => r.Clip is not null && r.Shortcut.Length > 0)
        .Select(r => (r.Clip!, r.Shortcut));

    internal bool TryPickShortcut(uint key, ItemModifiers modifiers)
    {
        var command = state.Key(key, modifiers, Settings, RowShortcuts());
        if (command.Clip is null) return false;
        Execute(command, modifiers);
        return true;
    }

    internal bool Key(uint key, ItemModifiers modifiers)
    {
        if ((key == 0x5D && modifiers == ItemModifiers.None || key == 0x79 && modifiers == ItemModifiers.Shift) &&
            Lead is { } row && list.ItemContainerGenerator.ContainerFromItem(row) is ClipRow host)
        {
            ShowMenu(host, row);
            return true;
        }
        var command = state.Key(key, modifiers, Settings, RowShortcuts());
        if (command.Command == PopupCommand.None) return false;
        Execute(command, modifiers);
        return true;
    }

    private async void Execute(PopupKey input, ItemModifiers modifiers, bool wrapping = false)
    {
        switch (input.Command)
        {
            case PopupCommand.None: return;
            case PopupCommand.Close: DismissRequested?.Invoke(); return;
            case PopupCommand.Pick:
                if (input.Clip is { } direct) await Pick([direct], modifiers);
                else if (Lead?.Stack is not null) TogglePreview();
                else if (Lead?.Clip is not null) await Pick(SelectedClips(), modifiers);
                else if (state.Lead is { } footerId) InvokeFooter(footerId, modifiers);
                return;
            case PopupCommand.Clear: Clear(false); return;
            case PopupCommand.ClearAll: Clear(true); return;
            case PopupCommand.Settings: model.ShowSettings(); return;
            case PopupCommand.Quit: model.QuitByUser(); return;
            case PopupCommand.Pin: TogglePins(); return;
            case PopupCommand.Delete: DeleteSelection(); return;
            case PopupCommand.Edit: if (Lead?.Clip is { } edit) model.EditItem(edit); return;
            case PopupCommand.Preview: TogglePreview(); return;
            case PopupCommand.ClearSearch: query.Clear(); return;
            case PopupCommand.EraseCharacter: EraseSearch(word: false); return;
            case PopupCommand.EraseWord: EraseSearch(word: true); return;
            case PopupCommand.RunAction:
                if (Lead?.Clip is { } selected)
                {
                    var version = revision;
                    var actions = await Actions(selected);
                    if (active && revision == version && state.Lead == selected.Id && input.ActionIndex < actions.Count)
                        model.Run(actions[input.ActionIndex], selected);
                }
                return;
            default:
                state.Move(input.Command, wrapping, id => rows.Any(row => row.Id == id && row.Clip is not null));
                PaintSelection(scroll: true);
                return;
        }
    }

    private void EraseSearch(bool word)
    {
        FocusSearch();
        if (query.SelectionLength == 0 && query.CaretIndex > 0)
        {
            var end = query.CaretIndex;
            var elements = StringInfo.ParseCombiningCharacters(query.Text[..end]);
            var index = elements.Length - 1;
            if (word)
            {
                while (index > 0 && char.IsWhiteSpace(query.Text[elements[index]])) index--;
                while (index > 0 && !char.IsWhiteSpace(query.Text[elements[index - 1]])) index--;
            }
            query.Select(elements[index], end - elements[index]);
        }
        query.SelectedText = "";
    }

    private Clip[] SelectedClips() => state.Selected.Select(id => rows.FirstOrDefault(row => row.Id == id)?.Clip)
        .OfType<Clip>().ToArray();

    private async Task Pick(IReadOnlyList<Clip> clips, ItemModifiers modifiers)
    {
        if (ItemActions.Resolve(modifiers, Settings) == ItemAction.Unknown) return;
        if (clips.Count == 0) return;
        var pick = clips.Count > 1 ? model.StartStack(clips, modifiers) : model.Pick(clips[0], modifiers);
        state.Search = "";
        search.Value = "";
        await pick;
    }

    private async void TogglePins()
    {
        await model.History.WaitForWrites();
        if (!active) return;
        var clips = SelectedClips();
        if (clips.Length == 0 || clips.Any(c => c.IsPinned != clips[0].IsPinned)) return;
        await model.History.TogglePinsAsync(clips.Select(c => c.Id));
    }

    private async void DeleteSelection()
    {
        if (Lead?.Stack is not null) model.EndStack();
        else await DeleteClips(SelectedClips().Select(c => c.Id));
    }

    private async Task DeleteClips(IEnumerable<Guid> ids)
    {
        if (deleting) return;
        deleting = true;
        try { await model.History.DeleteAsync(ids); }
        finally { deleting = false; }
    }

    private void StartAutoPreview()
    {
        autoPreview.Stop();
        if (picture || !active || previewWanted || previewSuppressed || !Settings.OpenPreviewAutomatically || !CanPreview) return;
        autoPreview.Interval = TimeSpan.FromMilliseconds(Settings.PreviewDelay);
        autoPreview.Start();
    }

    internal void TogglePreview()
    {
        if (!previewWanted && !CanPreview) return;
        previewWanted = !previewWanted;
        previewSuppressed = !previewWanted;
        autoPreview.Stop();
        RenderPreview();
        LayoutChanged?.Invoke();
        FocusSearch();
    }

    internal void PreviewLayout(bool left, double width)
    {
        var show = WantsPreview && width > 0;
        preview.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumn(preview, show && left ? 0 : 1);
        Grid.SetColumn(history, show && left ? 1 : 0);
        if (preview.Tag is Border divider)
            divider.BorderThickness = left ? new Thickness(0, 0, 1, 0) : new Thickness(1, 0, 0, 0);
        if (show) SlidePreview(left);
        split.ColumnDefinitions[0].Width = show && left ? new GridLength(width) : new GridLength(1, GridUnitType.Star);
        split.ColumnDefinitions[1].Width = show ? left ? new GridLength(1, GridUnitType.Star) : new GridLength(width) : new GridLength(0);
    }

    private Thumb Grip(bool isPreview)
    {
        var shape = new FrameworkElementFactory(typeof(Grid));
        shape.SetValue(Panel.BackgroundProperty, Brushes.Transparent);
        var thumb = new Thumb
        {
            Width = 14, Height = 14, Cursor = Cursors.SizeNWSE, Focusable = false,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Template = new ControlTemplate(typeof(Thumb)) { VisualTree = shape },
        };
        thumb.Loaded += (_, _) => ResizeRequested?.Invoke(thumb, isPreview);
        return thumb.Named(isPreview ? "Resize preview" : "Resize history");
    }

    internal void PictureSelection(Guid id, bool showPreview = false)
    {
        Select(id);
        if (showPreview) TogglePreview();
    }

    internal void PictureSearch(string value)
    {
        search.Value = value;
        query.CaretIndex = value.Length;
        SearchChanged(value);
    }

    /// <summary>The kit's bar lies over the content. Padding moves the content away from it, only while there is a bar.</summary>
    private static ScrollViewer ClearOfBar(ScrollViewer scroll, double inset)
    {
        scroll.ScrollChanged += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, scroll)) return;
            var right = scroll.ComputedVerticalScrollBarVisibility == Visibility.Visible ? inset : 0;
            if (scroll.Padding.Right != right) scroll.Padding = new Thickness(0, 0, right, 0);
        };
        return scroll;
    }

    private static ScrollViewer Scroller() => ClearOfBar(new()
    {
        Focusable = false, ClipToBounds = true,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
    }, ScrollGutter);

    private static void Outline(Border box, string ink, bool show)
    {
        box.BorderThickness = new Thickness(show ? 1 : 0);
        if (show) box.Color(BorderBrushProperty, ink);
    }

    private void PictureCaret()
    {
        var caret = new Border { Width = 1.5, Height = 15 }.Color(BackgroundProperty, PDColor.Accent);
        search.Children.Add(new Canvas { IsHitTestVisible = false, Children = { caret } });
        query.CaretBrush = Brushes.Transparent;
        search.Loaded += (_, _) => FocusSearch();
        search.LayoutUpdated += (_, _) =>
        {
            if (search.ActualHeight == 0) return;
            var position = query.GetRectFromCharacterIndex(query.CaretIndex);
            Canvas.SetLeft(caret, position.IsEmpty ? query.Padding.Left : position.X);
            Canvas.SetTop(caret, position.IsEmpty ? (search.ActualHeight - caret.Height) / 2 : position.Y);
        };
    }

    // At small heights the banner and commands can scroll. Keep room for a history row.
    private sealed class HistoryPanel : Panel
    {
        private readonly FrameworkElement header, banner, body, footer;

        internal HistoryPanel(FrameworkElement header, FrameworkElement banner, FrameworkElement body, FrameworkElement footer)
        {
            (this.header, this.banner, this.body, this.footer) = (header, banner, body, footer);
            Children.Add(header);
            Children.Add(banner);
            Children.Add(body);
            Children.Add(footer);
        }

        protected override Size MeasureOverride(Size room)
        {
            header.Measure(room);
            var available = Math.Max(0, room.Height - header.DesiredSize.Height);
            banner.Measure(new Size(room.Width, Math.Max(0, available - 2 * RowHeight)));
            available = Math.Max(0, available - banner.DesiredSize.Height);
            footer.Measure(new Size(room.Width, Math.Max(0, available - RowHeight)));
            body.Measure(new Size(room.Width, Math.Max(0, available - footer.DesiredSize.Height)));
            return new Size(InternalChildren.Cast<UIElement>().Max(child => child.DesiredSize.Width),
                InternalChildren.Cast<UIElement>().Sum(child => child.DesiredSize.Height));
        }

        protected override Size ArrangeOverride(Size room)
        {
            var y = 0d;
            var bodyHeight = Math.Max(0, room.Height - header.DesiredSize.Height - banner.DesiredSize.Height - footer.DesiredSize.Height);
            foreach (UIElement child in InternalChildren)
            {
                var height = child == body ? bodyHeight : child.DesiredSize.Height;
                child.Arrange(new Rect(0, y, room.Width, height));
                y += height;
            }
            return room;
        }
    }

    private sealed record Entry(Guid Id, ClipSearchResult? Result = null, PasteStack? Stack = null, string Shortcut = "", bool Separator = false)
    {
        public Clip? Clip => Result?.Clip;
    }
}
