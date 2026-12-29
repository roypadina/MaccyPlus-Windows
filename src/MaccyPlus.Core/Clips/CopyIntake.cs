namespace MaccyPlus.Core;

/// <summary>Intake and its settings and history callbacks run on the thread that owns history.</summary>
public sealed class CopyIntake : IDisposable
{
    private readonly IClipboardPort clipboard;
    private readonly History history;
    private readonly SettingsStore settings;
    private readonly ILog log;
    private readonly SemaphoreSlim queue = new(1);
    private readonly uint startupIdentity;
    private volatile CurrentCopy current;
    private uint? handledIdentity;
    private int generation;
    private bool disposed;

    private sealed record Pause(uint ArmedAt, bool OnlyNext);
    private Pause? pause;
    private (uint Identity, Pause Pause)? pausedCopy;

    public CopyIntake(IClipboardPort clipboard, History history, SettingsStore settings, ILog log)
    {
        this.clipboard = clipboard;
        this.history = history;
        this.settings = settings;
        this.log = log;
        startupIdentity = clipboard.CopyIdentity;
        current = new(clipboard.Sequence, CopyState.Nothing);
        SettingsChanged();
        clipboard.Changed += ClipboardChanged;
        settings.Changed += SettingsChanged;
        history.Clearing += Clearing;
        history.Changed += HistoryChanged;
    }

    public CurrentCopy Current => current;
    public CopyIgnoreReason? IgnoreReason { get; private set; }
    public event Action? Changed;
    /// <summary>A copy observed after startup was taken into history.</summary>
    public event Action<CurrentCopy>? Taken;

    public async Task<CurrentCopy> TakeIn()
    {
        var request = generation;
        RememberPause(clipboard.CopyIdentity);
        await queue.WaitAsync();
        try
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                if (Stopped(request)) return current;
                settings.ReloadIfChanged();
                if (Stopped(request)) return current;
                var sequence = clipboard.Sequence;
                var identity = clipboard.CopyIdentity;
                if (settings.Broken && (handledIdentity != identity || current.State == CopyState.Taken))
                    return Publish(identity, new(sequence, CopyState.Ignored), retry: handledIdentity != identity);
                var previous = AlreadySeen(identity, sequence);
                if (previous is not null) return previous;

                RememberPause(identity);
                var marks = await clipboard.Marks();
                if (Stopped(request)) return current;
                settings.ReloadIfChanged();
                if (Stopped(request)) return current;
                sequence = clipboard.Sequence;
                if (clipboard.CopyIdentity != identity || settings.Broken) continue;
                if (marks is null) return Publish(identity, new(sequence, CopyState.Unreadable), retry: true);

                var preferences = settings.Current;
                var decision = Decide(identity, marks, preferences);
                if (decision.Reason is { } reason)
                    return Ignore(request, identity, sequence, marks, reason);

                var contents = await clipboard.Read(marks, decision.Wanted);
                while (history.WritesPending) await history.WaitForWrites();
                if (Stopped(request)) return current;
                settings.ReloadIfChanged();
                if (Stopped(request)) return current;
                if (!CanKeep(identity, preferences)) continue;
                var accepted = Inspect(contents, decision, preferences);
                settings.ReloadIfChanged();
                if (Stopped(request)) return current;
                sequence = clipboard.Sequence;
                if (!CanKeep(identity, preferences)) continue;

                return Keep(request, identity, sequence, marks, accepted);
            }

            return Publish(clipboard.CopyIdentity, new(clipboard.Sequence, CopyState.Unreadable), retry: true);
        }
        finally { queue.Release(); }
    }

    private CurrentCopy? AlreadySeen(uint identity, uint sequence)
    {
        if (handledIdentity != identity) return null;
        return current.Sequence == sequence ? current : Publish(identity, current with { Sequence = sequence }, IgnoreReason);
    }

    private CopyDecision Decide(uint identity, ClipboardMarks marks, AppSettings preferences)
    {
        RememberPause(identity);
        return CopyFilter.Decide(marks, pausedCopy is { } held && held.Identity == identity
            ? preferences with { IgnoreEvents = true, IgnoreOnlyNextEvent = held.Pause.OnlyNext }
            : preferences);
    }

    private CurrentCopy Ignore(int request, uint identity, uint sequence, ClipboardMarks marks, CopyIgnoreReason reason)
    {
        if (marks.Formats.Count > 0 && pausedCopy is { } held && held.Identity == identity &&
            held.Pause.OnlyNext && ReferenceEquals(held.Pause, pause))
        {
            pause = null;
            if (!settings.Update(latest => latest.IgnoreEvents && latest.IgnoreOnlyNextEvent
                ? latest with { IgnoreEvents = false, IgnoreOnlyNextEvent = false } : latest))
                SettingsChanged();
        }
        return Stopped(request) ? current : Publish(identity, Result(sequence, marks, IgnoredState(reason)), reason);
    }

    private bool CanKeep(uint identity, AppSettings preferences) =>
        clipboard.CopyIdentity == identity && !settings.Broken &&
        ReferenceEquals(preferences, settings.Current) && pausedCopy?.Identity != identity;

    private static FilteredCopy? Inspect(IReadOnlyList<ClipContent>? contents, CopyDecision decision, AppSettings preferences)
    {
        if (contents is null) return null;
        if (!preferences.IgnoreRegexp.IsEmpty && decision.Wanted.Any(format =>
            format is ClipFormat.Text or ClipFormat.Rtf or ClipFormat.Html && contents.All(c => c.Format != format)))
            return new([], CopyIgnoreReason.Format);
        return CopyFilter.Contents(contents, preferences);
    }

    private CurrentCopy Keep(int request, uint identity, uint sequence, ClipboardMarks marks, FilteredCopy? accepted)
    {
        if (marks.PickedClipId is { } picked && history.Find(picked) is null)
            return Publish(identity, Result(sequence, marks, CopyState.Nothing));
        if (accepted is null) return Publish(identity, Result(sequence, marks, CopyState.Unreadable), retry: true);
        if (accepted.Reason is { } reason)
            return Publish(identity, Result(sequence, marks, IgnoredState(reason)), reason);

        var clip = history.Add(accepted.Contents, marks.SourceApp, marks.SourcePath, marks.CanUploadToCloud == false, marks.Own);
        if (Stopped(request)) return current;
        if (clipboard.CopyIdentity != identity || history.Find(clip.Id) is null)
            return Publish(identity, Result(sequence, marks, CopyState.Nothing));

        var result = Publish(identity, Result(sequence, marks, CopyState.Taken) with { ClipId = clip.Id, Contents = accepted.Contents });
        if (identity != startupIdentity && !Stopped(request) && ReferenceEquals(result, current)) Taken?.Invoke(result);
        return result;
    }

    private bool Stopped(int request) => disposed || request != generation;

    private static CopyState IgnoredState(CopyIgnoreReason reason) =>
        reason == CopyIgnoreReason.NothingWanted ? CopyState.Nothing : CopyState.Ignored;

    private CurrentCopy Publish(uint identity, CurrentCopy result, CopyIgnoreReason? reason = null, bool retry = false)
    {
        handledIdentity = retry ? null : identity;
        var changed = current != result || IgnoreReason != reason;
        IgnoreReason = reason;
        current = result;
        if (changed) Changed?.Invoke();
        return result;
    }

    private static CurrentCopy Result(uint sequence, ClipboardMarks marks, CopyState state) =>
        new(sequence, state, SourceApp: marks.SourceApp, OwnerApp: marks.OwnerApp,
            KeepLocal: marks.CanUploadToCloud == false, Own: marks.Own);

    private async void ClipboardChanged()
    {
        try { await TakeIn(); }
        catch (Exception ex)
        {
            log.Error($"Clipboard intake failed ({ex.GetType().Name}).");
        }
    }

    private void HistoryChanged()
    {
        if (handledIdentity is { } identity && current.ClipId is { } id && history.Find(id) is null)
            Publish(identity, new(current.Sequence, CopyState.Nothing));
    }

    private void Clearing()
    {
        generation++;
        Publish(clipboard.CopyIdentity, new(clipboard.Sequence, CopyState.Nothing));
    }

    private void RememberPause(uint identity)
    {
        if (pause is { } active && (!active.OnlyNext || identity != active.ArmedAt))
            pausedCopy = (identity, active);
    }

    private void SettingsChanged()
    {
        var preferences = settings.Current;
        if (preferences.IgnoreEvents && pause?.OnlyNext == preferences.IgnoreOnlyNextEvent) return;

        var identity = clipboard.CopyIdentity;
        RememberPause(identity);
        pause = preferences.IgnoreEvents ? new(identity, preferences.IgnoreOnlyNextEvent) : null;
        RememberPause(identity);
    }

    public void Dispose()
    {
        disposed = true;
        clipboard.Changed -= ClipboardChanged;
        settings.Changed -= SettingsChanged;
        history.Clearing -= Clearing;
        history.Changed -= HistoryChanged;
    }
}
