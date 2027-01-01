using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using MaccyPlus.App.Platform;
using MaccyPlus.Core;
using PadinaDesign;
using PadinaKit;

namespace MaccyPlus.App;

/// <summary>Updates, guide, reports, cards and usage data: the shared kit with this app's words.</summary>
internal sealed class KitParts : IDisposable
{
    public const string Slug = "maccyplus-windows", Repository = "https://github.com/roypadina/MaccyPlus-Windows";
    public const string SupporterNote = "Tipped on Ko-fi? Add your Ko-fi name and your request goes to the front of my queue.";
    private static readonly Uri TipAddress = new("https://ko-fi.com/roypadina");
    internal const int Build = 1;
    internal static string Changelog { get; } = ReadChangelog();
    private const string Installed = "installedAt", Picks = "picks", Actions = "actions", Welcome = "didShowWelcome", OnPath = "pathFolder";

    private readonly AppModel model;
    private readonly bool preview;
    private readonly KitStore store;
    private readonly DispatcherTimer hourly = new() { Interval = TimeSpan.FromHours(1) };
    private readonly DispatcherTimer calm = new(DispatcherPriority.Background) { Interval = SupportRules.Wait };
    private UpdateWindow? updateWindow;
    private DateTimeOffset? succeededAt;
    private bool disposed;

    public KitParts(AppModel model, bool preview, KitApp? pictureApp)
    {
        this.model = model;
        this.preview = preview;
        App = pictureApp ?? KitApp.From(typeof(KitParts).Assembly, "MaccyPlus", Slug, Repository, model.DataFolder);
        store = preview && App.FeedbackEndpoint is null && App.UpdateFeed is null ? new KitStore(null) : KitStore.For(App);
        if (!preview) FileWindow.Start(store);
        Updater = new(App, store, UpdateWindow.Host(Application.Current, () => model.UpdateBusyWith ?? Cards?.Report.BusyWith,
            model.FinishWork, model.Quit));
        Usage = new(App, store, Build, () => Updater.ForUsageData, KitApps.UninstallKeys, appSettings: () => UsageFacts.Settings(model));
        // Only Welcome releases it: a silent install that was updated "ran before" and never showed the switch.
        Usage.AwaitingWelcome = !WelcomeShown;
        Guide = new(App, store, new(GuidePages.Tour(model), GuidePages.News,
            () => model.ShowsWindow || model.BusyWith is not null, Changelog: Changelog));
        GuidePages.Follow(model);
        Guide.OpenedByUser += news =>
        {
            MakeWay();
            model.ClosePopup();
            Usage.Count(news ? UsageCounter.WhatsNewOpened : UsageCounter.GuideOpened);
        };
        Cards = new(App, store, Usage, TipAddress, Build, () => UsageFacts.Diagnostics(model), supporterNote: SupporterNote);
        if (!preview)
        {
            Cards.Report.KeepDraft();
            SystemEvents.PowerModeChanged += PowerChanged;
            SystemEvents.SessionSwitch += SessionChanged;
        }
        hourly.Tick += (_, _) => SendUsage();
        calm.Tick += (_, _) => TryCard();
    }

    public KitApp App { get; }
    public Updater Updater { get; }
    public UsageData Usage { get; }
    public Guide Guide { get; }
    public ContactCards Cards { get; }
    public bool WelcomeShown => store.Flag(Welcome) == true;
    public void MarkWelcomeShown() => store.Set(Welcome, true);

    private static string ReadChangelog()
    {
        using var stream = typeof(KitParts).Assembly.GetManifestResourceStream("MaccyPlus.CHANGELOG.md")
            ?? throw new InvalidOperationException("The guide's changelog resource is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    internal SignInState ReadSignIn()
    {
        try { return preview ? SignInState.Off : Cleanup.SignIn().State; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            model.Log.Error($"Could not read start with Windows ({e.GetType().Name}).");
            return SignInState.Off;
        }
    }

    internal SignInState SetSignIn(bool on)
    {
        if (preview) return on ? SignInState.On : SignInState.Off;
        try
        {
            var entry = Cleanup.SignIn();
            if (on) entry.TurnOn();
            else entry.TurnOff();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            model.Log.Error($"Could not change start with Windows ({e.GetType().Name}).");
            model.Notices.Show("Could not change Start with Windows.");
        }
        return ReadSignIn();
    }

    /// <summary>`maccyplus` by its name in every new terminal. Once: a user who takes it out of PATH keeps it out.</summary>
    private void AddToPath()
    {
        if (preview || UserPath.Tools is not { } tools || store.Text(OnPath) == tools) return;
        try
        {
            UserPath.Add(tools);
            store.Set(OnPath, tools);
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            model.Log.Error($"The command was not added to PATH ({e.GetType().Name}).");
        }
    }

    public static void TakeFromPath()
    {
        if (UserPath.Tools is not { } tools) return;
        UserPath.Remove(tools);
        new KitStore(System.IO.Path.Combine(FileLog.DataDirectory, "kit.json")).Set(OnPath, (string?)null); // a new install adds it again
    }

    public async Task Begin(StartOptions options, bool ranBefore)
    {
        var now = DateTimeOffset.UtcNow;
        if (store.Date(Installed) is null) store.Set(Installed, now);
        AddToPath();
        if (!options.Quiet) updateWindow = new(Updater);
        await ApplyOutcome(options);
        if (disposed) return;
        // A silent way back still records its result, before an update window listens to it.
        updateWindow ??= new(Updater);
        Updater.Start();
        Usage.Start(now);
        Guide.Start(ranBefore, options.Quiet);
        SendUsage();
        hourly.Start();
    }

    public async Task ApplyOutcome(StartOptions options)
    {
        if (options.UpdatedFrom is null && options.UpdateFailed is null) return;
        var held = options.Background && options.UpdateFailed is not null && updateWindow is not null;
        if (held)
        {
            updateWindow!.Dispose();
            updateWindow = null;
        }
        try
        {
            await Updater.ApplyOutcome(options.UpdateFailed is { } failed ? new(failed, true) : new(options.UpdatedFrom!, false));
            // The kit shows the outcome a moment later.
            if (options.Quiet) await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        }
        finally
        {
            if (held && !disposed) updateWindow = new(Updater);
        }
    }

    public async Task InstallUpdate()
    {
        await Updater.CheckNow();
        if (!model.IsEnding) await Updater.Install();
    }

    /// <summary>A clip was picked from the history.</summary>
    public void CountPick()
        => CountPick(settled: true);

    internal void CountPick(bool settled)
    {
        Add(Picks);
        Usage.Count("picks");
        if (settled) ScheduleCard();
        else DropPending();
    }

    /// <summary>"ruleActions" or "ruleActionFailed".</summary>
    public void CountAction(string name)
    {
        switch (name)
        {
            case "ruleActions":
                Usage.Count(name);
                Add(Actions);
                ScheduleCard();
                break;
            case "ruleActionFailed":
                Usage.Count(name);
                DropPending();
                break;
        }
    }

    public void PopupClosed() { }

    internal void DropPending()
    {
        calm.Stop();
        succeededAt = null;
    }

    /// <summary>The user is doing something: no card now.</summary>
    public void MakeWay()
    {
        DropPending();
        Cards.Close();
    }

    public PDMenuEntry UpdateEntry() => MakeWayFor(UpdateMenu.Entry(Updater));
    public IEnumerable<PDMenuEntry> GuideEntries() => Guide.MenuEntries();
    public IEnumerable<PDMenuEntry> ReportEntries() => ContactMenu.Entries(Cards.Report).Select(MakeWayFor);
    public PDMenuEntry SupportEntry() => new("Support on Ko-fi ☕", () =>
    {
        MakeWay();
        Cards.OpenTip();
    });

    private PDMenuEntry MakeWayFor(PDMenuEntry entry) => entry with { Run = () =>
    {
        MakeWay();
        model.ClosePopup();
        entry.Run?.Invoke();
    } };

    private void ScheduleCard()
    {
        if (preview || disposed || model.IsEnding) return;
        calm.Stop();
        succeededAt = DateTimeOffset.UtcNow;
        calm.Start();
    }

    private void TryCard()
    {
        var now = DateTimeOffset.UtcNow;
        var success = succeededAt;
        DropPending();
        if (success is null || model.IsEnding ||
            !SupportRules.MayTry(now - success.Value, model.BusyWith is not null || model.Stack is not null || model.ShowsWindow) ||
            Guide.QuietForSupport(now) || MenuIsOpen() || !DesktopQuiet.Read().Settled) return;

        var installed = store.Date(Installed);
        var picks = Total(Picks);
        var actions = Total(Actions);
        var buildDate = File.GetLastWriteTimeUtc(Environment.ProcessPath!);
        Cards.MaybeShow(Moment(now, installed, App.Version, picks, actions),
            () => Receipt(picks, actions, installed), buildDate);
    }

    internal static CardMoment Moment(DateTimeOffset now, DateTimeOffset? installed, string version, int picks, int actions) =>
        new(now, installed, version, (int)Math.Min(int.MaxValue, (long)picks + actions), picks, Calm: true)
        { SupportUsesNeeded = SupportRules.PicksNeeded };

    internal static SupportReceipt Receipt(int picks, int actions, DateTimeOffset? since)
    {
        var count = picks.ToString("N0", CultureInfo.CurrentCulture);
        var lines = new List<(string Label, string Value)>();
        if (since is { } date) lines.Add(("Since", SupportReceipt.Date(date)));
        lines.Add(("Picks from history", count));
        if (actions > 0) lines.Add(("Rule actions", actions.ToString("N0", CultureInfo.CurrentCulture)));
        lines.Add(("Price paid", "$0.00"));
        return new($"{count} picks from history.\nNone of them retyped. 🎯", lines,
            "MaccyPlus is free, open source\nand made by one person.\nTip the human behind the clipboard?",
            "I only ask after a pick from history or a rule action —\nat most 3× a year.");
    }

    private static bool MenuIsOpen()
    {
        const uint inMenu = 0x4 | 0x8 | 0x10;
        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        return GetGUIThreadInfo(0, ref info) && (info.Flags & inMenu) != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);

    private void PowerChanged(object sender, PowerModeChangedEventArgs args)
    {
        if (args.Mode is PowerModes.Suspend or PowerModes.Resume) _ = calm.Dispatcher.BeginInvoke(MakeWay);
    }

    private void SessionChanged(object sender, SessionSwitchEventArgs args)
    {
        if (args.Reason == SessionSwitchReason.SessionLock) _ = calm.Dispatcher.BeginInvoke(MakeWay);
    }

    private int Total(string key) => (int)Math.Clamp(store.Number(key) ?? 0, 0, int.MaxValue);

    private void Add(string key) => store.Set(key, Math.Min(int.MaxValue, (long)Total(key) + 1));

    private void SendUsage() => _ = Usage.SendIfDueAsync(DateTimeOffset.UtcNow, store.Date(Installed));

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (!preview)
        {
            SystemEvents.PowerModeChanged -= PowerChanged;
            SystemEvents.SessionSwitch -= SessionChanged;
        }
        hourly.Stop();
        MakeWay();
        Guide.Dispose();
        updateWindow?.Dispose();
        Updater.Dispose();
        Usage.Stop();
    }
}
