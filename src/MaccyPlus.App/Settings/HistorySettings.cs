using System.Windows;
using System.Windows.Controls;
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
        var defaultPosition = new AppSettings().WindowPosition;
        var screens = owner is null
            ? new[] { (0, "Active screen"), (1, "Display 1"), (2, "Display 2") }
            : [(0, "Active screen"), .. System.Windows.Forms.Screen.AllScreens.Select((_, index) => (index + 1, $"Display {index + 1}"))];
        var positions = new List<((PopupPosition Position, int Screen) Value, string Words)>
        {
            ((PopupPosition.Cursor, 0), "Cursor"),
            ((PopupPosition.StatusItem, 0), "Tray icon"),
            ((PopupPosition.Window, 0), "Window center"),
        };
        foreach (var (position, label) in new[] { (PopupPosition.Center, "Screen center"), (PopupPosition.LastPosition, "Last position") })
            positions.AddRange(screens.Select(screen => ((position, screen.Item1), screens.Length > 2 ? $"{label} ({screen.Item2})" : label))
                .Take(screens.Length > 2 ? screens.Length : 1));
        var applyingPosition = false;
        ComboBox popup = null!;
        PDButton reset = null!;
        popup = Choice("Popup at", positions, DisplayedPosition(s), value =>
        {
            if (applyingPosition) return;
            Set(x => x with
                {
                    PopupPosition = value.Position,
                    PopupScreen = screens.Length > 2 && value.Position is (PopupPosition.Center or PopupPosition.LastPosition)
                        ? value.Screen : x.PopupScreen,
                });
            UpdatePosition();
        });
        reset = PDButton.OnlyIcon(PDGlyph.Undo, "Reset position", () =>
        {
            Set(x => x with { WindowPosition = defaultPosition });
            UpdatePosition();
        }, PDButtonKind.Quiet);
        popup.MaxWidth = 225;
        var positionRow = H(6, reset, popup);
        UpdatePosition();
        positionRow.Loaded += (_, _) => model.Changed += UpdatePosition;
        positionRow.Unloaded += (_, _) => model.Changed -= UpdatePosition;
        var delay = new PDNumber("Preview delay (ms)", s.PreviewDelay, 200, 100_000, "",
            value => { if (value is { } n) Set(x => x with { PreviewDelay = n }); }) { IsEnabled = s.OpenPreviewAutomatically };
        var visibility = Choice("Search field visibility", [
            (SearchVisibility.Always, "Always"), (SearchVisibility.DuringSearch, "During search"),
        ], s.SearchVisibility, value => Set(x => x with { SearchVisibility = value }));
        visibility.IsEnabled = s.ShowSearch;
        var visibilitySwitch = Check("Show search field", s.ShowSearch, on =>
        {
            if (Set(x => x with { ShowSearch = on })) visibility.IsEnabled = on;
        });
        var footerNote = new PDBlock(Fill(Words("Press Ctrl+, in the pop-up to open Settings when the footer is hidden.",
            PDFont.Small, PDColor.SecondaryInk),
            left: Icon(PDGlyph.Warning, 12, PDColor.RoleInk(PDRole.Turn)).Margin(0, 0, 6)));
        footerNote.Visibility = s.ShowFooter ? Visibility.Collapsed : Visibility.Visible;
        return new(
            new PDGroup("",
                CompactRow("Popup at", positionRow),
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
                CompactRow("Show search field", H(8, visibility, visibilitySwitch)),
                Switch("Show title before search field", s.ShowTitle, (x, on) => x with { ShowTitle = on }),
                Switch("Show application icons", s.ShowApplicationIcons, (x, on) => x with { ShowApplicationIcons = on }),
                Switch("Show hex color swatch", s.ShowHexColorSwatch, (x, on) => x with { ShowHexColorSwatch = on }),
                Switch("Show footer", s.ShowFooter, (x, on) =>
                {
                    footerNote.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
                    return x with { ShowFooter = on };
                }), footerNote));

        void UpdatePosition()
        {
            var live = model.Settings.Current;
            reset.Visibility = live.PopupPosition == PopupPosition.LastPosition ? Visibility.Visible : Visibility.Collapsed;
            reset.IsEnabled = live.WindowPosition != defaultPosition;
            applyingPosition = true;
            popup.SelectedItem = popup.Items.OfType<ComboBoxItem>().First(item => Equals(item.Tag, DisplayedPosition(live)));
            applyingPosition = false;
        }

        (PopupPosition Position, int Screen) DisplayedPosition(AppSettings settings) => positions.Any(option => option.Value == (settings.PopupPosition, settings.PopupScreen))
            ? (settings.PopupPosition, settings.PopupScreen) : (settings.PopupPosition, 0);
    }

    private PDPane Advanced()
    {
        var s = model.Settings.Current;
        PDToggle toggle = null!;
        toggle = new("Turn off", model.Settings.Broken || s.IgnoreEvents, on =>
        {
            model.SetPaused(on);
            UpdateGeneralStatus();
            toggle.Problem = !model.Settings.Broken && toggle.On == on ? "" : "Recording could not be changed. Settings could not be saved.";
        }, "Temporarily ignore all new copies. You are likely to use it from a script and turn MaccyPlus off while copying sensitive data.")
            { IsEnabled = !model.Settings.Broken };
        pause = toggle;
        recordingNote = Text(model.NotRecording ?? "", PDFont.Small, PDColor.SecondaryInk, wrap: true);
        var status = new PDBlock(recordingNote);
        status.Visibility = model.NotRecording is null ? Visibility.Collapsed : Visibility.Visible;
        recordingStatus = status;
        status.Unloaded += (_, _) =>
        {
            if (!ReferenceEquals(recordingStatus, status)) return;
            recordingStatus = null;
            recordingNote = null;
            pause = null;
        };
        return new(
            new PDGroup("", toggle, status,
                Script("ignoreEvents true", "# copy data", "ignoreEvents false"),
                Note("You can also click the tray icon with Alt pressed. To ignore only the next copy, click with Alt+Shift."),
                Script("ignoreOnlyNextEvent true", "# copy data")),
            new PDGroup("",
                Switch("Clear history on quit", s.ClearOnQuit, (x, on) => x with { ClearOnQuit = on },
                    "Automatically remove all unpinned items before quitting the application."),
                Switch("Clear the Windows clipboard too", s.ClearSystemClipboard, (x, on) => x with { ClearSystemClipboard = on },
                    "When enabled, clearing the history also clears the current Windows clipboard.")));
    }

    /// <summary>The Mac shows "defaults write"; here PowerShell and the app's own command.</summary>
    private static PDBlock Script(params string[] lines) => new(new PDSelectable(string.Join('\n',
        ["$maccy = \"$env:LOCALAPPDATA\\Programs\\MaccyPlus\\bin\\maccyplus.exe\"",
            .. lines.Select(line => line[0] == '#' ? line : "& $maccy settings set " + line)]),
        new PDFont(12, FontWeights.Normal, Mono: true), PDColor.SecondaryInk).Named("PowerShell commands"));

    private PDToggle? pause;
    private PDBlock? recordingStatus;
}
