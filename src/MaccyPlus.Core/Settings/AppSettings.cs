using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace MaccyPlus.Core;

public enum SearchMode { Exact, Fuzzy, Regexp, Mixed }
public enum SortBy { LastCopiedAt, FirstCopiedAt, NumberOfCopies }
public enum PinTo { Top, Bottom }
public enum PopupPosition { Cursor, StatusItem, Window, Center, LastPosition }
public enum HighlightMatch { Bold, Color, Italic, Underline }
public enum SearchVisibility { Always, DuringSearch }
public enum SavedKind { Files, Images, Text }

public readonly record struct WindowSize(double Width, double Height);
public readonly record struct WindowPosition(double X, double Y);

public sealed record AppSettings
{
    public SearchMode SearchMode { get; init; } = SearchMode.Exact;
    public SortBy SortBy { get; init; } = SortBy.LastCopiedAt;
    public PinTo PinTo { get; init; } = PinTo.Top;
    public PopupPosition PopupPosition { get; init; } = PopupPosition.Cursor;
    public int PopupScreen { get; init; }
    [JsonPropertyName("historySize")]
    public int Size { get; init; } = 200;
    public int ImageMaxHeight { get; init; } = 40;
    public int PreviewDelay { get; init; } = 1500;
    public bool OpenPreviewAutomatically { get; init; } = true;
    public HighlightMatch HighlightMatch { get; init; } = HighlightMatch.Bold;
    public bool ShowSpecialSymbols { get; init; } = true;
    public bool ShowSearch { get; init; } = true;
    public SearchVisibility SearchVisibility { get; init; } = SearchVisibility.Always;
    public bool ShowTitle { get; init; } = true;
    public bool ShowFooter { get; init; } = true;
    public bool ShowApplicationIcons { get; init; }
    public bool ShowHexColorSwatch { get; init; } = true;
    public bool ShowRecentCopyInMenuBar { get; init; }
    public bool PasteByDefault { get; init; }
    public bool RemoveFormattingByDefault { get; init; }
    public bool ClearOnQuit { get; init; }
    public bool ClearSystemClipboard { get; init; }
    public bool IgnoreEvents { get; init; }
    public bool IgnoreOnlyNextEvent { get; init; }
    public bool IgnoreAllAppsExceptListed { get; init; }
    public ImmutableArray<string> IgnoredApps { get; init; } = [];
    public ImmutableArray<string> IgnoreRegexp { get; init; } = [];
    public ImmutableArray<string> IgnoredFormats { get; init; } =
        ["Pasteboard generator type", "com.agilebits.onepassword", "com.typeit4me.clipping",
         "de.petermaurer.TransientPasteboardType", "net.antelle.keeweb"];
    public ImmutableArray<SavedKind> SavedKinds { get; init; } = [SavedKind.Files, SavedKind.Images, SavedKind.Text];
    public bool SuppressClearAlert { get; init; }
    public WindowSize WindowSize { get; init; } = new(450, 800);
    public WindowPosition WindowPosition { get; init; } = new(0.5, 0.8);
    public double PreviewWidth { get; init; } = 400;
    [JsonPropertyName("popup")]
    public string? PopupShortcut { get; init; } = "Win+Alt+C";
    [JsonPropertyName("pin")]
    public string? PinShortcut { get; init; } = "Alt+P";
    [JsonPropertyName("delete")]
    public string? DeleteShortcut { get; init; } = "Alt+Delete";
    [JsonPropertyName("togglePreview")]
    public string? TogglePreviewShortcut { get; init; } = "Ctrl+Space";
    [JsonPropertyName("runDefaultAction")]
    public string? RunDefaultActionShortcut { get; init; }
    public ImmutableArray<string> TerminalApps { get; init; } = ["WindowsTerminal.exe", "OpenConsole.exe", "conhost.exe", "cmd.exe", "powershell.exe", "pwsh.exe"];
    public ImmutableArray<string> DisabledPlugins { get; init; } = [];
    public ImmutableArray<string> LocalPluginFolders { get; init; } = [];
    public ImmutableArray<string> Marketplaces { get; init; } = [];
    public ImmutableDictionary<string, ImmutableArray<Capability>> PluginGrants { get; init; } =
        ImmutableDictionary<string, ImmutableArray<Capability>>.Empty;

    internal AppSettings Normalize() => this with
    {
        Size = Math.Clamp(Size, 1, 999),
        ImageMaxHeight = Math.Clamp(ImageMaxHeight, 1, 200),
        PreviewDelay = Math.Clamp(PreviewDelay, 200, 100_000),
        PopupScreen = Math.Max(PopupScreen, 0),
        PreviewWidth = AtLeast(PreviewWidth, 200, 400),
        WindowSize = new(AtLeast(WindowSize.Width, 200, 450), AtLeast(WindowSize.Height, 1, 800)),
        WindowPosition = new(Fraction(WindowPosition.X, 0.5), Fraction(WindowPosition.Y, 0.8))
    };

    private static double AtLeast(double value, double min, double fallback) =>
        double.IsFinite(value) ? Math.Max(min, value) : fallback;

    private static double Fraction(double value, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, 0, 1) : fallback;
}
