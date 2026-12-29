using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MaccyPlus.Core;

/// <summary>
/// What a clip can hold. The bytes: Text = UTF-8, Rtf = as copied, Html = the Windows "HTML Format" bytes with their header,
/// Image = PNG, Files = a UTF-8 JSON array of full paths.
/// </summary>
public enum ClipFormat { Text, Rtf, Html, Image, Files }

/// <summary>One format of a clip. Big ones are read from disk when somebody asks.</summary>
public sealed class ClipContent
{
    private readonly byte[]? data;
    private readonly Func<byte[]?>? load;

    public ClipContent(ClipFormat format, byte[] data)
    {
        (Format, this.data, Length) = (format, data, data.Length);
        Hash = Convert.ToHexStringLower(SHA256.HashData(data));
    }

    public ClipContent(ClipFormat format, string hash, long length, Func<byte[]?> load) =>
        (Format, Hash, Length, this.load) = (format, hash, length, load);

    public ClipFormat Format { get; }
    public string Hash { get; }
    public long Length { get; }

    /// <summary>null: the stored bytes are gone or damaged.</summary>
    public byte[]? Data() => data ?? load!();

    public static ClipContent OfText(string text) => new(ClipFormat.Text, Encoding.UTF8.GetBytes(text));
    public static ClipContent OfFiles(IEnumerable<string> paths) => new(ClipFormat.Files, JsonSerializer.SerializeToUtf8Bytes(paths));
}

/// <summary>One entry of the history. Changed on the UI thread only, through <c>History</c>.</summary>
public sealed class Clip
{
    /// <summary>Stays the same when the value is copied again.</summary>
    public Guid Id { get; init; } = Guid.NewGuid();
    public required IReadOnlyList<ClipContent> Contents { get; set; }
    /// <summary>File name of the program that was in front, such as <c>chrome.exe</c>.</summary>
    public string? SourceApp { get; set; }
    /// <summary>Its full path, for the icon.</summary>
    public string? SourcePath { get; set; }
    public DateTimeOffset FirstCopiedAt { get; set; }
    public DateTimeOffset LastCopiedAt { get; set; }
    public int Copies { get; set; } = 1;
    /// <summary>The key of a pinned clip ("b"), null when it is not pinned.</summary>
    public string? Pin { get; set; }
    public int PinOrder { get; set; }
    public string Title { get; set; } = "";
    public string? Label { get; set; }
    public string? Note { get; set; }
    /// <summary>The copying app said "not to the cloud" (CanUploadToCloudClipboard = 0): no rule runs by itself on it.</summary>
    public bool KeepLocal { get; set; }

    public bool IsPinned => Pin is not null;
    public ClipContent? Content(ClipFormat format) => Contents.FirstOrDefault(c => c.Format == format);
}
