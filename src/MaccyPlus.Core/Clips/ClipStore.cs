using System.Security.Cryptography;
using System.Text.Json;

namespace MaccyPlus.Core;

/// <summary>Per-user encrypted history. The clip file is the commit point for its payloads.</summary>
public sealed class ClipStore(string folder, IProtector protector, ILog log)
{
    private const int InlineLimit = 64 * 1024;
    private readonly object gate = new();
    private readonly Dictionary<Guid, StoredClip> stored = [];
    private bool loaded;
    private bool reportedFailure;

    public bool Unavailable { get; private set; }
    public event Action? WriteFailed;

    internal Action<string>? BeforeStep { get; set; }

    /// <summary>Bytes occupied by clip and payload files in the active history folder.</summary>
    public long Size
    {
        get
        {
            lock (gate)
            {
                try
                {
                    return new DirectoryInfo(folder).EnumerateFiles()
                        .Where(file => file.Extension is ".clip" or ".data")
                        .Sum(file => file.Length);
                }
                catch (Exception ex) when (IsStorageError(ex)) { return 0; }
            }
        }
    }

    public IReadOnlyList<Clip> Load()
    {
        lock (gate)
        {
            stored.Clear();
            var clips = new List<Clip>();
            var damaged = new List<string>();
            var decryptFailures = 0;
            var unreadable = false;
            loaded = true;
            Unavailable = false;
            string[] files;
            try { files = Directory.GetFiles(folder, "*.clip"); }
            catch (DirectoryNotFoundException) { return []; }
            catch (Exception ex) when (IsStorageError(ex))
            {
                Unavailable = true;
                log.Error($"History could not be listed ({ex.GetType().Name}).");
                return [];
            }

            foreach (var file in files)
            {
                try
                {
                    var record = JsonSerializer.Deserialize<StoredClip>(protector.Unprotect(File.ReadAllBytes(file)));
                    if (record is null || record.Id == Guid.Empty || record.Copies < 1 || record.Title is null ||
                        !Guid.TryParse(Path.GetFileNameWithoutExtension(file), out var id) || id != record.Id ||
                        record.Contents is not { Length: > 0 } || stored.ContainsKey(id))
                        throw new InvalidDataException();
                    var clip = record.ToClip(record.Contents.Select(LoadContent).ToArray());
                    clips.Add(clip);
                    stored.Add(id, record with { Path = file });
                }
                catch (CryptographicException)
                {
                    decryptFailures++;
                    damaged.Add(file);
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException or FormatException)
                {
                    damaged.Add(file);
                }
                catch (Exception ex) when (IsStorageError(ex))
                {
                    unreadable = true;
                    log.Error($"History file could not be read ({ex.GetType().Name}).");
                }
            }

            Unavailable = files.Length >= 4 ? decryptFailures > files.Length / 2 :
                files.Length > 0 && decryptFailures == files.Length;
            if (Unavailable)
            {
                log.Error("History is unavailable. The files have been preserved.");
                return clips;
            }

            foreach (var file in damaged) ArchiveDamaged(file);
            if (!unreadable && damaged.Count == 0) Sweep();
            return clips;
        }
    }

    public void Save(Clip clip) => Write(() => SaveClip(clip, metadataOnly: false));
    public void SaveMetadata(Clip clip) => Write(() => SaveClip(clip, metadataOnly: true));

    public void Delete(IEnumerable<Guid> ids) => Write(() =>
    {
        Exception? failure = null;
        foreach (var id in ids)
        {
            if (!stored.TryGetValue(id, out var clip)) continue;
            try
            {
                File.Delete(clip.Path!);
                stored.Remove(id);
                RemovePayloads(clip.Contents, []);
            }
            catch (Exception ex) when (IsStorageError(ex)) { failure ??= ex; }
        }
        if (failure is not null) ReportWriteFailure(failure);
    });

    /// <summary>The user cleared everything: files that could not be read hold copied text too.</summary>
    public void DeleteDamaged() => Write(() =>
    {
        var damaged = Path.Combine(folder, "damaged");
        if (Directory.Exists(damaged)) Directory.Delete(damaged, recursive: true);
    });

    private void Write(Action action)
    {
        lock (gate)
        {
            if (!loaded) Load();
            if (Unavailable) return;
            try { action(); }
            catch (Exception ex) when (IsStorageError(ex) || ex is CryptographicException)
            {
                ReportWriteFailure(ex);
            }
        }
    }

    private void SaveClip(Clip clip, bool metadataOnly)
    {
        Directory.CreateDirectory(folder);
        stored.TryGetValue(clip.Id, out var previous);
        var oldContents = previous?.Contents ?? [];
        var contents = new List<StoredContent>();
        foreach (var content in clip.Contents)
        {
            var old = oldContents.FirstOrDefault(item => item.Format == content.Format &&
                item.Hash == content.Hash && item.Length == content.Length);
            // A full save writes fresh payloads for freshly supplied bytes.
            if (old is not null && (metadataOnly || old.Name is null || ReferenceEquals(old.LoadedContent, content)))
            {
                contents.Add(old);
                continue;
            }

            var bytes = content.Data();
            if (bytes is null || !Valid(bytes, content.Hash, content.Length)) throw new InvalidDataException();
            if (bytes.Length <= InlineLimit)
            {
                contents.Add(new(content.Format, content.Hash, content.Length, bytes, null));
                continue;
            }
            BeforeStep?.Invoke("contents");
            var name = $"{Guid.NewGuid():N}.data";
            AtomicFile.Write(Path.Combine(folder, name), protector.Protect(bytes));
            contents.Add(new(content.Format, content.Hash, content.Length, null, name));
        }
        var path = previous?.Path ?? Path.Combine(folder, $"{clip.Id:N}.clip");
        var record = StoredClip.From(clip, contents.ToArray(), path);
        BeforeStep?.Invoke("clip");
        AtomicFile.Write(path, protector.Protect(JsonSerializer.SerializeToUtf8Bytes(record)));
        stored[clip.Id] = record;

        BeforeStep?.Invoke("cleanup");
        RemovePayloads(oldContents, contents);
    }

    private ClipContent LoadContent(StoredContent content)
    {
        if (content is null || !Enum.IsDefined(content.Format) || content.Length < 0 ||
            content.Hash is not { Length: 64 } || !content.Hash.All(Uri.IsHexDigit))
            throw new InvalidDataException();

        if (content.Name is null)
        {
            if (content.Bytes is null || content.Length > InlineLimit || !Valid(content.Bytes, content.Hash, content.Length))
                throw new InvalidDataException();
            return new(content.Format, content.Bytes);
        }

        if (content.Bytes is not null || content.Length <= InlineLimit || !IsPayloadName(content.Name))
            throw new InvalidDataException();
        var lazy = new ClipContent(content.Format, content.Hash, content.Length, () => ReadPayload(content));
        content.LoadedContent = lazy;
        return lazy;
    }

    private byte[]? ReadPayload(StoredContent content)
    {
        try
        {
            var bytes = protector.Unprotect(File.ReadAllBytes(Path.Combine(folder, content.Name!)));
            if (Valid(bytes, content.Hash, content.Length)) return bytes;
            log.Error("History payload failed validation.");
        }
        catch (Exception ex) when (IsStorageError(ex) || ex is CryptographicException)
        {
            log.Error($"History payload could not be read ({ex.GetType().Name}).");
        }
        return null;
    }

    private void ArchiveDamaged(string path)
    {
        try
        {
            var damaged = Path.Combine(folder, "damaged");
            Directory.CreateDirectory(damaged);
            File.Move(path, Path.Combine(damaged, $"{Guid.NewGuid():N}.clip"));
            log.Error("A damaged history file was preserved.");
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            log.Error($"A damaged history file could not be moved ({ex.GetType().Name}).");
        }
    }

    private void Sweep()
    {
        var referenced = stored.Values.SelectMany(item => item.Contents).Select(c => c.Name).ToHashSet();
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                var name = Path.GetFileName(file);
                if ((IsPayloadName(name) && !referenced.Contains(name)) ||
                    (name.EndsWith(".tmp", StringComparison.Ordinal) && Guid.TryParseExact(name[..^4], "N", out _)))
                    File.Delete(file);
            }
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            log.Error($"History cleanup failed ({ex.GetType().Name}).");
        }
    }

    private void RemovePayloads(IEnumerable<StoredContent> previous, IReadOnlyCollection<StoredContent> current)
    {
        foreach (var content in previous)
            if (content.Name is { } name && !current.Any(item => item.Name == name))
                File.Delete(Path.Combine(folder, name));
    }

    private void ReportWriteFailure(Exception ex)
    {
        if (reportedFailure) return;
        reportedFailure = true;
        log.Error($"History could not be written ({ex.GetType().Name}).");
        WriteFailed?.Invoke();
    }

    private static bool IsStorageError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException;

    private static bool IsPayloadName(string name) =>
        name.EndsWith(".data", StringComparison.Ordinal) && Guid.TryParseExact(name[..^5], "N", out _);

    private static bool Valid(byte[] bytes, string hash, long length) =>
        bytes.LongLength == length && Convert.ToHexStringLower(SHA256.HashData(bytes)) == hash;

    private sealed record StoredContent(ClipFormat Format, string Hash, long Length, byte[]? Bytes, string? Name)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        internal ClipContent? LoadedContent { get; set; }
    }

    private sealed record StoredClip(Guid Id, StoredContent[] Contents, string? SourceApp, string? SourcePath,
        DateTimeOffset FirstCopiedAt, DateTimeOffset LastCopiedAt, int Copies, string? Pin, int PinOrder,
        string Title, string? Label, string? Note, bool KeepLocal)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        internal string? Path { get; init; }

        internal static StoredClip From(Clip clip, StoredContent[] contents, string path) =>
            new(clip.Id, contents, clip.SourceApp, clip.SourcePath, clip.FirstCopiedAt, clip.LastCopiedAt,
                clip.Copies, clip.Pin, clip.PinOrder, clip.Title, clip.Label, clip.Note, clip.KeepLocal) { Path = path };

        internal Clip ToClip(IReadOnlyList<ClipContent> contents) => new()
        {
            Id = Id, Contents = contents, SourceApp = SourceApp, SourcePath = SourcePath,
            FirstCopiedAt = FirstCopiedAt, LastCopiedAt = LastCopiedAt, Copies = Copies,
            Pin = Pin, PinOrder = PinOrder, Title = Title, Label = Label, Note = Note, KeepLocal = KeepLocal
        };
    }
}
