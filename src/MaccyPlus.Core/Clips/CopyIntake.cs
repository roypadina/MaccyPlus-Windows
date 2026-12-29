namespace MaccyPlus.Core;

public sealed class CopyIntake : IDisposable
{
    private readonly IClipboardPort clipboard;
    private readonly History history;
    private readonly SettingsStore settings;
    private readonly ILog log;
    private readonly SemaphoreSlim queue = new(1);
    private readonly uint startupSequence;
    private volatile CurrentCopy current;
    private uint? clearedSequence;
    private (uint Sequence, CopyIgnoreReason Reason)? pausedCopy;
    private (uint Sequence, AppSettings Preferences)? pause;
    private int generation;
    private bool sawNewSequence;
    private bool checkedCopy;
    private bool blockedBySettings;
    private bool disposed;

    public CopyIntake(IClipboardPort clipboard, History history, SettingsStore settings, ILog log)
    {
        this.clipboard = clipboard;
        this.history = history;
        this.settings = settings;
        this.log = log;
        startupSequence = clipboard.Sequence;
        current = new(startupSequence, CopyState.Nothing);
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
        ObservePause(clipboard.Sequence, settings.Current);
        await queue.WaitAsync();
        try
        {
            if (disposed || request != generation) return current;
            if (settings.Broken) settings.Reload();
            var startupSnapshot = !sawNewSequence && clipboard.Sequence == startupSequence;

            for (var attempt = 0; attempt < 3; attempt++)
            {
                var sequence = clipboard.Sequence;
                sawNewSequence |= sequence != startupSequence;
                if (clearedSequence == sequence) return current;
                clearedSequence = null;
                if (settings.Broken)
                {
                    blockedBySettings = true;
                    return Publish(new(sequence, CopyState.Ignored));
                }

                if (!blockedBySettings && checkedCopy && sequence == current.Sequence && current.State != CopyState.Unreadable)
                    return current;

                ObservePause(sequence, settings.Current);
                var marks = await clipboard.Marks();
                if (disposed || request != generation) return current;
                if (Moved(sequence, marks)) continue;
                if (marks is null) return Publish(new(sequence, CopyState.Unreadable));
                if (settings.Broken) continue;

                var preferences = settings.Current;
                ObservePause(sequence, preferences);
                var heldPause = pausedCopy is { } paused && paused.Sequence == sequence ? paused.Reason : (CopyIgnoreReason?)null;
                var decision = CopyFilter.Decide(marks, heldPause is { } pauseReason
                    ? preferences with { IgnoreEvents = true, IgnoreOnlyNextEvent = pauseReason == CopyIgnoreReason.NextOnly }
                    : preferences);
                if (!decision.Take)
                {
                    if (heldPause == CopyIgnoreReason.NextOnly && preferences.IgnoreEvents && preferences.IgnoreOnlyNextEvent)
                        settings.Update(latest => latest.IgnoreEvents && latest.IgnoreOnlyNextEvent
                            ? latest with { IgnoreEvents = false, IgnoreOnlyNextEvent = false } : latest);

                    var state = decision.Reason == CopyIgnoreReason.NothingWanted ? CopyState.Nothing : CopyState.Ignored;
                    if (disposed || request != generation) return current;
                    if (Moved(sequence, marks)) continue;
                    return Publish(Result(marks, state), decision.Reason);
                }

                var contents = await clipboard.Read(marks, decision.Wanted);
                if (disposed || request != generation) return current;
                if (Moved(sequence, marks) || !ReferenceEquals(preferences, settings.Current) || settings.Broken ||
                    pausedCopy?.Sequence == sequence) continue;
                if (contents is null) return Publish(Result(marks, CopyState.Unreadable));

                if (!preferences.IgnoreRegexp.IsEmpty && decision.Wanted.Any(format =>
                    format is ClipFormat.Text or ClipFormat.Rtf or ClipFormat.Html && contents.All(c => c.Format != format)))
                    return Publish(Result(marks, CopyState.Ignored), CopyIgnoreReason.Format);
                var accepted = CopyFilter.Contents(contents, preferences);
                if (Moved(sequence, marks) || settings.Broken) continue;
                if (accepted.Reason is { } reason)
                    return Publish(Result(marks, reason == CopyIgnoreReason.NothingWanted ? CopyState.Nothing : CopyState.Ignored), reason);

                var clip = history.Add(accepted.Contents, marks.SourceApp, marks.SourcePath, marks.CanUploadToCloud == false, marks.Own);
                if (disposed || request != generation) return current;
                if (Moved(sequence, marks) || settings.Broken) continue;
                if (history.Find(clip.Id) is null) return Publish(new(sequence, CopyState.Nothing));

                var result = Publish(Result(marks, CopyState.Taken) with { ClipId = clip.Id, Contents = accepted.Contents });
                if (!startupSnapshot && request == generation && ReferenceEquals(result, current)) Taken?.Invoke(result);
                return result;
            }

            return Publish(new(clipboard.Sequence, CopyState.Unreadable));
        }
        finally { queue.Release(); }
    }

    private bool Moved(uint sequence, ClipboardMarks? marks) =>
        clipboard.Sequence != sequence || (marks is not null && marks.Sequence != sequence);

    private CurrentCopy Publish(CurrentCopy result, CopyIgnoreReason? reason = null)
    {
        checkedCopy = true;
        blockedBySettings = settings.Broken;
        var changed = current != result || IgnoreReason != reason;
        IgnoreReason = reason;
        current = result;
        if (changed) Changed?.Invoke();
        return result;
    }

    private static CurrentCopy Result(ClipboardMarks marks, CopyState state) =>
        new(marks.Sequence, state, SourceApp: marks.SourceApp, OwnerApp: marks.OwnerApp,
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
        var copy = current;
        if (copy.ClipId is { } id && history.Find(id) is null)
            Publish(new(copy.Sequence, CopyState.Nothing));
    }

    private void Clearing()
    {
        generation++;
        var sequence = clipboard.Sequence;
        clearedSequence = sequence;
        Publish(new(sequence, CopyState.Nothing));
    }

    private void ObservePause(uint sequence, AppSettings preferences)
    {
        if (!preferences.IgnoreEvents || pausedCopy?.Sequence == sequence) return;
        pausedCopy = (sequence, preferences.IgnoreOnlyNextEvent ? CopyIgnoreReason.NextOnly : CopyIgnoreReason.Paused);
    }

    private void SettingsChanged()
    {
        var sequence = clipboard.Sequence;
        var preferences = settings.Current;
        if (pause is { } previous && sequence != previous.Sequence) ObservePause(sequence, previous.Preferences);
        pause = preferences.IgnoreEvents ? (pause?.Sequence ?? sequence, preferences) : null;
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
