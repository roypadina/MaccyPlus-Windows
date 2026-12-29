namespace MaccyPlus.Core;

public readonly record struct PopupExpansion(DesktopRect Bounds, double PreviewWidth, bool PreviewLeft)
{
    public DesktopRect History => new(Bounds.X + (PreviewLeft ? PreviewWidth : 0),
        Bounds.Y, Bounds.Width - PreviewWidth, Bounds.Height);
}

public static class PopupLayout
{
    /// <summary>Fits the side pane into the work area, keeping history in place when the side has room.</summary>
    public static PopupExpansion Expand(DesktopRect history, DesktopRect work, double preferredWidth,
        double minimumHistory = 0, double minimumPreview = 0)
    {
        if (preferredWidth <= 0) return new(history, 0, false);
        var right = Math.Max(0, work.Right - history.Right);
        var left = Math.Max(0, history.X - work.X);
        var onLeft = preferredWidth > right && left > right;
        var beside = onLeft ? left : right;
        var width = Math.Min(preferredWidth, beside);
        var main = history.Width;
        if (width < minimumPreview)
        {
            width = Math.Min(preferredWidth, Math.Min(minimumPreview, Math.Max(beside, work.Width - Math.Min(main, minimumHistory))));
            main = Math.Min(main, work.Width - width);
        }
        var x = history.X - (onLeft ? width : 0);
        x = Math.Clamp(x, work.X, Math.Max(work.X, work.Right - main - width));
        return new(new(x, history.Y, main + width, history.Height), width, onLeft);
    }
}
