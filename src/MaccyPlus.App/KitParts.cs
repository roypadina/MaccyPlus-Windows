using System.Windows;
using System.Windows.Threading;
using MaccyPlus.Core;
using PadinaDesign;
using PadinaKit;

namespace MaccyPlus.App;

/// <summary>Updates, guide, reports, cards and usage data: the shared kit with this app's words.</summary>
internal sealed class KitParts : IDisposable
{
    public const string Slug = "maccyplus-windows", Repository = "https://github.com/roypadina/MaccyPlus-Windows";
    public const string SupporterNote = "Tipped on Ko-fi? Add your Ko-fi name and your request goes to the front of my queue.";
    internal const int Build = 1;
    private const string Installed = "installedAt", Picks = "picks", Actions = "actions", Welcome = "didShowWelcome";

    private readonly AppModel model;
    private readonly KitStore store;
    private readonly DispatcherTimer hourly = new() { Interval = TimeSpan.FromHours(1) };
    private readonly DispatcherTimer calm = new() { Interval = TimeSpan.FromSeconds(5) };
    private UpdateWindow? updateWindow;
    private bool disposed;

    public KitParts(AppModel model, bool preview, KitApp? pictureApp)
    {
        this.model = model;
        App = pictureApp ?? KitApp.From(typeof(KitParts).Assembly, "MaccyPlus", Slug, Repository, model.DataFolder);
        store = preview ? new KitStore(null) : KitStore.For(App);
        Updater = new(App, store, UpdateWindow.Host(Application.Current, () => model.BusyWith ?? Cards?.Report.BusyWith, model.FinishWork, model.Quit));
        Usage = new(App, store, Build, () => Updater.ForUsageData, KitApps.UninstallKeys, appSettings: () => UsageFacts.Settings(model));
        Guide = new(App, store, new(GuidePages.Tour, GuidePages.News, () => model.ShowsWindow || model.BusyWith is not null));
        Guide.OpenedByUser += news => Usage.Count(news ? UsageCounter.WhatsNewOpened : UsageCounter.GuideOpened);
        Cards = new(App, store, Usage, new("https://ko-fi.com/roypadina"), Build, () => UsageFacts.Diagnostics(model), supporterNote: SupporterNote);
        if (!preview) Cards.Report.KeepDraft();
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

    public async Task Begin(StartOptions options, bool ranBefore)
    {
        var now = DateTimeOffset.UtcNow;
        if (store.Date(Installed) is null) store.Set(Installed, now);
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
    {
        Add(Picks);
        Usage.Count("picks");
        calm.Stop();
        calm.Start();
    }

    /// <summary>"ruleActions" or "ruleActionFailed".</summary>
    public void CountAction(string name)
    {
        Usage.Count(name);
        if (name == "ruleActions") Add(Actions);
        else calm.Stop();
    }

    public void PopupClosed() { }

    /// <summary>The user is doing something: no card now.</summary>
    public void MakeWay()
    {
        calm.Stop();
        Cards.Close();
    }

    public PDMenuEntry UpdateEntry() => UpdateMenu.Entry(Updater);
    public IEnumerable<PDMenuEntry> GuideEntries() => Guide.MenuEntries();
    public IEnumerable<PDMenuEntry> ReportEntries() => ContactMenu.Entries(Cards.Report);

    // Part G: the rules and words of the Mac's SupportPrompt.swift.
    private void TryCard() => calm.Stop();

    private void Add(string key) => store.Set(key, Math.Min(int.MaxValue, (store.Number(key) ?? 0) + 1));

    private void SendUsage() => _ = Usage.SendIfDueAsync(DateTimeOffset.UtcNow, store.Date(Installed));

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        hourly.Stop();
        MakeWay();
        Guide.Dispose();
        updateWindow?.Dispose();
        Updater.Dispose();
        Usage.Stop();
    }
}
