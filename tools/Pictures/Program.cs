using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using MaccyPlus.App;
using PadinaDesign;

namespace Pictures;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var words = args.ToList();
        var scale = 2.0;
        if (words.IndexOf("--scale") is >= 0 and var option)
        {
            if (option + 1 >= words.Count ||
                !double.TryParse(words[option + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out scale) ||
                !double.IsFinite(scale) || scale <= 0)
            {
                Console.Error.WriteLine("Usage: Pictures <folder> [name …] [--scale 1.5]");
                return 1;
            }
            words.RemoveRange(option, 2);
        }

        var folder = words.FirstOrDefault() ?? "pictures";
        var only = words.Skip(1).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Directory.CreateDirectory(folder);
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        Theme.Start(new Application(), dark: false);
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var failures = 0;
        foreach (var dark in new[] { false, true })
        {
            PDLook.Use(dark);
            failures += PopupPictures.Save(folder, dark, only, scale);
            failures += SettingsPictures.Save(folder, dark, only, scale);
            failures += KitPictures.Save(folder, dark, only, scale);
        }
        return failures;
    }
}

// Replace these two stubs with the popup and Settings picture classes when those parts land.
internal static class PopupPictures
{
    public static int Save(string folder, bool dark, IReadOnlySet<string> only, double scale) => 0;
}

internal static class SettingsPictures
{
    public static int Save(string folder, bool dark, IReadOnlySet<string> only, double scale) => 0;
}
