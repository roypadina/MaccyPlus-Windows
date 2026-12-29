using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using PadinaDesign;

namespace MaccyPlus.App.Popup;

internal static class PopupGlyph
{
    private static readonly Geometry Bolt = Parse("M5,0 H10 L6.5,4.6 H10 L2,13 L4,7.2 H0 Z");
    private static readonly Geometry Sidebar = Parse("M1,2 H15 A1,1 0 0 1 16,3 V13 A1,1 0 0 1 15,14 H1 A1,1 0 0 1 0,13 V3 A1,1 0 0 1 1,2 Z M5,2 V14 M1.7,5 H3.3 M1.7,7.5 H3.3");
    private static readonly Geometry Clear = Parse("F0 M7,0 A7,7 0 1 1 7,14 A7,7 0 1 1 7,0 Z M4,5 L5,4 7,6 9,4 10,5 8,7 10,9 9,10 7,8 5,10 4,9 6,7 Z");
    private static readonly Geometry Unpin = Parse("F0 M4,1 H11 L9.5,3.2 V6.5 L10.4,7.8 Z M3,4 L7.7,8.8 V14 H6.3 V9 H2.5 L4.5,6.5 V5.6 Z M1,2 L2,1 13,12 12,13 Z");
    private static readonly Geometry Edit = Parse("M9.5,2 H2 V14 H12 V8 M4,5 H7 M4,8 H6 M7,10 L8,7 13,2 15,4 10,9 Z");
    private static readonly Geometry Scan = Parse("M5,1 H2 V4 M11,1 H14 V4 M14,10 V13 H11 M5,13 H2 V10 M5,4.4 H11 M5,7 H11 M5,9.6 H9");

    internal static Path FilledBolt() => Draw(Bolt, 9, 13, filled: true);
    internal static Path SidebarIcon() => Draw(Sidebar, 15, 11);
    internal static Path ClearIcon() => Draw(Clear, 13, 13, filled: true);
    internal static Path UnpinIcon() => Draw(Unpin, 13, 13, filled: true);
    internal static Path EditIcon() => Draw(Edit, 14, 14);
    internal static Path ScanIcon() => Draw(Scan, 13, 13);

    private static Path Draw(Geometry data, double width, double height, bool filled = false) => new Path
    {
        Data = data, Width = width, Height = height, Stretch = Stretch.Fill,
        StrokeThickness = 1.15, StrokeLineJoin = PenLineJoin.Round,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
    }.Color(filled ? Shape.FillProperty : Shape.StrokeProperty, PDColor.SecondaryInk);

    private static Geometry Parse(string data)
    {
        var geometry = Geometry.Parse(data);
        geometry.Freeze();
        return geometry;
    }
}
