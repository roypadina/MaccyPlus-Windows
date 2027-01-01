using System.Diagnostics;
using System.Security.Principal;
using System.Windows;
using System.Windows.Threading;
using MaccyPlus.App.Platform;
using MaccyPlus.App.Popup;
using MaccyPlus.App.Settings;
using MaccyPlus.Core;
using PadinaDesign;
using PadinaKit;

namespace MaccyPlus.App;

/// <summary>What is known about one global shortcut. Both null: it works.</summary>
/// <param name="Problem">Why it is off.</param>
/// <param name="Warning">It works, but the user should know this.</param>
internal sealed record ShortcutState(string? Problem = null, string? Warning = null);

/// <summary>Ties history, rules, plugins and Windows together. Everything here runs on the UI thread.</summary>
internal sealed class AppModel : IDisposable, IHistoryCommands
{
    private const string OwnProgram = "MaccyPlus.exe";
    private readonly AppServices services;
    private readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    private readonly HotKeys? hotKeys;
    private readonly PasteWatch? pasteWatch;
    private readonly IDisposable? settingsWatcher;
    private readonly CancellationTokenSource quit = new();
    private readonly HttpClient http = NtfyProvider.CreateHttpClient();
    private sealed record ActionMatch(IReadOnlyList<ClipContent> Contents, string? SourceApp,
        Task<IReadOnlyList<ActionEngine.ResolvedAction>> Actions);
    private readonly Dictionary<Guid, ActionMatch> resolved = [];
    private readonly HashSet<Task> running = [];
    private PDTray? tray;
    private PopupWindow? popup;
    private PasteTarget target;
    private Action? stopTaking;
    private CancellationTokenSource? stackStop;
    private uint? stackSequence;
    private uint stackBaseSequence;
    private int pasting;
    private bool recordingShortcut, disposed;

    public AppModel(AppServices services, KitApp? pictureApp = null)
    {
        this.services = services;
        Settings = new(DataFolder, Log);
        Approvals = new(DataFolder, services.Protector);
        Secrets = new(services.Protector);
        Rules = new(DataFolder, services.Protector, Log);
        Store = new(Path.Combine(DataFolder, "history"), services.Protector, Log);
        History = new(Store, Settings, services.Time, Log);
        Intake = new(services.Clipboard, History, Settings, Log);
        Engine = new(Rules, Registry, services.Shell, services.Notices, Log, services.Time, Intake.TakeIn, PutText,
            contents => ClipText.PlainText(contents),
            refreshPlugins: () => Plugins!.ReloadIfChanged());
        var paths = new PathPolicy();
        BuiltinProviders.Register(Registry, services.Shell, paths, new NtfyProvider(http, Secrets, services.Notices, paths), Approvals,
            () => Settings.Current.TerminalApps);
        Plugins = new(Registry, new MarketplaceStore(DataFolder),
            (rule, app) => TerminalApps.SourceMatches(app, rule, Settings.Current.TerminalApps), services.Plugins);
        ReloadPlugins();
        if (!services.Preview) (hotKeys, pasteWatch) = (new(), new());
        Kit = new(this, services.Preview, pictureApp);

        History.Changed += HistoryChanged;
        Settings.Changed += SettingsChanged;
        Rules.Changed += () => OnUi(RulesChanged);
        Plugins.Changed += (_, _) => OnUi(RulesChanged);
        Intake.Taken += Taken;
        Intake.Changed += CurrentCopyChanged;
        Engine.Usage += Kit.CountAction;
        Engine.Refused += Kit.DropPending;
        Store.WriteFailed += () => OnUi(() => Notices.Show("The history could not be saved. New clips stay only until MaccyPlus quits."));
        Store.DeleteFailed += () => OnUi(() => Notices.Show("Some history data could not be deleted."));
        services.Clipboard.Changed += ClipboardChanged;
        if (pasteWatch is not null) pasteWatch.Pasted += Pasted;
        if (!services.Preview)
        {
            settingsWatcher = Settings.Watch(reload => OnUi(() =>
            {
                if (!IsEnding) reload();
            }));
            Settings.ReloadIfChanged();
        }
    }

    // ---- Parts ----

    public string DataFolder => services.DataFolder;
    public ILog Log => services.Log;
    public INotices Notices => services.Notices;
    public SettingsStore Settings { get; }
    public RuleStore Rules { get; }
    public CommandApprovals Approvals { get; }
    public Secrets Secrets { get; }
    public ClipStore Store { get; }
    public History History { get; }
    public CopyIntake Intake { get; }
    public ActionEngine Engine { get; }
    public ProviderRegistry Registry { get; } = new();
    public PluginManager Plugins { get; }
    public SourceApps Apps { get; } = new();
    public string? ResolveApp(string? app) => BuiltinProviders.ResolveApp(services.Shell, app);
    public KitParts Kit { get; }
    public PasteStack? Stack { get; private set; }

    /// <summary>History, settings, rules, plugins or the paste stack changed.</summary>
    public event Action? Changed;

    public bool IsEnding { get; private set; }
    private bool HistoryIsOpen => popup?.IsVisible == true;
    public bool ShowsWindow => HistoryIsOpen || Application.Current.Windows.OfType<Window>().Any(w => w.IsVisible);

    /// <summary>What an update has to wait for, in words the user reads.</summary>
    public string? BusyWith => running.Count > 0 ? "an action is still running" : pasting > 0 ? "a paste is still running" : SettingsWindow.BusyWith ?? ItemEditorWindow.BusyWith;

    internal string? UpdateBusyWith => HistoryIsOpen ? "the clipboard history is open" : BusyWith;

    public bool RecordingPaused => Settings.Broken || Settings.Current.IgnoreEvents;

    /// <summary>The current recording status or a privacy settings problem.</summary>
    public string? NotRecording => Settings.Broken ? "MaccyPlus can't read its settings, so nothing is recorded." :
        Settings.PausedForSession ? "Recording is paused until MaccyPlus quits because the change could not be saved." :
        Settings.Current.IgnoreEvents
            ? Settings.Current.IgnoreOnlyNextEvent ? "The next copy will not be recorded." : "MaccyPlus is turned off. New copies are not recorded."
            : Settings.IgnorePatternProblem;

    // ---- Start and end ----

    public async Task Start(StartOptions options, Action stopAccepting)
    {
        stopTaking = stopAccepting;
        tray = new PDTray(Theme.Tray(RecordingPaused), TrayClick, TrayMenu);
        ShowTray();
        ApplyShortcuts();
        ServePipe();
        if (options.Background) _ = ShowTrayAgain();
        var ranBefore = Kit.WelcomeShown || options.UpdatedFrom is not null || options.UpdateFailed is not null;
        await Kit.Begin(options, ranBefore);
        if (IsEnding) return;
        if (options.Action == StartAction.Open && Settings.Broken) OpenPopup();
        else if (options.Action == StartAction.Open && !Kit.WelcomeShown && options.UpdateFailed is null) ShowWelcome();
        if (options.Action == StartAction.InstallUpdate) await Kit.InstallUpdate();
    }

    public async Task HandleStart(StartOptions options)
    {
        if (IsEnding) return;
        if (options.Action == StartAction.Quit) { Quit(); return; }
        await Kit.ApplyOutcome(options);
        if (IsEnding) return;
        if (options.Action == StartAction.InstallUpdate) await Kit.InstallUpdate();
        else if (options.Action == StartAction.Open)
        {
            Kit.Guide.UserOpenedApp();
            if (!Settings.Broken && !Kit.WelcomeShown && options.UpdateFailed is null) ShowWelcome();
            else OpenPopup();
        }
    }

    public async Task FinishWork(CancellationToken stop)
    {
        ClosePopup();
        await Task.WhenAll(running).WaitAsync(stop);
        await History.WaitForWrites().WaitAsync(stop);
    }

    /// <summary>From a menu or the keyboard: a rule field that cannot be saved yet keeps the app open and is shown.</summary>
    public void QuitByUser()
    {
        if (SettingsWindow.CommitOpenRuleFields()) Quit();
    }

    public async void Quit()
    {
        while (History.WritesPending) await History.WaitForWrites();
        EndSession();
        Application.Current.Shutdown();
    }

    public void EndSession()
    {
        if (IsEnding) return;
        IsEnding = true;
        stopTaking?.Invoke();
        settingsWatcher?.Dispose();
        Intake.Dispose();
        Engine.CancelPending();
        quit.Cancel();
        EndStack();
        var preferences = Settings.ReadForQuit();
        if (preferences.ClearOnQuit)
        {
            if (preferences.ClearSystemClipboard)
            {
                try { services.Clipboard.Clear().WaitAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult(); }
                catch (Exception e) when (e is TimeoutException or System.ComponentModel.Win32Exception or InvalidOperationException
                    or OperationCanceledException)
                {
                    Log.Error($"Windows clipboard could not be cleared on quit ({e.GetType().Name}).");
                }
            }
            History.Clear();
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        EndSession();
        popup?.Close();
        History.Changed -= HistoryChanged;
        History.Dispose();
        tray?.Dispose();
        hotKeys?.Dispose();
        pasteWatch?.Dispose();
        Kit.Dispose();
        Rules.Dispose();
        Plugins.Dispose();
        http.Dispose();
        (services.Clipboard as IDisposable)?.Dispose();
    }

    private async Task ShowTrayAgain()
    {
        // Explorer can still be starting when the sign-in entry runs.
        await Task.Delay(TimeSpan.FromSeconds(30));
        if (!disposed) tray?.ShowAgain();
    }

    // ---- Clipboard ----

    private void Taken(CurrentCopy copy)
    {
        if (copy.Own == OwnWrite.None) Track(Engine.NewCopy(copy, quit.Token));
    }

    private async void CurrentCopyChanged()
    {
        ShowTray();
        var copy = Intake.Current;
        if (copy.ClipId is not { } id || History.Find(id) is not { Title.Length: 0 } clip ||
            clip.Content(ClipFormat.Image) is not { } image) return;
        if (await Task.Run(image.Data) is not { } png || await services.ReadPicture(png) is not { Length: > 0 } text) return;
        while (History.WritesPending) await History.WaitForWrites();
        if (!IsEnding) History.SetImageText(id, text);
    }

    private void ClipboardChanged()
    {
        // A copy from outside ends the stack, also one that is not recorded.
        var sequence = services.Clipboard.Sequence;
        if (Stack is not null && sequence != (stackSequence ?? stackBaseSequence) &&
            (stackSequence is not null || !services.IsOwnWrite(sequence)))
            EndStack();
        ShowTray();
    }

    private async Task<bool> PutText(string text, bool keepLocal, uint onlyIf, CancellationToken stop) =>
        !IsEnding && await services.Clipboard.Write([ClipContent.OfText(text)], OwnWrite.ActionResult, keepLocal, onlyIf, stop) is not null;

    public async Task<bool> CopyText(string text) =>
        !IsEnding && await services.Clipboard.Write([ClipContent.OfText(text)], OwnWrite.ActionResult, keepLocal: false, stop: quit.Token) is not null;

    /// <summary>A clip was chosen in the pop-up: Enter, a click or its shortcut, with the modifiers that were held.</summary>
    public async Task Pick(Clip clip, ItemModifiers modifiers)
    {
        var action = ItemActions.Resolve(modifiers, Settings.Current);
        if (action == ItemAction.Unknown) return;
        var into = target;
        ClosePopup();
        var sequence = await Put(clip, action == ItemAction.PasteWithoutFormatting || ItemActions.RemoveFormatting(modifiers, Settings.Current));
        if (sequence is null)
        {
            Kit.DropPending();
            return;
        }
        Kit.CountPick(settled: action == ItemAction.Copy || await Paste(into, sequence.Value));
    }

    private async Task<bool> Paste(PasteTarget into, uint sequence)
    {
        pasting++;
        try { return !IsEnding && await services.Paste(into, sequence); }
        finally { pasting--; }
    }

    /// <summary>Several clips, one after the other: each paste puts the next one on the clipboard.</summary>
    public async Task StartStack(IReadOnlyList<Clip> clips, ItemModifiers modifiers)
    {
        if (IsEnding || clips.Count == 0 || clips.Any(clip => History.Find(clip.Id) is null)) return;
        EndStack();
        var into = target;
        var onlyIf = services.Clipboard.Sequence;
        ClosePopup();
        try { pasteWatch?.SetActive(true); }
        catch (System.ComponentModel.Win32Exception)
        {
            Notices.Show("Windows does not let MaccyPlus see when you paste, so clips can't be pasted one after the other.");
            return;
        }
        var stack = new PasteStack(clips, modifiers, Settings.Current);
        stackStop = CancellationTokenSource.CreateLinkedTokenSource(quit.Token);
        stackBaseSequence = onlyIf;
        Stack = stack;
        Tell();
        if (await StageStack(stack, clips[0], onlyIf) is { } staged && stack.PasteFirstImmediately &&
            await Paste(into, staged) && ReferenceEquals(Stack, stack) && stackSequence == staged)
            Pasted();
    }

    public void EndStack()
    {
        if (Stack is null) return;
        Stack = null;
        stackSequence = null;
        stackStop?.Cancel();
        stackStop?.Dispose();
        stackStop = null;
        try { pasteWatch?.SetActive(false); }
        catch (System.ComponentModel.Win32Exception e) { Log.Error($"Could not stop watching for paste ({e.GetType().Name})."); }
        Tell();
    }

    private async void Pasted()
    {
        if (Stack is not { } stack || stackSequence is not { } previous) return;
        stackBaseSequence = previous;
        stackSequence = null;
        if (stack.Advance() is { } next)
        {
            // The program is still reading the clip that was just pasted.
            await Task.Delay(150);
            await StageStack(stack, next, previous);
        }
        else EndStack();
    }

    private async Task<uint?> StageStack(PasteStack stack, Clip clip, uint onlyIf)
    {
        if (!ReferenceEquals(Stack, stack) || stackStop is null) return null;
        var sequence = await Put(clip, stack.RemoveFormatting, onlyIf, stackStop.Token);
        if (!ReferenceEquals(Stack, stack)) return null;
        if (sequence is null || sequence != services.Clipboard.Sequence) { EndStack(); return null; }
        stackSequence = sequence;
        Tell();
        return sequence;
    }

    private async Task<uint?> Put(Clip clip, bool plainOnly, uint? onlyIf = null, CancellationToken stop = default)
    {
        if (IsEnding || stop.IsCancellationRequested) return null;
        var inHistory = History.Find(clip.Id) is not null;
        var contents = clip.Contents;
        if (plainOnly && contents.Any(c => c.Format == ClipFormat.Text))
            contents = [.. contents.Where(c => c.Format is ClipFormat.Text or ClipFormat.Files)];
        var missing = await Task.Run(() => contents.Any(c => c.Data() is null));
        if (IsEnding || stop.IsCancellationRequested || inHistory && History.Find(clip.Id) is null) return null;
        if (missing)
        {
            Notices.Show("This clip's stored data is damaged, so it was not copied.");
            return null;
        }
        var token = stop.CanBeCanceled ? stop : quit.Token;
        var sequence = inHistory
            ? await services.Clipboard.WritePicked(contents, clip.Id, clip.KeepLocal, onlyIf, token)
            : await services.Clipboard.Write(contents, OwnWrite.Picked, clip.KeepLocal, onlyIf, token);
        if (sequence is null && !IsEnding && !stop.IsCancellationRequested &&
            (onlyIf is null || onlyIf == services.Clipboard.Sequence))
            Notices.Show("Another program is using the clipboard. Try again.");
        return sequence;
    }

    // ---- Actions ----

    /// <summary>The actions of the rules that match, in order; the first is the default. Kept until the clip, a rule or a plugin changes.</summary>
    public Task<IReadOnlyList<ActionEngine.ResolvedAction>> Actions(Clip clip)
    {
        if (resolved.TryGetValue(clip.Id, out var cached) && cached.SourceApp == clip.SourceApp &&
            cached.Contents.SequenceEqual(clip.Contents)) return cached.Actions;
        var snapshot = new Clip { Id = clip.Id, Contents = clip.Contents.ToArray(), SourceApp = clip.SourceApp };
        var task = Task.Run(() => Engine.Resolve(snapshot, quit.Token));
        resolved[clip.Id] = new(snapshot.Contents, snapshot.SourceApp, task);
        return task;
    }

    public void Run(ActionEngine.ResolvedAction action, Clip clip)
    {
        ClosePopup();
        Kit.MakeWay();
        Track(Engine.Run(action.Config, clip, services.Clipboard.Sequence, quit.Token));
    }

    private async void Track(Task task)
    {
        running.Add(task);
        try { await task; }
        catch (Exception e) { Log.Error($"An action failed ({e.GetType().Name})."); }
        finally { running.Remove(task); }
    }

    public void ReloadPlugins()
    {
        try { Plugins.Reload(); }
        catch (ActionException e)
        {
            Log.Error("Plugins could not be loaded.");
            Notices.Show(e.Message);
        }
    }

    // ---- Shortcuts ----

    public IReadOnlyDictionary<HotkeySlot, ShortcutState> Shortcuts { get; private set; } = new Dictionary<HotkeySlot, ShortcutState>();

    /// <summary>After each change of the settings, the rules or a shortcut's state.</summary>
    public event Action? ShortcutsApplied;

    /// <summary>The shortcut that opens the history now. Null: none is set, or it does not work.</summary>
    public string? PopupKey => Hotkey.TryParse(Settings.Current.PopupShortcut, out var key) &&
        Shortcuts.GetValueOrDefault(new(HotkeyPurpose.Popup))?.Problem is null ? key.Text : null;

    /// <summary>While a shortcut is recorded, none of the app's own fire.</summary>
    public void SuspendShortcuts(bool suspended)
    {
        recordingShortcut = suspended;
        if (suspended) hotKeys?.Register([]);
        else ApplyShortcuts();
    }

    private void ApplyShortcuts()
    {
        if (recordingShortcut || IsEnding) return;
        var plan = new HotkeyPlan(Settings.Current.PopupShortcut, Settings.Current.RunDefaultActionShortcut, Rules.Rules, Registry,
            key => HotKeys.TypesLetter(key.Modifiers, key.VirtualKey));
        var states = plan.Problems.ToDictionary(p => p.Key, p => new ShortcutState(p.Value));
        foreach (var (slot, warning) in plan.Warnings) states.TryAdd(slot, new(Warning: warning));
        if (hotKeys is not null)
        {
            var bindings = plan.Bindings.ToDictionary(b => $"{b.Slot}");
            foreach (var result in hotKeys.Register(plan.Bindings.Select(b => new HotKeyRequest($"{b.Slot}", b.Modifiers, b.VirtualKey, () => Pressed(b.Slot)))))
                if (result.Status != HotKeyStatus.Ok)
                    states[bindings[result.Id].Slot] = new("Another program already uses this shortcut");
        }
        Shortcuts = states;
        ShortcutsApplied?.Invoke();
    }

    private void Pressed(HotkeySlot slot)
    {
        if (IsEnding) return;
        Kit.MakeWay();
        switch (slot.Purpose)
        {
            case HotkeyPurpose.Popup: ShortcutPopup(); break;
            case HotkeyPurpose.DefaultAction: Track(Engine.RunDefaultForCurrent(quit.Token)); break;
            case HotkeyPurpose.RuleAction: Track(Engine.RunActionForCurrent(slot.ActionId!.Value, quit.Token)); break;
        }
    }

    // ---- Windows ----

    private void ShortcutPopup()
    {
        if (popup is { IsVisible: true }) popup.ShortcutPressed();
        else OpenPopup(byShortcut: true);
    }

    public void OpenPopup(PopupPosition? place = null, bool byShortcut = false)
    {
        if (IsEnding) return;
        if (popup is { IsVisible: true }) { popup.Activate(); return; }
        Kit.MakeWay();
        target = services.RememberTarget();
        popup ??= new(this);
        popup.Open(place ?? Settings.Current.PopupPosition, target.Window, byShortcut);
    }

    public void ClosePopup() => popup?.Dismiss();

    public void ShowSettings(string? page = null)
    {
        ClosePopup();
        Kit.MakeWay();
        Kit.Usage.Count(UsageCounter.SettingsOpened);
        SettingsWindow.Show(this, page);
    }

    public void ShowAbout() { ClosePopup(); AboutWindow.Show(this); }
    public void ShowWelcome() { ClosePopup(); Kit.MarkWelcomeShown(); Welcome.Show(this); }
    public void EditItem(Clip clip) { ClosePopup(); Kit.MakeWay(); ItemEditorWindow.Show(this, clip); }

    /// <summary>Clears unpinned clips, or all of them. The caller has asked the user.</summary>
    public async Task Clear(bool all)
    {
        Engine.CancelPending();
        EndStack();
        await History.ClearAsync(all);
        if (IsEnding || !Settings.Current.ClearSystemClipboard) return;
        try { await services.Clipboard.Clear(); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Notices.Show("The Windows clipboard was in use and could not be cleared.");
        }
    }

    public bool SetPaused(bool paused, bool onlyNext = false)
    {
        if (!Settings.PausedForSession &&
            Settings.Update(s => s with { IgnoreEvents = paused, IgnoreOnlyNextEvent = paused && onlyNext })) return true;
        if (paused) Settings.PauseForSession();
        Notices.Show(Settings.PausedForSession
            ? "The change could not be saved. Recording will stay paused until MaccyPlus quits."
            : "The recording setting could not be saved.");
        return false;
    }

    public bool RepairSettings()
    {
        if (Settings.Repair()) return true;
        Notices.Show("MaccyPlus could not repair its settings.");
        return false;
    }

    // ---- Tray ----

    private void TrayClick()
    {
        var modifiers = PopupWindow.HeldModifiers;
        if (modifiers.HasFlag(ItemModifiers.Alt))
            SetPaused(!Settings.Current.IgnoreEvents, onlyNext: modifiers.HasFlag(ItemModifiers.Shift));
        else if (popup is { IsVisible: true }) ClosePopup();
        else if (tray is null || DateTime.UtcNow - tray.PanelClosed > TimeSpan.FromMilliseconds(300)) OpenPopup(PopupPosition.StatusItem);
    }

    public void PopupClosed()
    {
        if (tray is not null) tray.PanelClosed = DateTime.UtcNow;
        Kit.PopupClosed();
    }

    public IEnumerable<PDMenuEntry?> TrayMenu() =>
    [
        .. Kit.Cards.Entries(),
        new("Open History", () => OpenPopup(PopupPosition.StatusItem)),
        Settings.PausedForSession ? null :
            Settings.Current.IgnoreEvents ? new("Turn On Recording", () => SetPaused(false)) : new("Turn Off Recording", () => SetPaused(true)),
        null,
        Kit.UpdateEntry(),
        null,
        new("Settings…", () => ShowSettings()),
        new("About MaccyPlus", ShowAbout),
        .. Kit.ReportEntries(),
        .. Kit.GuideEntries(),
        null,
        new("Quit MaccyPlus", QuitByUser),
    ];

    private void ShowTray()
    {
        if (tray is null) return;
        var copy = Intake.Current;
        var recent = Settings.Current.ShowRecentCopyInMenuBar && copy.Sequence == services.Clipboard.Sequence && copy.ClipId is { } id
            ? History.Find(id)?.Title : null;
        tray.Tip = RecordingPaused ? "MaccyPlus, turned off" : Settings.IgnorePatternProblem is not null
            ? "MaccyPlus, check ignore patterns" : recent is { Length: > 0 } ? recent : "MaccyPlus";
        tray.Icon = Theme.Tray(RecordingPaused);
    }

    // ---- Changes ----

    private void HistoryChanged()
    {
        foreach (var id in resolved.Keys.Where(id => History.Find(id) is null).ToList()) resolved.Remove(id);
        ShowTray();
        if (Stack is { } stack && stack.Items.Any(clip => History.Find(clip.Id) is null)) EndStack();
        else Tell();
    }

    private void SettingsChanged() => OnUi(() =>
    {
        resolved.Clear();
        ApplyShortcuts();
        ShowTray();
        Tell();
    });

    private void RulesChanged()
    {
        resolved.Clear();
        ApplyShortcuts();
        Tell();
    }

    private void Tell()
    {
        if (!IsEnding) Changed?.Invoke();
    }

    private void OnUi(Action action)
    {
        if (ui.CheckAccess()) action();
        else ui.BeginInvoke(action);
    }

    // ---- The command line ----

    private void ServePipe()
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        var endpoint = new HistoryEndpoint(this);
        var server = new HistoryServer(HistoryPipe.Name(identity.User!.Value, process.SessionId),
            (request, stop) => ui.InvokeAsync(async () =>
            {
                while (History.WritesPending) await History.WaitForWrites().WaitAsync(stop);
                return await endpoint.Handle(request, stop);
            }).Task.Unwrap(),
            _ => ui.InvokeAsync(Reload).Task, Log);
        _ = Task.Run(() => server.Run(quit.Token));
    }

    /// <summary>The command line changed a file.</summary>
    private void Reload()
    {
        Settings.ReloadIfChanged();
        Rules.Reload();
        Plugins.ReloadIfChanged();
    }

    IReadOnlyList<Clip> IHistoryCommands.All => History.Items;
    string IHistoryCommands.Text(Clip clip) => ClipText.PlainText(clip);

    Clip IHistoryCommands.Add(string text, string? label, string? note)
    {
        var clip = History.Add([ClipContent.OfText(text)], OwnProgram, Environment.ProcessPath);
        History.SetLabelAndNote(clip.Id, label ?? clip.Label, note ?? clip.Note);
        return clip;
    }

    void IHistoryCommands.Edit(Clip clip, string? label, string? note) => History.SetLabelAndNote(clip.Id, label, note);
    void IHistoryCommands.Pin(Clip clip, bool pinned) { if (clip.IsPinned != pinned) History.TogglePin(clip.Id); }
    void IHistoryCommands.Top(Clip clip) => History.MoveToTop(clip.Id);
    bool IHistoryCommands.Delete(Clip clip) => History.Delete(clip.Id);

    async Task IHistoryCommands.Copy(Clip clip, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        if (await Put(clip, plainOnly: false) is null) throw new ActionException("The clip could not be copied.");
    }
}
