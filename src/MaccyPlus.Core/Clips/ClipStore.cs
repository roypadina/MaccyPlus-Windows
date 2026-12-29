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
    private bool reportedDeleteFailure;
    private bool unknownActivePayloads;

    public bool Unavailable { get; private set; }
    public event Action? WriteFailed;
    public event Action? DeleteFailed;

    internal Action<string>? BeforeStep { get; set; }

    /// <summary>Bytes occupied by clip and payload files in the active history folder.</summary>
    public long Size
    {
        get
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
            unknownActivePayloads = false;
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

            unknownActivePayloads = unreadable;
            foreach (var file in damaged)
                if (!ArchiveDamaged(file)) unknownActivePayloads = true;
            RetryDeletions();
            Sweep();
            return clips;
        }
    }

    public bool Save(Clip clip) => Write(() => SaveClip(clip, metadataOnly: false));
    public bool SaveMetadata(Clip clip) => Write(() => SaveClip(clip, metadataOnly: true));
    internal bool SavePin(Clip clip, string? pin, int order) =>
        Write(() => SaveClip(clip, metadataOnly: true, (pin, order)));

    internal bool IsSaved(Guid id)
    {
        lock (gate) return stored.ContainsKey(id);
    }

    public IReadOnlySet<Guid> Delete(IEnumerable<Guid> ids) => Delete(ids, out _);

    internal IReadOnlySet<Guid> Delete(IEnumerable<Guid> ids, out HashSet<Guid> removedFromHistory)
    {
        removedFromHistory = [];
        lock (gate)
        {
            if (!loaded) Load();
            var deleted = new HashSet<Guid>();
            foreach (var id in ids)
            {
                try
                {
                    if (stored.TryGetValue(id, out var clip))
                    {
                        if (Unavailable) throw new IOException();
                        // Keep the payload list until deletion is complete, even across a restart.
                        var pending = clip.Path + ".deleting";
                        try
                        {
                            if ((File.GetAttributes(clip.Path!) & FileAttributes.Directory) != 0) throw new IOException();
                            File.Move(clip.Path!, pending);
                        }
                        catch (FileNotFoundException) when (!File.Exists(pending))
                        {
                            AtomicFile.Write(pending, protector.Protect(JsonSerializer.SerializeToUtf8Bytes(clip)));
                        }
                        stored.Remove(id);
                        removedFromHistory.Add(id);
                        FinishDeletion(pending, clip);
                    }
                    else
                    {
                        FinishPendingDeletion(Path.Combine(folder, $"{id:N}.clip.deleting"));
                        removedFromHistory.Add(id);
                    }
                    deleted.Add(id);
                }
                catch (Exception ex) when (IsStorageError(ex) || ex is CryptographicException or JsonException)
                {
                    ReportDeleteFailure(ex);
                }
            }
            return deleted;
        }
    }

    private void FinishDeletion(string path, StoredClip clip)
    {
        RemovePayloads(clip.Contents, []);
        File.Delete(path);
    }

    private void FinishPendingDeletion(string path)
    {
        byte[] bytes;
        try { bytes = File.ReadAllBytes(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return; }
        if (Unavailable) throw new IOException();
        var clip = JsonSerializer.Deserialize<StoredClip>(protector.Unprotect(bytes));
        var fileName = Path.GetFileNameWithoutExtension(Path.GetFileNameWithoutExtension(path));
        if (clip is null || clip.Id == Guid.Empty || !string.Equals(fileName, clip.Id.ToString("N"), StringComparison.OrdinalIgnoreCase) ||
            stored.ContainsKey(clip.Id) ||
            clip.Contents is not { Length: > 0 } || clip.Contents.Any(content => content is null ||
                content.Name is { } name && !IsPayloadName(name)))
            throw new InvalidDataException();
        FinishDeletion(path, clip);
    }

    private void RetryDeletions()
    {
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*.clip.deleting"))
            {
                try { FinishPendingDeletion(path); }
                catch (Exception ex) when (IsStorageError(ex) || ex is CryptographicException or JsonException)
                {
                    unknownActivePayloads = true;
                    ReportDeleteFailure(ex);
                }
            }
        }
        catch (Exception ex) when (IsStorageError(ex)) { ReportDeleteFailure(ex); }
    }

    /// <summary>The user cleared everything: files that could not be read hold copied text too.</summary>
    public void DeleteDamaged()
    {
        lock (gate)
        {
            if (!loaded) Load();
            if (Unavailable) return;
            try
            {
                if (Directory.Exists(DamagedFolder)) Directory.Delete(DamagedFolder, recursive: true);
                if (Directory.Exists(folder)) RetryDeletions();
                Sweep(deleting: true);
            }
            catch (Exception ex) when (IsStorageError(ex)) { ReportDeleteFailure(ex); }
        }
    }

    private bool Write(Action action)
    {
        lock (gate)
        {
            if (!loaded) Load();
            if (Unavailable) return false;
            try { action(); return true; }
            catch (Exception ex) when (IsStorageError(ex) || ex is CryptographicException)
            {
                ReportWriteFailure(ex);
                return false;
            }
        }
    }

    private void SaveClip(Clip clip, bool metadataOnly, (string? Pin, int Order)? pin = null)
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
        if (pin is { } change) record = record with { Pin = change.Pin, PinOrder = change.Order };
        BeforeStep?.Invoke("clip");
        AtomicFile.Write(path, protector.Protect(JsonSerializer.SerializeToUtf8Bytes(record)));
        stored[clip.Id] = record;

        try
        {
            BeforeStep?.Invoke("cleanup");
            RemovePayloads(oldContents, contents);
        }
        catch (Exception ex) when (IsStorageError(ex)) { ReportWriteFailure(ex); }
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

    private string DamagedFolder => Path.Combine(folder, "damaged");

    private bool ArchiveDamaged(string path)
    {
        try
        {
            Directory.CreateDirectory(DamagedFolder);
            File.Move(path, Path.Combine(DamagedFolder, $"{Guid.NewGuid():N}.clip"));
            log.Error("A damaged history file was preserved.");
            return true;
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            log.Error($"A damaged history file could not be moved ({ex.GetType().Name}).");
            return false;
        }
    }

    private void Sweep(bool deleting = false)
    {
        var referenced = stored.Values.SelectMany(item => item.Contents).Select(c => c.Name).ToHashSet();
        try
        {
            var keepPayloads = unknownActivePayloads || HasDamagedMetadata();
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                var name = Path.GetFileName(file);
                if ((!keepPayloads && IsPayloadName(name) && !referenced.Contains(name)) ||
                    (name.EndsWith(".tmp", StringComparison.Ordinal) && Guid.TryParseExact(name[..^4], "N", out _)))
                    File.Delete(file);
            }
        }
        catch (Exception ex) when (IsStorageError(ex))
        {
            if (ex is DirectoryNotFoundException && !Directory.Exists(folder)) return;
            if (deleting) ReportDeleteFailure(ex);
            log.Error($"History cleanup failed ({ex.GetType().Name}).");
        }
    }

    private bool HasDamagedMetadata()
    {
        try { return Directory.EnumerateFiles(DamagedFolder, "*.clip").Any(); }
        catch (DirectoryNotFoundException) { return false; }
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

    private void ReportDeleteFailure(Exception ex)
    {
        if (reportedDeleteFailure) return;
        reportedDeleteFailure = true;
        log.Error($"History data could not be deleted ({ex.GetType().Name}).");
        DeleteFailed?.Invoke();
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
