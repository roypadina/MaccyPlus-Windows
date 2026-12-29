namespace MaccyPlus.Core;

public sealed class CopyIntake : IDisposable
{
    private readonly IClipboardPort clipboard;
    private readonly History history;
    private readonly SettingsStore settings;
    private readonly ILog log;
    private readonly SemaphoreSlim queue = new(1);
    private volatile CurrentCopy current = new(0, CopyState.Nothing);
    private bool checkedCopy;
    private bool blockedBySettings;
    private bool disposed;

    public CopyIntake(IClipboardPort clipboard, History history, SettingsStore settings, ILog log)
    {
        this.clipboard = clipboard;
        this.history = history;
        this.settings = settings;
        this.log = log;
        current = new(clipboard.Sequence, CopyState.Nothing);
        clipboard.Changed += ClipboardChanged;
        history.Changed += HistoryChanged;
    }

    public CurrentCopy Current => current;
    public CopyIgnoreReason? IgnoreReason { get; private set; }
    public event Action<CurrentCopy>? Taken;

    public async Task<CurrentCopy> TakeIn()
    {
        await queue.WaitAsync();
        try
        {
            if (disposed) return current;
            if (settings.Broken) settings.Reload();

            for (var attempt = 0; attempt < 3; attempt++)
            {
                var sequence = clipboard.Sequence;
                if (settings.Broken)
                {
                    blockedBySettings = true;
                    return Publish(new(sequence, CopyState.Ignored));
                }

                if (!blockedBySettings && checkedCopy && sequence == current.Sequence && current.State != CopyState.Unreadable)
                    return current;

                var marks = await clipboard.Marks();
                if (disposed) return current;
                if (Moved(sequence, marks)) continue;
                if (marks is null) return Publish(new(sequence, CopyState.Unreadable));
                if (settings.Broken) continue;

                var preferences = settings.Current;
                var decision = CopyFilter.Decide(marks, preferences);
                if (!decision.Take)
                {
                    if (preferences.IgnoreEvents && preferences.IgnoreOnlyNextEvent)
                        settings.Update(latest => latest.IgnoreEvents && latest.IgnoreOnlyNextEvent
                            ? latest with { IgnoreEvents = false, IgnoreOnlyNextEvent = false } : latest);

                    var state = decision.Reason == CopyIgnoreReason.NothingWanted ? CopyState.Nothing : CopyState.Ignored;
                    if (Moved(sequence, marks)) continue;
                    return Publish(Result(marks, state), decision.Reason);
                }

                var contents = await clipboard.Read(marks, decision.Wanted);
                if (disposed) return current;
                if (Moved(sequence, marks) || !ReferenceEquals(preferences, settings.Current) || settings.Broken) continue;
                if (contents is null) return Publish(Result(marks, CopyState.Unreadable));

                var accepted = CopyFilter.Contents(contents, preferences);
                if (Moved(sequence, marks) || settings.Broken) continue;
                if (accepted.Reason is { } reason)
                    return Publish(Result(marks, reason == CopyIgnoreReason.NothingWanted ? CopyState.Nothing : CopyState.Ignored), reason);

                var clip = history.Add(accepted.Contents, marks.SourceApp, marks.SourcePath, marks.CanUploadToCloud == false, marks.Own);
                if (Moved(sequence, marks) || settings.Broken) continue;
                if (history.Find(clip.Id) is null) return Publish(new(sequence, CopyState.Nothing));

                var result = Publish(Result(marks, CopyState.Taken) with { ClipId = clip.Id, Contents = accepted.Contents });
                Taken?.Invoke(result);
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
        IgnoreReason = reason;
        current = result;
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
            current = new(copy.Sequence, CopyState.Nothing);
    }

    public void Dispose()
    {
        disposed = true;
        clipboard.Changed -= ClipboardChanged;
        history.Changed -= HistoryChanged;
    }
}
