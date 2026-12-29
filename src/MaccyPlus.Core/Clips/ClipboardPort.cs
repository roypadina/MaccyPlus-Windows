namespace MaccyPlus.Core;

/// <summary>Who wrote the clipboard, when it was this app. Known by the sequence number of the own write, not by a mark others could copy.</summary>
public enum OwnWrite
{
    /// <summary>Another program.</summary>
    None,
    /// <summary>A clip picked from the history. It moves to the top; no rule runs on it.</summary>
    Picked,
    /// <summary>The new text of an action. It becomes a clip; no rule runs on it.</summary>
    ActionResult,
}

/// <summary>What can be known about the clipboard without reading any value.</summary>
/// <param name="Sequence">GetClipboardSequenceNumber.</param>
/// <param name="Formats">Names of the formats, standard ones as CF_… . Compared without case.</param>
/// <param name="SourceApp">File name of the program in front, such as chrome.exe.</param>
/// <param name="OwnerApp">File name of the program that owns the clipboard. It can differ: a background app wrote it.</param>
/// <param name="CanIncludeInHistory">null: the mark is not there. A mark that cannot be read counts as false.</param>
public sealed record ClipboardMarks(
    uint Sequence,
    IReadOnlySet<string> Formats,
    string? SourceApp,
    string? SourcePath,
    string? OwnerApp,
    bool ExcludeFromMonitors,
    bool ViewerIgnore,
    bool? CanIncludeInHistory,
    bool? CanUploadToCloud,
    OwnWrite Own)
{
    public Guid? PickedClipId { get; init; }
}

/// <summary>The Windows clipboard, on a thread of its own: another program may take 30 seconds to hand over what it copied.</summary>
public interface IClipboardPort
{
    /// <summary>Something new is on the clipboard. Raised on the UI thread.</summary>
    event Action? Changed;

    uint Sequence { get; }
    /// <summary>Stable across sequence changes proven to be rendering of this copy.</summary>
    uint CopyIdentity => Sequence;

    /// <summary>null: another program holds the clipboard.</summary>
    Task<ClipboardMarks?> Marks();

    /// <summary>
    /// The values in the wanted formats; a picture that comes without PNG is turned into one. null: another program holds the clipboard,
    /// or it changed since <paramref name="marks"/>. Never called for a copy that must be ignored.
    /// </summary>
    Task<IReadOnlyList<ClipContent>?> Read(ClipboardMarks marks, IReadOnlySet<ClipFormat> wanted);

    /// <summary>
    /// Puts all contents on the clipboard and returns the committed sequence. Null means no contents were written.
    /// <paramref name="onlyIf"/> guards the previous clipboard value, and <paramref name="stop"/> can cancel a pending write.
    /// </summary>
    Task<uint?> Write(IReadOnlyList<ClipContent> contents, OwnWrite own, bool keepLocal, uint? onlyIf = null,
        CancellationToken stop = default);

    /// <summary>Writes a picked clip and associates its history entry with the write.</summary>
    Task<uint?> WritePicked(IReadOnlyList<ClipContent> contents, Guid clipId, bool keepLocal, uint? onlyIf = null,
        CancellationToken stop = default) => Write(contents, OwnWrite.Picked, keepLocal, onlyIf, stop);

    Task Clear();
}

public enum CopyState
{
    /// <summary>Taken into the history.</summary>
    Taken,
    /// <summary>Marked private, or ignored by a setting: nothing of it was kept.</summary>
    Ignored,
    /// <summary>The clipboard is empty, holds nothing wanted, or its clip was deleted since.</summary>
    Nothing,
    /// <summary>Another program holds the clipboard.</summary>
    Unreadable,
}

/// <summary>
/// What is on the clipboard now, exactly as it was copied. Actions of a shortcut use this and never "the first clip in the list": after an
/// ignored copy that would be an older one. The contents are those of this copy, also when the history merged it with a richer clip.
/// </summary>
public sealed record CurrentCopy(
    uint Sequence,
    CopyState State,
    Guid? ClipId = null,
    IReadOnlyList<ClipContent>? Contents = null,
    string? SourceApp = null,
    string? OwnerApp = null,
    bool KeepLocal = false,
    OwnWrite Own = OwnWrite.None);
