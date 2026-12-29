namespace MaccyPlus.Core;

public enum PopupAnchor { Cursor, TrayIcon, WindowCenter, ScreenCenter, LastPosition }

public readonly record struct DesktopPoint(double X, double Y);

public readonly record struct DesktopRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public DesktopPoint Center => new(X + Width / 2, Y + Height / 2);

    internal bool Contains(DesktopPoint point) => point.X >= X && point.X < Right && point.Y >= Y && point.Y < Bottom;

    internal double DistanceTo(DesktopPoint point)
    {
        var dx = point.X - Math.Clamp(point.X, X, Right);
        var dy = point.Y - Math.Clamp(point.Y, Y, Bottom);
        return dx * dx + dy * dy;
    }
}

public sealed record PopupScreen(DesktopRect Bounds, DesktopRect WorkArea, double ScaleX, double ScaleY);

public static class PopupPlace
{
    /// <summary>Desktop coordinates are physical pixels. The desired popup size is in device-independent units.</summary>
    public static DesktopRect Place(PopupAnchor anchor, double width, double height, IReadOnlyList<PopupScreen> screens,
        DesktopPoint cursor, DesktopRect? tray = null, DesktopRect? window = null, DesktopPoint? last = null)
    {
        if (screens.Count == 0) throw new ArgumentException("A screen is required.", nameof(screens));
        var point = anchor switch
        {
            PopupAnchor.TrayIcon => tray?.Center ?? cursor,
            PopupAnchor.WindowCenter or PopupAnchor.ScreenCenter => window?.Center ?? cursor,
            PopupAnchor.LastPosition => last ?? cursor,
            _ => cursor,
        };
        var screen = screens.FirstOrDefault(screen => screen.Bounds.Contains(point)) ??
            screens.MinBy(screen => screen.Bounds.DistanceTo(point))!;
        var area = screen.WorkArea;
        width = Math.Clamp(width * screen.ScaleX, 0, area.Width);
        height = Math.Clamp(height * screen.ScaleY, 0, area.Height);
        var origin = anchor switch
        {
            PopupAnchor.WindowCenter when window is not null => Centered(point),
            PopupAnchor.ScreenCenter => Centered(area.Center),
            PopupAnchor.TrayIcon when tray is { } icon => new DesktopPoint(icon.X,
                icon.Bottom + height <= area.Bottom ? icon.Bottom : icon.Y - height),
            _ => point,
        };
        return new(Math.Clamp(origin.X, area.X, area.Right - width),
            Math.Clamp(origin.Y, area.Y, area.Bottom - height), width, height);

        DesktopPoint Centered(DesktopPoint center) => new(center.X - width / 2, center.Y - height / 2);
    }
}
