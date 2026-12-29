using System.Globalization;

namespace MaccyPlus.Core;

/// <summary>Mutate history on the UI thread. Items are returned in display order.</summary>
public sealed class History : IDisposable
{
    private const string PinLetters = "bcdefghijklmnoprstuxy";
    private readonly ClipStore store;
    private readonly SettingsStore settings;
    private readonly TimeProvider time;
    private readonly ILog log;
    private readonly List<Clip> items;
    private AppSettings lastSettings;

    public History(ClipStore store, SettingsStore settings, TimeProvider time, ILog log)
    {
        this.store = store;
        this.settings = settings;
        this.time = time;
        this.log = log;
        lastSettings = settings.Current;
        items = [.. store.Load().OrderBy(clip => clip.LastCopiedAt).ThenBy(clip => clip.Id)];
        if (!settings.Broken) Limit();
        settings.Changed += SettingsChanged;
    }

    public event Action? Changed;
    internal event Action? Clearing;

    public IReadOnlyList<Clip> Items => settings.Current.PinTo == PinTo.Top
        ? [.. Pinned(), .. Unpinned()]
        : [.. Unpinned(), .. Pinned()];

    public Clip? Latest => items.AsEnumerable().Reverse().MaxBy(clip => clip.LastCopiedAt);
    public IReadOnlyList<string> AvailablePins => SupportedPins(settings.Current)
        .Where(pin => items.All(clip => clip.Pin != pin)).ToArray();

    public static IReadOnlyList<string> SupportedPins(AppSettings settings)
    {
        var reserved = new[] { settings.PinShortcut, settings.DeleteShortcut, settings.TogglePreviewShortcut }
            .Select(shortcut => shortcut?.Split('+').Last().Trim().ToLowerInvariant()).ToHashSet();
        return PinLetters.Select(letter => letter.ToString()).Where(pin => !reserved.Contains(pin)).ToArray();
    }

    public Clip? Find(Guid id) => items.Find(clip => clip.Id == id);

    public Clip Add(IReadOnlyList<ClipContent> contents, string? app = null, string? path = null,
        bool keepLocal = false, OwnWrite own = OwnWrite.None)
    {
        var now = time.GetUtcNow();
        bool committed;
        var clip = Pinned().Concat(Unpinned()).FirstOrDefault(existing => contents.Count > 0 &&
            contents.All(content => existing.Contents.Any(old => old.Format == content.Format && old.Hash == content.Hash)));
        if (clip is not null)
        {
            clip.LastCopiedAt = now;
            if (clip.Copies < int.MaxValue) clip.Copies++;
            clip.KeepLocal |= keepLocal;
            // The Mac retains the original source when richer contents win.
            if (own == OwnWrite.None && clip.SourceApp is null)
            {
                clip.SourceApp = app;
                clip.SourcePath = path;
            }
            items.Remove(clip);
            items.Add(clip);
            committed = store.SaveMetadata(clip);
        }
        else
        {
            if (contents.Count == 0) throw new ArgumentException("A clip needs contents.", nameof(contents));
            clip = new Clip
            {
                Contents = Array.AsReadOnly(contents.ToArray()), SourceApp = app, SourcePath = path,
                FirstCopiedAt = now, LastCopiedAt = now, KeepLocal = keepLocal,
                Title = ClipText.Title(contents, settings.Current.ShowSpecialSymbols)
            };
            items.Add(clip);
            committed = store.Save(clip);
        }
        Limit(clip.Id, committed);
        Changed?.Invoke();
        return clip;
    }

    public bool TogglePin(Guid id)
    {
        var clip = Find(id);
        return clip is not null && SetPin(id, clip.IsPinned ? null : AvailablePins.FirstOrDefault() ?? "");
    }

    public bool SetPin(Guid id, string? pin)
    {
        var clip = Find(id);
        pin = pin?.ToLowerInvariant();
        if (clip is null || clip.Pin == pin) return false;
        if (pin is { Length: > 0 } && !AvailablePins.Contains(pin)) return false;

        if (!clip.IsPinned && pin is not null)
        {
            var last = Pinned().LastOrDefault();
            if (last?.PinOrder == int.MaxValue)
            {
                SavePinOrder(Pinned().ToList());
                last = Pinned().LastOrDefault();
            }
            clip.PinOrder = (last?.PinOrder ?? -1) + 1;
        }
        clip.Pin = pin;
        store.SaveMetadata(clip);
        Limit();
        Changed?.Invoke();
        return true;
    }

    /// <summary>Move a pinned clip to a zero-based position in the pinned section.</summary>
    public bool MovePin(Guid id, int index)
    {
        var pins = Pinned().ToList();
        var old = pins.FindIndex(clip => clip.Id == id);
        if (old == -1 || index < 0 || index >= pins.Count || old == index) return false;
        var clip = pins[old];
        pins.RemoveAt(old);
        pins.Insert(index, clip);
        SavePinOrder(pins);
        Changed?.Invoke();
        return true;
    }

    public bool Delete(Guid id) => Delete([id]);

    public bool Delete(IEnumerable<Guid> ids)
    {
        var requested = ids.ToHashSet();
        var present = items.Where(clip => requested.Contains(clip.Id)).Select(clip => clip.Id).ToHashSet();
        var (removed, complete) = Remove(present);
        if (removed > 0) Changed?.Invoke();
        return complete > 0 && complete == present.Count;
    }

    public void Clear()
    {
        Clearing?.Invoke();
        Delete(items.Where(clip => !clip.IsPinned).Select(clip => clip.Id));
    }

    public void ClearAll()
    {
        Clearing?.Invoke();
        Delete(items.Select(clip => clip.Id));
        store.DeleteDamaged();
    }

    public bool MoveToTop(Guid id) => Edit(id, clip =>
    {
        clip.LastCopiedAt = time.GetUtcNow();
        items.Remove(clip);
        items.Add(clip);
        return true;
    });

    public bool SetTitle(Guid id, string title) => Edit(id, clip =>
    {
        clip.Title = CleanTitle(title);
        return true;
    });

    public bool SetImageText(Guid id, string text) => Edit(id, clip =>
    {
        if (clip.Title.Length != 0 || clip.Content(ClipFormat.Image) is null) return false;
        clip.Title = ClipText.FormatTitle(text, settings.Current.ShowSpecialSymbols);
        return true;
    });

    public bool SetLabelAndNote(Guid id, string? label, string? note)
    {
        label = OptionalText(label);
        if (!ValidLabel(label)) return false;
        return Edit(id, clip =>
        {
            clip.Label = label;
            clip.Note = OptionalText(note);
            return true;
        });
    }

    public bool UpdateClip(Guid id, string title, string? label, string? note, string? pin, string? replacementText)
    {
        var clip = Find(id);
        label = OptionalText(label);
        pin = pin?.ToLowerInvariant();
        if (clip is null || !ValidLabel(label) || pin != clip.Pin && pin is { Length: > 0 } && !AvailablePins.Contains(pin))
            return false;
        if (replacementText is not null && clip.Contents.Any(c => c.Format is ClipFormat.Image or ClipFormat.Files))
            return false;

        var updated = new Clip
        {
            Id = clip.Id, Title = CleanTitle(title), Label = label, Note = OptionalText(note), Pin = pin,
            SourceApp = clip.SourceApp, SourcePath = clip.SourcePath, KeepLocal = clip.KeepLocal,
            FirstCopiedAt = clip.FirstCopiedAt, LastCopiedAt = clip.LastCopiedAt, Copies = clip.Copies, PinOrder = clip.PinOrder,
            Contents = replacementText is null ? clip.Contents : Array.AsReadOnly(new[] { ClipContent.OfText(replacementText) })
        };
        if (updated.Title == clip.Title && updated.Label == clip.Label && updated.Note == clip.Note && updated.Pin == clip.Pin &&
            replacementText is null) return true;
        var saved = replacementText is null ? store.SaveMetadata(updated) : store.Save(updated);
        if (!saved && store.IsSaved(id)) return false;

        (clip.Title, clip.Label, clip.Note, clip.Pin, clip.Contents) =
            (updated.Title, updated.Label, updated.Note, updated.Pin, updated.Contents);
        Changed?.Invoke();
        return true;
    }

    private static string CleanTitle(string title) => ClipText.Shorten(title, 1000).Replace("\uFFFC", "", StringComparison.Ordinal);

    private static string? OptionalText(string? text) => text?.Trim() is { Length: > 0 } trimmed ? trimmed : null;

    private static bool ValidLabel(string? label) => label is null ||
        (label.AsSpan().IndexOfAny("\r\n\v\f\u0085\u2028\u2029") < 0 && new StringInfo(label).LengthInTextElements <= 60);

    private bool Edit(Guid id, Func<Clip, bool> edit)
    {
        var clip = Find(id);
        if (clip is null || !edit(clip)) return false;
        store.SaveMetadata(clip);
        Changed?.Invoke();
        return true;
    }

    private (int Removed, int Complete) Remove(HashSet<Guid> ids)
    {
        if (ids.Count == 0) return default;
        var deleted = store.Delete(ids, out var removed);
        return (items.RemoveAll(clip => removed.Contains(clip.Id)), deleted.Count);
    }

    private IEnumerable<Clip> Pinned() => items.Where(clip => clip.IsPinned).OrderBy(clip => clip.PinOrder);

    private IEnumerable<Clip> Unpinned()
    {
        var unpinned = items.AsEnumerable().Reverse().Where(clip => !clip.IsPinned);
        return settings.Current.SortBy switch
        {
            SortBy.FirstCopiedAt => unpinned.OrderByDescending(clip => clip.FirstCopiedAt),
            SortBy.NumberOfCopies => unpinned.OrderByDescending(clip => clip.Copies),
            _ => unpinned.OrderByDescending(clip => clip.LastCopiedAt)
        };
    }

    private void Limit(Guid? preserve = null, bool committed = true)
    {
        if (store.Unavailable || settings.Broken) return;
        var size = settings.Current.Size;
        var unpinned = Unpinned().Reverse().Select(clip => clip.Id).ToArray();
        if (unpinned.Length <= size) return;
        // A temporary clip may occupy an extra slot while the last committed history is protected.
        var byStorage = unpinned.ToLookup(store.IsSaved);
        var saved = byStorage[true];
        var temporary = byStorage[false];
        var removeSaved = saved.Where(id => id != preserve).Take(committed ? saved.Count() - size : 0);
        var room = Math.Max(temporary.Contains(preserve.GetValueOrDefault()) ? 1 : 0, size - saved.Count());
        var removeTemporary = temporary.Where(id => id != preserve).Take(temporary.Count() - room);
        Remove(removeSaved.Concat(removeTemporary).ToHashSet());
    }

    private void SavePinOrder(IReadOnlyList<Clip> pins)
    {
        for (var i = 0; i < pins.Count; i++)
        {
            if (pins[i].PinOrder == i) continue;
            pins[i].PinOrder = i;
            store.SaveMetadata(pins[i]);
        }
    }

    private void SettingsChanged()
    {
        var current = settings.Current;
        if (settings.Broken) return;
        var redraw = current.SortBy != lastSettings.SortBy || current.PinTo != lastSettings.PinTo ||
                     current.Size != lastSettings.Size || current.PasteByDefault != lastSettings.PasteByDefault ||
                     current.RemoveFormattingByDefault != lastSettings.RemoveFormattingByDefault ||
                     !SupportedPins(current).SequenceEqual(SupportedPins(lastSettings));
        if (current.ShowSpecialSymbols != lastSettings.ShowSpecialSymbols)
        {
            foreach (var clip in items.Where(clip => clip.Content(ClipFormat.Image) is null))
            {
                if (clip.Title != ClipText.Title(clip.Contents, lastSettings.ShowSpecialSymbols)) continue;
                clip.Title = ClipText.Title(clip.Contents, current.ShowSpecialSymbols);
                store.SaveMetadata(clip);
            }
            redraw = true;
        }
        lastSettings = current;
        var count = items.Count;
        Limit();
        if (count != items.Count) log.Info("History was trimmed after a settings change.");
        if (redraw || count != items.Count) Changed?.Invoke();
    }

    public void Dispose() => settings.Changed -= SettingsChanged;
}
