using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MaccyPlus.App.Platform;
using MaccyPlus.Core;
using PadinaDesign;

namespace MaccyPlus.App.Popup;

internal sealed class PopupWindow : Window
{
    private readonly AppModel model;
    private readonly PopupView view;
    private readonly DispatcherTimer release = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
    private nint handle, front;
    private PopupAnchor anchor;
    private DesktopPoint? fixedOrigin;
    private (WindowPosition Position, int Screen) originSettings;
    private DesktopRect? tray, historyBounds;
    private bool opening, dismissing, moving, shortcutsSuspended;

    public PopupWindow(AppModel model)
    {
        this.model = model;
        Title = "Clipboard history";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        ShowActivated = true;
        UseLayoutRounding = true;
        FontFamily = PDFont.TextFamily;
        FontSize = PDFont.Meta.Size;
        view = new PopupView(model);
        Content = view;
        view.DismissRequested += Dismiss;
        view.LayoutChanged += Relayout;
        view.MoveRequested += MovePanel;
        view.ResizeRequested += HookResize;
        release.Tick += (_, _) => PollModifiers();

        Deactivated += (_, _) => CheckActivation();
        view.MenuClosed += CheckActivation;
        SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(this) is HwndSource source) source.AddHook(DisplayChanged);
        };
        Closed += (_, _) => StopListening();
        PreviewKeyDown += PressKey;
        PreviewKeyUp += (_, _) => view.ShowModifiers(HeldModifiers);
    }

    /// <summary>The modifiers that are held now, as clips use them.</summary>
    public static ItemModifiers HeldModifiers =>
        (DesktopNative.Down(0x11) ? ItemModifiers.Ctrl : 0) |
        (DesktopNative.Down(0x12) ? ItemModifiers.Alt : 0) |
        (DesktopNative.Down(0x10) ? ItemModifiers.Shift : 0) |
        (DesktopNative.Down(0x5B) || DesktopNative.Down(0x5C) ? ItemModifiers.Win : 0);

    /// <param name="front">The window that was in front, for "window centre"; 0: none.</param>
    /// <param name="byShortcut">Opened by the global shortcut, whose keys may still be held.</param>
    public void Open(PopupPosition place, nint front, bool byShortcut)
    {
        if (IsVisible || opening) return;
        this.front = front;
        anchor = place switch
        {
            PopupPosition.StatusItem => PopupAnchor.TrayIcon,
            PopupPosition.Window => PopupAnchor.WindowCenter,
            PopupPosition.Center => PopupAnchor.ScreenCenter,
            PopupPosition.LastPosition => PopupAnchor.LastPosition,
            _ => PopupAnchor.Cursor,
        };
        DesktopNative.GetCursorPos(out var point);
        tray = anchor == PopupAnchor.TrayIcon ? new DesktopRect(point.X, point.Y, 0, 0) : null;
        fixedOrigin = anchor == PopupAnchor.Cursor ? new DesktopPoint(point.X, point.Y) : null;
        originSettings = (model.Settings.Current.WindowPosition, model.Settings.Current.PopupScreen);
        historyBounds = null;
        opening = true;
        try
        {
            var held = HeldModifiers;
            view.Begin(byShortcut, held);
            view.ShowModifiers(held);
            view.RememberPointer();
            model.Changed += ModelChanged;
            model.SuspendShortcuts(true);
            shortcutsSuspended = true;
            handle = new WindowInteropHelper(this).EnsureHandle();
            SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x80); // WS_EX_TOOLWINDOW
            Position();
            Show();
            Position();
            Activate();
            SetForegroundWindow(handle);
            view.FocusSearch();
            if (view.Cycle != PopupCycle.Toggle) release.Start();
        }
        catch
        {
            StopListening();
            if (IsVisible) Hide();
            throw;
        }
        finally { opening = false; }
    }

    public void ShortcutPressed()
    {
        if (!IsVisible) return;
        view.PressShortcut(HeldModifiers);
        if (view.Cycle == PopupCycle.Toggle) release.Stop();
    }

    public void Dismiss()
    {
        if (dismissing || !IsVisible) return;
        dismissing = true;
        try
        {
            var restore = DesktopNative.GetForegroundWindow() == handle;
            StopListening();
            if (restore && front != 0 && front != handle && IsWindow(front))
                SetForegroundWindow(front);
            Hide();
            model.PopupClosed();
        }
        finally { dismissing = false; }
    }

    private void CheckActivation()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!IsActive && !view.MenuOpen && !view.Dragging) Dismiss();
        });
    }

    private void StopListening()
    {
        release.Stop();
        model.Changed -= ModelChanged;
        view.End();
        if (!shortcutsSuspended) return;
        shortcutsSuspended = false;
        if (!model.IsEnding) model.SuspendShortcuts(false);
    }

    private void ModelChanged()
    {
        var settings = model.Settings.Current;
        if (anchor == PopupAnchor.LastPosition && originSettings != (settings.WindowPosition, settings.PopupScreen))
        {
            fixedOrigin = null;
            originSettings = (settings.WindowPosition, settings.PopupScreen);
        }
        view.Refresh();
    }

    private nint DisplayChanged(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x007E && IsVisible) // WM_DISPLAYCHANGE
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                fixedOrigin = null;
                Relayout();
            });
        return 0;
    }

    private void PollModifiers()
    {
        if (!IsVisible)
        {
            release.Stop();
            return;
        }
        view.ReleaseShortcut(HeldModifiers);
        if (view.Cycle == PopupCycle.Toggle) release.Stop();
    }

    private void PressKey(object sender, KeyEventArgs e)
    {
        if (view.MenuOpen || view.Confirming && e.Key != Key.Escape) return;
        if (view.Confirming)
        {
            view.CancelClear();
            e.Handled = true;
            return;
        }
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.ImeProcessed or Key.DeadCharProcessed) return;
        var vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        var held = HeldModifiers;
        view.ShowModifiers(held);
        if (Hotkey.TryParse(model.Settings.Current.PopupShortcut, out var shortcut) && shortcut.VirtualKey == vk &&
            (shortcut.Modifiers == PopupState.NativeModifiers(held) ||
             view.Cycle == PopupCycle.Cycle && (shortcut.Modifiers & PopupState.NativeModifiers(held)) != 0))
        {
            e.Handled = true;
            if (!e.IsRepeat && !view.TryPickShortcut(vk, held)) ShortcutPressed();
        }
        else if (!(held == (ItemModifiers.Ctrl | ItemModifiers.Alt) && DesktopNative.Down(0xA5) &&
                   vk is >= 0x30 and <= 0x5A or >= 0xBA and <= 0xE2))
            e.Handled = view.Key(vk, held);
    }

    private void Relayout()
    {
        if (IsVisible && !opening && !dismissing && !moving) Position();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (IsVisible && !moving) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Relayout);
    }

    private void Position(double? resizeWidth = null, double? resizeHeight = null, double? resizePreview = null)
    {
        var settings = model.Settings.Current;
        var width = resizeWidth ?? settings.WindowSize.Width;
        var height = resizeHeight is { } cap ? Math.Min(cap, view.NaturalHeight(width)) : view.DesiredHeight;
        var screen = ChosenScreen(settings.PopupScreen);
        var centerOnScreen = fixedOrigin is null && anchor == PopupAnchor.ScreenCenter && screen is not null;
        var origin = fixedOrigin ?? (anchor == PopupAnchor.LastPosition
            ? SavedPosition(settings.WindowPosition, screen) : centerOnScreen ? screen : null);
        var mode = origin is null ? anchor : PopupAnchor.LastPosition;
        var beside = PopupDesktop.Place(mode, width, height, front, tray, origin);
        var desktop = WorkArea(beside.Center);
        var scale = ScaleAt(beside.Center);
        if (centerOnScreen)
            beside = beside with { X = desktop.Center.X - beside.Width / 2, Y = desktop.Center.Y - beside.Height / 2 };

        var previewWidth = view.WantsPreview ? (resizePreview ?? settings.PreviewWidth) * scale : 0;
        var expanded = PopupLayout.Expand(beside, desktop, previewWidth, minimumHistory: 200 * scale, minimumPreview: 160 * scale);
        historyBounds = expanded.History;
        view.PreviewLayout(expanded.PreviewLeft, expanded.PreviewWidth / scale);
        if (!IsVisible)
        {
            Width = expanded.Bounds.Width / scale;
            Height = expanded.Bounds.Height / scale;
        }
        PopupDesktop.Position(handle, expanded.Bounds);
    }

    private static DesktopPoint? ChosenScreen(int index)
    {
        if (index == 0) return null;
        var screens = System.Windows.Forms.Screen.AllScreens;
        if (index > screens.Length) return null;
        var bounds = screens[index - 1].WorkingArea;
        return new(bounds.Left + bounds.Width / 2d, bounds.Top + bounds.Height / 2d);
    }

    private static DesktopRect WorkArea(DesktopPoint point) =>
        PopupDesktop.Place(PopupAnchor.LastPosition, double.MaxValue, double.MaxValue, last: point);

    private static double ScaleAt(DesktopPoint point) =>
        Math.Max(1, PopupDesktop.Place(PopupAnchor.LastPosition, 100, 100, last: point).Width / 100);

    private static DesktopPoint SavedPosition(WindowPosition settings, DesktopPoint? screen)
    {
        if (screen is null)
        {
            DesktopNative.GetCursorPos(out var cursor);
            screen = new(cursor.X, cursor.Y);
        }
        var area = WorkArea(screen.Value);
        return new(area.X + Math.Min(settings.X * area.Width, area.Width - 1),
            area.Y + Math.Min((1 - settings.Y) * area.Height, area.Height - 1));
    }

    private void MovePanel()
    {
        if (!IsVisible || Mouse.LeftButton != MouseButtonState.Pressed) return;
        var before = historyBounds;
        var previewOnLeft = view.WantsPreview && DesktopNative.GetWindowRect(handle, out var oldWindow) &&
            before is { } main && oldWindow.Left < main.X - 1;
        moving = true;
        try { DragMove(); }
        catch (InvalidOperationException) { }
        finally { moving = false; }
        if (!IsVisible || !DesktopNative.GetWindowRect(handle, out var rect)) return;
        var x = previewOnLeft && before is { } old ? rect.Right - old.Width : rect.Left;
        var area = WorkArea(new((rect.Left + rect.Right) / 2d, (rect.Top + rect.Bottom) / 2d));
        fixedOrigin = new(x, rect.Top);
        var position = new WindowPosition(Math.Clamp((x - area.X) / area.Width, 0, 1),
            1 - Math.Clamp((rect.Top - area.Y) / area.Height, 0, 1));
        originSettings = (position, model.Settings.Current.PopupScreen);
        model.Settings.Update(s => s with { WindowPosition = position });
        Relayout();
    }

    private void HookResize(Thumb thumb, bool preview)
    {
        if (thumb.Tag is true) return;
        thumb.Tag = true;
        DesktopPoint start = default;
        WindowSize startSize = default, resized = default;
        double startPreview = 0, resizedPreview = 0;
        var left = false;
        thumb.DragStarted += (_, _) =>
        {
            if (historyBounds is not { } pane || !DesktopNative.GetCursorPos(out var cursor)) return;
            start = new(cursor.X, cursor.Y);
            var dpi = VisualTreeHelper.GetDpi(this);
            startSize = resized = new(pane.Width / dpi.DpiScaleX, ActualHeight);
            startPreview = resizedPreview = Math.Max(0, ActualWidth - startSize.Width);
            left = preview && cursor.X < pane.X;
            fixedOrigin = new(pane.X, pane.Y);
            moving = true;
        };
        thumb.DragDelta += (_, _) =>
        {
            if (!moving || !DesktopNative.GetCursorPos(out var cursor)) return;
            var dpi = VisualTreeHelper.GetDpi(this);
            var dx = (cursor.X - start.X) / dpi.DpiScaleX;
            var dy = (cursor.Y - start.Y) / dpi.DpiScaleY;
            if (preview)
            {
                resizedPreview = Math.Max(200, startPreview + (left ? -dx : dx));
                Position(resizePreview: resizedPreview);
            }
            else
            {
                resized = new(Math.Max(200, startSize.Width + dx), Math.Max(144, startSize.Height + dy));
                Position(resized.Width, resized.Height);
            }
        };
        thumb.DragCompleted += (_, e) =>
        {
            if (!moving) return;
            moving = false;
            if (!e.Canceled && IsVisible)
                model.Settings.Update(settings => preview
                    ? settings with { PreviewWidth = resizedPreview }
                    : settings with { WindowSize = resized });
            Relayout();
        };
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(nint window, int index, int value);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint window);
}
