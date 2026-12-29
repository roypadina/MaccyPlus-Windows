using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MaccyPlus.App.Platform;
using MaccyPlus.Core;
using PadinaDesign;
using PadinaKit;
using static PadinaDesign.PD;

namespace MaccyPlus.App.Settings;

internal sealed partial class SettingsPages
{
    private const string DefaultShortcutName = "Global shortcut for default action";
    private const string DefaultShortcutHelp = "Runs the first matching rule's default action on the most recently copied item.";
    private readonly List<(PDLine Row, HotkeySlot? Slot, Func<string>? LocalProblem)> shortcuts = [];
    private TextBlock? modifierNote, recordingNote, storageNote;

    private PDPane General()
    {
        shortcuts.Clear();
        var s = model.Settings.Current;
        var note = modifierNote = Text(ModifierWords(s), PDFont.Small, PDColor.SecondaryInk, wrap: true);
        note.Unloaded += (_, _) => { if (ReferenceEquals(modifierNote, note)) modifierNote = null; };
        return new(
            GeneralOptions(),
            new PDGroup("",
                Shortcut("Open", s.PopupShortcut, value => Set(x => x with { PopupShortcut = value }), new(HotkeyPurpose.Popup),
                    "Press again while holding the modifiers to select the next item. Release the modifiers to confirm."),
                Shortcut("Pin", s.PinShortcut, value => Set(x => x with { PinShortcut = value }), local: x => x.PinShortcut),
                Shortcut("Delete", s.DeleteShortcut, value => Set(x => x with { DeleteShortcut = value }), local: x => x.DeleteShortcut),
                Shortcut("Preview", s.TogglePreviewShortcut, value => Set(x => x with { TogglePreviewShortcut = value }), local: x => x.TogglePreviewShortcut)),
            new PDGroup("", new PDPicker<SearchMode>("Search", [
                (SearchMode.Exact, "Exact"), (SearchMode.Fuzzy, "Fuzzy"),
                (SearchMode.Regexp, "Regular expressions"), (SearchMode.Mixed, "Mixed"),
            ], s.SearchMode, value => Set(x => x with { SearchMode = value }))),
            new PDGroup("Behavior",
                Switch("Paste automatically", s.PasteByDefault, (x, on) => x with { PasteByDefault = on }),
                Switch("Paste without formatting", s.RemoveFormattingByDefault, (x, on) => x with { RemoveFormattingByDefault = on }),
                new PDBlock(modifierNote)),
            new PDGroup("", new PDBlock(new PDButton("Notifications and sounds", () => OpenWindowsSettings("ms-settings:notifications"),
                "Open Windows notification settings", PDButtonKind.Plain, glyph: PDGlyph.Open)
                { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-6, 0, 0, 0) }.Color(Control.ForegroundProperty, PDColor.Accent))));
    }

    private PDGroup GeneralOptions()
    {
        var updater = model.Kit.Updater;
        var usage = model.Kit.Usage;
        var release = pictureRelease || updater.State.Status != UpdateStatus.Off;
        var check = Check("Check for updates automatically", updater.CheckAutomatically,
            on => { if (!pictureRelease) updater.CheckAutomatically = on; });
        var install = Check("Install updates automatically", updater.InstallAutomatically,
            on => { if (!pictureRelease) updater.InstallAutomatically = on; });
        check.IsEnabled = install.IsEnabled = release;
        var guide = Small("MaccyPlus Guide", () => { if (owner is not null) model.Kit.Guide.ShowTour(); },
            "A short tour of the history, actions, rules and shortcuts");
        guide.HorizontalAlignment = HorizontalAlignment.Left;
        var share = Check("Share anonymous usage data", usage.Enabled,
            on => { if (!pictureRelease) usage.Enabled = on; });
        share.IsEnabled = pictureRelease || usage.HasEndpoint;
        var report = Small("Last Usage Report", ShowLastUsageReport, "See exactly what was sent");
        report.HorizontalAlignment = HorizontalAlignment.Left;
        return new PDGroup("",
            StartWithWindows(),
            ToggleRow("Check for updates automatically", check),
            ToggleRow("Install updates automatically", install),
            release ? null : Note("Updates are off in this build."),
            new PDBlock(guide) { Padding = new Thickness(16, 4, 16, 4) },
            V(0, ToggleRow("Share anonymous usage data", share),
                Words(usage.Explanation("Never what you copied, rule or plugin names, or the apps you use or ignore."),
                    PDFont.Small, PDColor.SecondaryInk).Margin(16, 0, 16, 4),
                report.Margin(16, 4, 16, 4)));
    }

    private void ShowLastUsageReport()
    {
        if (owner is null) return;
        ShowSheet("Last Usage Report", 520, close =>
        {
            var report = model.Kit.Usage.LastReport;
            UIElement body = report is null ? new PDNothing("No usage report has been sent yet.", PDGlyph.Info) : new TextBox
            {
                Text = report, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 350,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = PDFont.MonoFamily,
            }.Named("Last usage report JSON");
            return Sheet("Last Usage Report", "", body,
                [new PDButton("Done", close, "Close (Esc)", PDButtonKind.Filled, small: true).Default().Cancel()]);
        });
    }

    private FrameworkElement StartWithWindows()
    {
        const string title = "Start with Windows";
        // Pictures and UI tests do not read or write the real startup entry.
        if (owner is null) return ToggleRow(title, Check(title, false, _ => { }));
        var start = new SignInStart("MaccyPlus", Environment.ProcessPath!, "--background");
        CheckBox toggle = null!;
        var problem = ProblemLine("Start with Windows is turned off in Windows Startup Apps.").Margin(16, 0, 16, 4);
        var changedInWindows = Small("Open Startup Settings…", () => OpenWindowsSettings("ms-settings:startupapps"));
        changedInWindows.HorizontalAlignment = HorizontalAlignment.Left;
        var state = SignInState.Off;
        var applying = false;
        Try(() => state = start.State, "The Windows startup setting could not be read.");
        toggle = Check(title, state == SignInState.On, on =>
        {
            if (applying) return;
            Try(() =>
            {
                if (on) start.TurnOn();
                else start.TurnOff();
                state = start.State;
            }, "The Windows startup setting could not be changed.");
            Apply();
        });
        Apply();
        var group = V(0, ToggleRow(title, toggle), problem, changedInWindows.Margin(16, 0, 16, 4));

        // Windows may change its Startup Apps setting while this page is open.
        void OnActivated(object? sender, EventArgs e)
        {
            if (Try(() => state = start.State, "The Windows startup setting could not be read.")) Apply();
        }
        group.Loaded += (_, _) => owner.Activated += OnActivated;
        group.Unloaded += (_, _) => owner.Activated -= OnActivated;
        return group;

        void Apply()
        {
            applying = true;
            toggle.IsChecked = state == SignInState.On;
            applying = false;
            var off = state == SignInState.SwitchedOffInWindows;
            problem.Visibility = off ? Visibility.Visible : Visibility.Collapsed;
            changedInWindows.Visibility = off ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OpenWindowsSettings(string uri)
    {
        if (owner is null) return;
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { model.Notices.Show("Windows Settings could not be opened."); }
    }

    private PDToggle Switch(string label, bool on, Func<AppSettings, bool, AppSettings> edit, string caption = "")
    {
        PDToggle toggle = null!;
        toggle = new(label, on, value => { if (!Set(s => edit(s, value))) toggle.On = !value; }, caption);
        return toggle;
    }

    private FrameworkElement Shortcut(string title, string? value, Action<string?> save, HotkeySlot? slot = null,
        string caption = "", Func<AppSettings, string?>? local = null)
    {
        var host = local is null ? null : new Border();
        string? rejection = null;
        var recorder = Recorder(value);
        if (host is null) return recorder;
        host.Child = recorder;
        return host;

        PDShortcut Recorder(string? saved)
        {
            var shown = Hotkey.TryParse(saved, out var key) ? key.Text : saved ?? "";
            PDShortcut row = null!;
            row = new(title, shown, text =>
            {
                // The recorder sees the physical Delete key, while imported Mac "delete" means Backspace.
                if (text.EndsWith("+Delete", StringComparison.Ordinal)) text = text[..^6] + "ForwardDelete";
                if (host is not null && local is not null && Hotkey.TryParse(text, out var proposed) && FixedCommand(proposed) is { } problem)
                {
                    rejection = problem;
                    var focused = row.IsKeyboardFocusWithin;
                    var restored = Recorder(local(model.Settings.Current));
                    host.Child = restored;
                    if (focused) restored.Dispatcher.BeginInvoke(() => restored.MoveFocus(new(FocusNavigationDirection.First)), DispatcherPriority.Loaded);
                    return;
                }
                rejection = null;
                save(text.Length == 0 ? null : text);
                UpdateShortcutStates();
            }, model.SuspendShortcuts, caption);
            (PDLine Row, HotkeySlot? Slot, Func<string>? LocalProblem) entry =
                (row, slot, local is null ? null : () => rejection ?? LocalShortcutState(local));
            shortcuts.Add(entry);
            row.Loaded += (_, _) =>
            {
                if (!shortcuts.Contains(entry)) shortcuts.Add(entry);
                UpdateShortcutStates();
            };
            row.Unloaded += (_, _) => shortcuts.Remove(entry);
            SetShortcutState(entry);
            return row;
        }
    }

    private void UpdateShortcutStates()
    {
        foreach (var entry in shortcuts) SetShortcutState(entry);
    }

    private void SetShortcutState((PDLine Row, HotkeySlot? Slot, Func<string>? LocalProblem) entry)
    {
        if (entry.Slot is { } slot)
        {
            model.Shortcuts.TryGetValue(slot, out var state);
            entry.Row.Problem = state?.Problem ?? state?.Warning ?? "";
        }
        else if (entry.LocalProblem is { } problem) entry.Row.Problem = problem();
    }

    private string LocalShortcutState(Func<AppSettings, string?> local)
    {
        var s = model.Settings.Current;
        var value = local(s);
        if (string.IsNullOrWhiteSpace(value)) return "";
        if (!Hotkey.TryParse(value, out var key)) return "Enter a valid shortcut";
        if (FixedCommand(key) is { } command) return command;
        if (HotkeyPlan.Reserved(key) is { } reserved) return reserved;

        bool Same(string? spec) => Hotkey.TryParse(spec, out var other) && other == key;
        var localKeys = new (string Name, string? Spec)[] { ("Pin", s.PinShortcut), ("Delete", s.DeleteShortcut), ("Preview", s.TogglePreviewShortcut) };
        if (localKeys.Count(pair => Same(pair.Spec)) > 1) return "Also used by another history shortcut";
        var globalKeys = new[] { s.PopupShortcut, s.RunDefaultActionShortcut }
            .Concat(model.Rules.Rules.SelectMany(rule => rule.Actions.Select(action => action.Shortcut)));
        if (globalKeys.Any(Same)) return "Also used by a MaccyPlus global shortcut";
        return HotKeys.TypesLetter(key.Modifiers, key.VirtualKey)
            ? "This shortcut also types a character with AltGr on your current keyboard" : "";
    }

    // Replace with PopupState.FixedCommand when the popup exposes its command descriptions.
    private static string? FixedCommand(Hotkey key)
    {
        var modifiers = ((key.Modifiers & HotkeySpec.Control) != 0 ? ItemModifiers.Ctrl : ItemModifiers.None) |
            ((key.Modifiers & HotkeySpec.Alt) != 0 ? ItemModifiers.Alt : ItemModifiers.None) |
            ((key.Modifiers & HotkeySpec.Shift) != 0 ? ItemModifiers.Shift : ItemModifiers.None) |
            ((key.Modifiers & HotkeySpec.Win) != 0 ? ItemModifiers.Win : ItemModifiers.None);
        var command = new PopupState().Key(key.VirtualKey, modifiers,
            new AppSettings { PinShortcut = null, DeleteShortcut = null, TogglePreviewShortcut = null }, []).Command;
        return command switch
        {
            PopupCommand.None => null,
            PopupCommand.Quit => "This shortcut quits MaccyPlus.",
            _ => "This shortcut is already used by a history command.",
        };
    }

    private FrameworkElement DefaultShortcut() => Shortcut(DefaultShortcutName, model.Settings.Current.RunDefaultActionShortcut,
        value => Set(x => x with { RunDefaultActionShortcut = value }), new(HotkeyPurpose.DefaultAction), DefaultShortcutHelp);

    private void UpdateGeneralStatus()
    {
        if (modifierNote is not null) modifierNote.Text = ModifierWords(model.Settings.Current);
        if (recordingNote is not null && recordingStatus is not null)
        {
            var settings = model.Settings.Current;
            pause!.On = model.Settings.Broken || settings.IgnoreEvents;
            pause.IsEnabled = !model.Settings.Broken;
            recordingNote.Text = model.NotRecording ?? "";
            recordingStatus.Visibility = model.NotRecording is null ? Visibility.Collapsed : Visibility.Visible;
        }
        if (storageNote is not null) storageNote.Text = DiskWords(model.Store.Size);
    }

    private static string ModifierWords(AppSettings s) =>
        $"Customize the behavior when selecting an item.\n" +
        $"• Select with {Keys(ItemAction.Copy, s)} pressed to copy the item.\n" +
        $"• Select with {Keys(ItemAction.Paste, s)} pressed to copy and paste the item.\n" +
        $"• Select with {Keys(ItemAction.PasteWithoutFormatting, s)} pressed to copy, clear formatting, and paste the item.";

    // Modifier names must follow the same mapping as the history popup.
    private static string Keys(ItemAction action, AppSettings s) =>
        ItemActions.ModifiersFor(action, s).ToString().Replace(", ", "+", StringComparison.Ordinal);
}
