namespace MaccyPlus.Core;

/// <summary>Who wrote the clipboard, when it was this app.</summary>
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
/// <param name="Formats">Names of the formats, standard ones as CF_… .</param>
/// <param name="SourceApp">File name of the program in front, such as chrome.exe.</param>
/// <param name="OwnerApp">File name of the program that owns the clipboard. It can differ: a background app wrote it.</param>
/// <param name="CanIncludeInHistory">null: the mark is not there.</param>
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
    OwnWrite Own);

/// <summary>The Windows clipboard. UI thread only.</summary>
public interface IClipboardPort
{
    /// <summary>null: another program holds the clipboard.</summary>
    ClipboardMarks? Marks();

    /// <summary>
    /// The values in the wanted formats; a picture that comes without PNG is turned into one. null: another program holds the clipboard,
    /// or it changed since <paramref name="marks"/>. Never called for a copy that must be ignored.
    /// </summary>
    IReadOnlyList<ClipContent>? Read(ClipboardMarks marks, IReadOnlySet<ClipFormat> wanted);

    /// <summary>Puts all contents on the clipboard with the own mark, and "not to the cloud" when <paramref name="keepLocal"/>.</summary>
    bool Write(IReadOnlyList<ClipContent> contents, OwnWrite own, bool keepLocal = false);

    void Clear();
}
