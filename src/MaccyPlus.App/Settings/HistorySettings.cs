using System.Windows;
using MaccyPlus.Core;
using PadinaDesign;
using static PadinaDesign.PD;

namespace MaccyPlus.App.Settings;

internal sealed partial class SettingsPages
{
    private PDPane Storage()
    {
        var s = model.Settings.Current;
        var space = storageNote = Text(DiskWords(model.Store.Size), PDFont.Small, PDColor.SecondaryInk, wrap: true);
        space.Unloaded += (_, _) => { if (ReferenceEquals(storageNote, space)) storageNote = null; };
        return new(
            new PDGroup("Save",
                Kind("Files", SavedKind.Files), Kind("Images", SavedKind.Images), Kind("Text", SavedKind.Text),
                Note("Change what types of copied content should be stored.")),
            new PDGroup("",
                new PDNumber("Size", s.Size, 1, 999, "", size => { if (size is { } n) Set(x => x with { Size = n }); },
                    caption: "Number of history items to keep."),
                new PDBlock(space),
                new PDPicker<SortBy>("Sort by", [
                    (SortBy.LastCopiedAt, "Time of last copy"), (SortBy.FirstCopiedAt, "Time of first copy"),
                    (SortBy.NumberOfCopies, "Number of copies"),
                ], s.SortBy, value => Set(x => x with { SortBy = value }))));

        PDToggle Kind(string label, SavedKind kind) => Switch(label, s.SavedKinds.Contains(kind), (settings, on) =>
            settings with { SavedKinds = on ? [.. settings.SavedKinds.Where(k => k != kind), kind] : [.. settings.SavedKinds.Where(k => k != kind)] });
    }

    private static string DiskWords(long bytes) => bytes switch
    {
        >= 1024 * 1024 * 1024 => $"{bytes / (1024d * 1024 * 1024):0.##} GB used on disk",
        >= 1024 * 1024 => $"{bytes / (1024d * 1024):0.##} MB used on disk",
        >= 1024 => $"{bytes / 1024d:0.##} KB used on disk",
        _ => $"{bytes} bytes used on disk",
    };

    private PDPane Appearance()
    {
        var s = model.Settings.Current;
        var reset = Small("Reset position", () => Set(x => x with { WindowPosition = new AppSettings().WindowPosition }));
        var resetRow = new PDBlock(reset);
        var screens = owner is null
            ? new[] { (0, "Active screen"), (1, "Display 1"), (2, "Display 2") }
            : [(0, "Active screen"), .. System.Windows.Forms.Screen.AllScreens.Select((_, index) => (index + 1, $"Display {index + 1}"))];
        var screen = new PDPicker<int>("Screen", screens, s.PopupScreen, value => Set(x => x with { PopupScreen = value }));
        void Position(PopupPosition value)
        {
            resetRow.Visibility = value == PopupPosition.LastPosition ? Visibility.Visible : Visibility.Collapsed;
            screen.Visibility = (value is PopupPosition.Center or PopupPosition.LastPosition) && screens.Length > 2 ? Visibility.Visible : Visibility.Collapsed;
        }
        Position(s.PopupPosition);
        var delay = new PDNumber("Preview delay", s.PreviewDelay, 200, 100_000, "ms",
            value => { if (value is { } n) Set(x => x with { PreviewDelay = n }); }) { IsEnabled = s.OpenPreviewAutomatically };
        var visibility = new PDPicker<SearchVisibility>("Show the search field", [
            (SearchVisibility.Always, "Always"), (SearchVisibility.DuringSearch, "During search"),
        ], s.SearchVisibility, value => Set(x => x with { SearchVisibility = value })) { IsEnabled = s.ShowSearch };
        var footerNote = Note("Open Settings from the tray icon menu when the footer is hidden.");
        footerNote.Visibility = s.ShowFooter ? Visibility.Collapsed : Visibility.Visible;
        return new(
            new PDGroup("",
                new PDPicker<PopupPosition>("Popup at", [
                    (PopupPosition.Cursor, "Cursor"), (PopupPosition.StatusItem, "Tray icon"), (PopupPosition.Window, "Window center"),
                    (PopupPosition.Center, "Screen center"), (PopupPosition.LastPosition, "Last position"),
                ], s.PopupPosition, value => { if (Set(x => x with { PopupPosition = value })) Position(value); }),
                screen, resetRow,
                new PDPicker<PinTo>("Pin to", [(PinTo.Top, "Top"), (PinTo.Bottom, "Bottom")],
                    s.PinTo, value => Set(x => x with { PinTo = value })),
                new PDNumber("Image height", s.ImageMaxHeight, 1, 200, "", value => { if (value is { } n) Set(x => x with { ImageMaxHeight = n }); }),
                Switch("Open Preview automatically", s.OpenPreviewAutomatically, (x, on) =>
                {
                    delay.IsEnabled = on;
                    return x with { OpenPreviewAutomatically = on };
                }), delay,
                new PDPicker<HighlightMatch>("Highlight matches", [
                    (HighlightMatch.Color, "Color"), (HighlightMatch.Bold, "Bold"),
                    (HighlightMatch.Italic, "Italic"), (HighlightMatch.Underline, "Underline"),
                ], s.HighlightMatch, value => Set(x => x with { HighlightMatch = value }))),
            new PDGroup("",
                Switch("Show special symbols", s.ShowSpecialSymbols, (x, on) => x with { ShowSpecialSymbols = on }),
                Switch("Show recent copy in the tray icon tooltip", s.ShowRecentCopyInMenuBar, (x, on) => x with { ShowRecentCopyInMenuBar = on }),
                Switch("Show search field", s.ShowSearch, (x, on) =>
                {
                    visibility.IsEnabled = on;
                    return x with { ShowSearch = on };
                }), visibility,
                Switch("Show title before search field", s.ShowTitle, (x, on) => x with { ShowTitle = on }),
                Switch("Show application icons", s.ShowApplicationIcons, (x, on) => x with { ShowApplicationIcons = on }),
                Switch("Show hex color swatch", s.ShowHexColorSwatch, (x, on) => x with { ShowHexColorSwatch = on }),
                Switch("Show footer", s.ShowFooter, (x, on) =>
                {
                    footerNote.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
                    return x with { ShowFooter = on };
                }), footerNote));
    }

    private PDPane Advanced()
    {
        var s = model.Settings.Current;
        pause = new("Turn off", s.IgnoreEvents, on => model.SetPaused(on), "Temporarily ignore all new copies.");
        nextCopy = new("Only the next copy", s.IgnoreEvents && s.IgnoreOnlyNextEvent, on => model.SetPaused(true, onlyNext: on));
        recordingNote = Text(model.NotRecording ?? "", PDFont.Small, PDColor.SecondaryInk, wrap: true);
        var status = new PDBlock(recordingNote);
        status.Visibility = model.NotRecording is null ? Visibility.Collapsed : Visibility.Visible;
        recordingStatus = status;
        status.Unloaded += (_, _) =>
        {
            if (!ReferenceEquals(recordingStatus, status)) return;
            recordingStatus = null;
            recordingNote = null;
            pause = nextCopy = null;
        };
        return new(
            new PDGroup("", pause, nextCopy, status,
                Note("You can also click the tray icon with Alt pressed. To ignore only the next copy, click with Alt+Shift.")),
            new PDGroup("",
                Switch("Clear history on quit", s.ClearOnQuit, (x, on) => x with { ClearOnQuit = on },
                    "Automatically remove all unpinned items before quitting the application."),
                Switch("Clear the Windows clipboard too", s.ClearSystemClipboard, (x, on) => x with { ClearSystemClipboard = on },
                    "When enabled, clearing the history also clears the current Windows clipboard.")));
    }

    private PDToggle? pause, nextCopy;
    private PDBlock? recordingStatus;
}
