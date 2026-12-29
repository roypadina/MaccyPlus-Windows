using System.Runtime.InteropServices;
using MaccyPlus.Core;

namespace MaccyPlus.App.Platform;

public static class PopupDesktop
{
    public static DesktopRect Place(PopupAnchor anchor, double width, double height, nint foreground = 0,
        DesktopRect? tray = null, DesktopPoint? last = null)
    {
        if (foreground == 0) foreground = DesktopNative.GetForegroundWindow();
        DesktopRect? window = DesktopNative.GetWindowRect(foreground, out var rect) ? Convert(rect) : null;
        var screens = new List<PopupScreen>();
        EnumDisplayMonitors(0, 0, (nint monitor, nint _, ref DesktopNative.Rect _, nint _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                var dpi = GetDpiForMonitor(monitor, 0, out var x, out var y);
                screens.Add(new(Convert(info.Monitor), Convert(info.Work), dpi == 0 ? x / 96d : 1, dpi == 0 ? y / 96d : 1));
            }
            return true;
        }, 0);
        DesktopNative.GetCursorPos(out var cursor);
        return PopupPlace.Place(anchor, width, height, screens, new(cursor.X, cursor.Y), tray, window, last);
    }

    public static DesktopRect? TrayIcon(nint window, uint id, Guid guid = default)
    {
        var icon = new NotifyIconIdentifier { Size = Marshal.SizeOf<NotifyIconIdentifier>(), Window = window, Id = id, Guid = guid };
        return Shell_NotifyIconGetRect(ref icon, out var rect) == 0 ? Convert(rect) : null;
    }

    public static bool Position(nint window, DesktopRect placement)
    {
        var left = (int)Math.Ceiling(placement.X);
        var top = (int)Math.Ceiling(placement.Y);
        var width = Math.Max(0, (int)Math.Floor(placement.Right) - left);
        var height = Math.Max(0, (int)Math.Floor(placement.Bottom) - top);
        return SetWindowPos(window, 0, left, top, width, height, 0x0014); // no activate or change of Z order
    }

    private static DesktopRect Convert(DesktopNative.Rect rect) => new(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public DesktopNative.Rect Monitor, Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NotifyIconIdentifier
    {
        public int Size;
        public nint Window;
        public uint Id;
        public Guid Guid;
    }

    private delegate bool MonitorCallback(nint monitor, nint dc, ref DesktopNative.Rect rect, nint state);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint state);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);
    [DllImport("shell32.dll")] private static extern int Shell_NotifyIconGetRect(ref NotifyIconIdentifier icon, out DesktopNative.Rect rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
}
