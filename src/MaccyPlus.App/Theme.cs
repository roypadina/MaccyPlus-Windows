using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using PadinaDesign;

namespace MaccyPlus.App;

internal static class Theme
{
    /// <param name="dark">null: as Windows is. Set for pictures.</param>
    public static void Start(Application app, bool? dark = null) =>
        PDLook.Start(app, "MaccyPlus", new PDAccent(0x2F66A8, 0xA3CBF5), Picture(), dark);

    private static BitmapFrame Picture()
    {
        using var stream = Resource();
        return new IconBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.MaxBy(frame => frame.PixelWidth)!;
    }

    /// <summary>The tray icon at the size Windows asks for, pale while nothing is recorded.</summary>
    public static Icon Tray(bool off)
    {
        using var stream = Resource();
        using var icon = new Icon(stream, System.Windows.Forms.SystemInformation.SmallIconSize);
        if (!off) return (Icon)icon.Clone();
        using var picture = icon.ToBitmap();
        using var pale = new Bitmap(picture.Width, picture.Height);
        using (var g = Graphics.FromImage(pale))
        using (var look = new ImageAttributes())
        {
            look.SetColorMatrix(new() { Matrix33 = 0.4f });
            g.DrawImage(picture, new Rectangle(0, 0, pale.Width, pale.Height), 0, 0, picture.Width, picture.Height, GraphicsUnit.Pixel, look);
        }
        var handle = pale.GetHicon();
        try
        {
            using var made = Icon.FromHandle(handle);
            return (Icon)made.Clone();
        }
        finally { DestroyIcon(handle); }
    }

    private static Stream Resource() => typeof(Theme).Assembly.GetManifestResourceStream("MaccyPlus.ico")!;

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint handle);
}
