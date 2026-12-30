using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using MaccyPlus.Core;

namespace MaccyPlus.App.Platform;

public sealed class ClipboardPort : IClipboardPort, IDisposable
{
    internal const int MaxBytes = 64 * 1024 * 1024;
    private const uint Dib = 8, UnicodeText = 13, DropFiles = 15, DibV5 = 17;
    private const string ExcludeName = "ExcludeClipboardContentFromMonitorProcessing";
    private const string IgnoreName = "Clipboard Viewer Ignore";
    private const string HistoryName = "CanIncludeInClipboardHistory";
    private const string CloudName = "CanUploadToCloudClipboard";
    private static readonly string[] StandardNames =
    [
        "", "CF_TEXT", "CF_BITMAP", "CF_METAFILEPICT", "CF_SYLK", "CF_DIF", "CF_TIFF", "CF_OEMTEXT",
        "CF_DIB", "CF_PALETTE", "CF_PENDATA", "CF_RIFF", "CF_WAVE", "CF_UNICODETEXT", "CF_ENHMETAFILE",
        "CF_HDROP", "CF_LOCALE", "CF_DIBV5",
    ];

    private readonly Dispatcher ui;
    private readonly Dispatcher worker;
    private readonly ClipboardListener listener;
    private readonly uint rtf, html, png, exclude, ignore, history, cloud, dropEffect;
    private (uint Identity, nint Window) copiedFrom;
    private sealed record WriteStamp(uint Identity, OwnWrite Kind, Guid? PickedClipId);
    private sealed record RenderStamp(uint Sequence, uint Identity, bool Open);
    private volatile RenderStamp? rendering;
    private volatile WriteStamp? lastWrite;
    private volatile bool disposed;

    public ClipboardPort(Dispatcher? ui = null)
    {
        this.ui = ui ?? Dispatcher.CurrentDispatcher;
        var ready = new TaskCompletionSource<(Dispatcher, ClipboardListener)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                using var window = new ClipboardListener(RememberSource, Notify);
                ready.SetResult((dispatcher, window));
                Dispatcher.Run();
            }
            catch (Exception e) { ready.TrySetException(e); }
        }) { IsBackground = true, Name = "MaccyPlus clipboard" };
        rtf = Register("Rich Text Format");
        html = Register("HTML Format");
        png = Register("PNG");
        exclude = Register(ExcludeName);
        ignore = Register(IgnoreName);
        history = Register(HistoryName);
        cloud = Register(CloudName);
        dropEffect = Register("Preferred DropEffect");
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        (worker, listener) = ready.Task.GetAwaiter().GetResult();
    }

    public event Action? Changed;
    public uint Sequence => GetClipboardSequenceNumber();

    public uint CopyIdentity
    {
        get
        {
            RenderStamp? stamp;
            uint sequence;
            do
            {
                stamp = rendering;
                sequence = Sequence;
            } while (!ReferenceEquals(stamp, rendering));
            return stamp is not null && (stamp.Open || stamp.Sequence == sequence) ? stamp.Identity : sequence;
        }
    }

    private void RememberSource()
    {
        var identity = CopyIdentity;
        if (copiedFrom.Identity != identity || copiedFrom.Window == 0)
            copiedFrom = (identity, DesktopNative.GetForegroundWindow());
    }

    // User32 may advance the sequence while materializing formats on this open clipboard.
    private void BeginRender() => rendering = new(Sequence, CopyIdentity, true);

    private void EndRender()
    {
        var stamp = rendering!;
        var sequence = Sequence;
        rendering = new(sequence, stamp.Identity, false);
        if (sequence != stamp.Sequence) listener.ScheduleChanged();
    }

    public bool IsOwnSequence(uint sequence) => lastWrite?.Identity == CopyIdentity &&
        Sequence == sequence && GetClipboardOwner() == listener.Handle;

    public Task<ClipboardMarks?> Marks() => OnWorker(async () =>
    {
        if (!await TryOpen()) return null;
        var front = copiedFrom.Identity == CopyIdentity && copiedFrom.Window != 0
            ? copiedFrom.Window : DesktopNative.GetForegroundWindow();
        ClipboardMarks marks;
        nint owner;
        try
        {
            BeginRender();
            marks = ReadMarks();
            owner = GetClipboardOwner();
        }
        finally { EndRender(); CloseClipboard(); }
        var source = SourceApps.ForWindow(front);
        return marks with { SourceApp = source?.FileName, SourcePath = source?.Path, OwnerApp = SourceApps.ForWindow(owner)?.FileName };
    });

    public Task<IReadOnlyList<ClipContent>?> Read(ClipboardMarks marks, IReadOnlySet<ClipFormat> wanted) =>
        OnWorker<IReadOnlyList<ClipContent>?>(async () =>
        {
            if (Private(marks) || !await TryOpen()) return null;
            Dictionary<uint, byte[]>? values;
            try
            {
                BeginRender();
                values = ReadChecked(marks, () => Sequence, ReadMarks, () => ReadValues(wanted));
            }
            finally { EndRender(); CloseClipboard(); }
            return values is null ? null : ConvertValues(values);
        });

    public Task<uint?> Write(IReadOnlyList<ClipContent> contents, OwnWrite own, bool keepLocal, uint? onlyIf = null,
        CancellationToken stop = default) =>
        Write(contents, own, keepLocal, onlyIf, stop, null);

    public Task<uint?> WritePicked(IReadOnlyList<ClipContent> contents, Guid clipId, bool keepLocal, uint? onlyIf = null,
        CancellationToken stop = default) =>
        Write(contents, OwnWrite.Picked, keepLocal, onlyIf, stop, clipId);

    private Task<uint?> Write(IReadOnlyList<ClipContent> contents, OwnWrite own, bool keepLocal, uint? onlyIf,
        CancellationToken stop, Guid? pickedClipId) =>
        OnWorker<uint?>(async () =>
        {
            var blocks = new List<(uint Format, nint Handle)>();
            try
            {
                if (stop.IsCancellationRequested || contents.Count == 0 || contents.Select(content => content.Format).Distinct().Count() != contents.Count)
                    return null;
                if (keepLocal) Add(cloud, new byte[4]);
                foreach (var content in contents.OrderBy(content => content.Format))
                {
                    if (content.Length > MaxBytes || content.Data() is not { Length: <= MaxBytes } data) return null;
                    switch (content.Format)
                    {
                        case ClipFormat.Text:
                            Add(UnicodeText, Encoding.Unicode.GetBytes(Encoding.UTF8.GetString(data) + "\0"));
                            break;
                        case ClipFormat.Rtf: Add(rtf, Terminate(data)); break;
                        case ClipFormat.Html: Add(html, Terminate(data)); break;
                        case ClipFormat.Image:
                            var raster = ClipboardImage.ReadPng(data);
                            var (v5, classic) = ClipboardImage.EncodeDibs(raster.Width, raster.Height, raster.Pixels);
                            Add(png, data);
                            Add(DibV5, v5);
                            Add(Dib, classic);
                            break;
                        case ClipFormat.Files:
                            Add(DropFiles, ClipboardFiles.Encode(JsonSerializer.Deserialize<string[]>(data) ?? []));
                            Add(dropEffect, new byte[] { 1, 0, 0, 0 });
                            break;
                        default: return null;
                    }
                }
                if (stop.IsCancellationRequested || !await TryOpen()) return null;
                uint committedSequence;
                try
                {
                    if (stop.IsCancellationRequested || (onlyIf is { } number && Sequence != number) || !EmptyClipboard()) return null;
                    lastWrite = null;
                    for (var i = 0; i < blocks.Count; i++)
                    {
                        var (format, handle) = blocks[i];
                        if (SetClipboardData(format, handle) == 0)
                        {
                            EmptyClipboard();
                            return null;
                        }
                        blocks[i] = (format, 0); // Windows owns this allocation now.
                    }
                    committedSequence = Sequence;
                    lastWrite = new(committedSequence, own, pickedClipId);
                }
                finally { CloseClipboard(); }
                // Closing can synthesize formats. Record the final number only while our window is still the owner.
                var closedSequence = Sequence;
                if (GetClipboardOwner() == listener.Handle)
                {
                    committedSequence = closedSequence;
                    lastWrite = new(committedSequence, own, pickedClipId);
                }
                return committedSequence;
            }
            catch (Exception e) when (e is ArgumentException or InvalidDataException or JsonException or
                NotSupportedException or FileFormatException or ExternalException or Win32Exception)
            {
                return null;
            }
            finally
            {
                foreach (var (_, handle) in blocks)
                    if (handle != 0) GlobalFree(handle);
            }

            void Add(uint format, byte[] bytes)
            {
                if (bytes.Length is 0 or > MaxBytes) throw new InvalidDataException("Invalid clipboard format size.");
                var memory = GlobalAlloc(0x0042, (nuint)bytes.Length); // movable, zero-initialized
                if (memory == 0) throw new Win32Exception();
                blocks.Add((format, memory));
                var address = GlobalLock(memory);
                if (address == 0) throw new Win32Exception();
                try { Marshal.Copy(bytes, 0, address, bytes.Length); }
                finally { GlobalUnlock(memory); }
            }
        });

    public Task Clear() => OnWorker(async () =>
    {
        if (!await TryOpen()) throw new InvalidOperationException("The clipboard is busy.");
        try
        {
            if (!EmptyClipboard()) throw new Win32Exception();
            lastWrite = null;
        }
        finally { CloseClipboard(); }
        return true;
    });

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        // A delayed-render owner can hold the worker inside User32. Do not wait on the UI thread.
        worker.BeginInvokeShutdown(DispatcherPriority.Send);
    }

    private Task<T> OnWorker<T>(Func<Task<T>> action)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        return worker.InvokeAsync(action).Task.Unwrap();
    }

    private void Notify()
    {
        if (!disposed) ui.BeginInvoke(() => { if (!disposed) Changed?.Invoke(); });
    }

    private async Task<bool> TryOpen()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (OpenClipboard(listener.Handle)) return true;
            if (attempt != 2) await Task.Delay(25);
        }
        return false;
    }

    private ClipboardMarks ReadMarks()
    {
        var formats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<uint>();
        for (uint id = 0; (id = EnumClipboardFormats(id)) != 0;)
        {
            ids.Add(id);
            if (id < StandardNames.Length) formats.Add(StandardNames[id]);
            else if (DisplayFormatName(id) is { } display) formats.Add(display);
            else
            {
                var name = new StringBuilder(256);
                if (GetClipboardFormatName(id, name, name.Capacity) != 0) formats.Add(name.ToString());
            }
        }

        var excluded = HasFormat(exclude);
        var viewerIgnore = HasFormat(ignore);
        var canInclude = Mark(history);
        var canUpload = Mark(cloud);
        var sequence = Sequence;
        // The number alone is no proof of a new copy: a program can add a format to our clip without emptying it.
        // Emptying takes the ownership from our window.
        var own = GetClipboardOwner() == listener.Handle ? lastWrite : null;
        return new(sequence, formats, null, null, null, excluded, viewerIgnore, canInclude, canUpload, own?.Kind ?? OwnWrite.None)
        {
            PickedClipId = own?.PickedClipId,
        };

        bool HasFormat(uint id) => ids.Contains(id) || IsClipboardFormatAvailable(id);

        bool? Mark(uint id)
        {
            if (!HasFormat(id)) return null;
            // An unreadable DWORD must never grant permission.
            return ReadGlobal(id, dword: true) is { } bytes && BitConverter.ToUInt32(bytes) != 0;
        }
    }

    private static bool Private(ClipboardMarks marks) =>
        marks.ExcludeFromMonitors || marks.ViewerIgnore || marks.CanIncludeInHistory == false;

    // The caller keeps the clipboard open throughout. A new sequence inside this scope can only be rendering.
    internal static T? ReadChecked<T>(ClipboardMarks expected, Func<uint> sequence, Func<ClipboardMarks> marks, Func<T> read)
        where T : class
    {
        if (Private(expected) || sequence() != expected.Sequence) return null;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var current = marks();
            if (Private(current) || current.CanIncludeInHistory != expected.CanIncludeInHistory ||
                current.CanUploadToCloud != expected.CanUploadToCloud || current.Own != expected.Own ||
                (attempt == 0 && !current.Formats.SetEquals(expected.Formats)))
                return null;
            var result = read();
            if (sequence() == current.Sequence) return result;
        }
        return null;
    }

    private Dictionary<uint, byte[]> ReadValues(IReadOnlySet<ClipFormat> wanted)
    {
        var values = new Dictionary<uint, byte[]>();
        if (wanted.Contains(ClipFormat.Text)) Take(UnicodeText);
        if (wanted.Contains(ClipFormat.Rtf)) Take(rtf);
        if (wanted.Contains(ClipFormat.Html)) Take(html);
        if (wanted.Contains(ClipFormat.Files)) Take(DropFiles);
        if (wanted.Contains(ClipFormat.Image))
        {
            if (IsClipboardFormatAvailable(png) && ReadGlobal(png) is { } image && ClipboardImage.PngLength(image) is var length && length > 0)
                values.Add(png, length == image.Length ? image : image[..length]);
            else
            {
                Take(DibV5);
                Take(Dib);
            }
        }
        return values;

        void Take(uint format)
        {
            if (IsClipboardFormatAvailable(format) && ReadGlobal(format) is { } bytes) values.Add(format, bytes);
        }
    }

    private List<ClipContent> ConvertValues(Dictionary<uint, byte[]> values)
    {
        List<ClipContent> result = [];
        if (values.TryGetValue(UnicodeText, out var text))
        {
            var length = 0;
            while (length + 1 < text.Length && (text[length] != 0 || text[length + 1] != 0)) length += 2;
            if (length + 1 < text.Length)
            {
                var decoded = Encoding.Unicode.GetString(text, 0, length);
                if (Encoding.UTF8.GetByteCount(decoded) <= MaxBytes) result.Add(ClipContent.OfText(decoded));
            }
        }
        if (values.TryGetValue(rtf, out var rich)) result.Add(new(ClipFormat.Rtf, Unterminate(rich)));
        if (values.TryGetValue(html, out var markup)) result.Add(new(ClipFormat.Html, Unterminate(markup)));
        if (values.TryGetValue(DropFiles, out var drop) && ClipboardFiles.Decode(drop) is { } files)
        {
            var encoded = JsonSerializer.SerializeToUtf8Bytes(files);
            if (encoded.Length <= MaxBytes) result.Add(new(ClipFormat.Files, encoded));
        }
        if (values.TryGetValue(png, out var image))
            result.Add(new(ClipFormat.Image, image));
        else
        {
            var raster = Decode(DibV5) ?? Decode(Dib);
            if (raster is { } bitmap && ClipboardImage.ToPng(bitmap) is { } converted)
                result.Add(new(ClipFormat.Image, converted));
        }
        return result;

        ClipboardImage.Raster? Decode(uint format) => values.TryGetValue(format, out var bytes) ? ClipboardImage.DecodeDib(bytes) : null;
    }

    private static byte[] Terminate(byte[] data) => data.Length > 0 && data[^1] == 0 ? data : [.. data, 0];
    private static byte[] Unterminate(byte[] data)
    {
        var end = data.AsSpan().LastIndexOfAnyExcept((byte)0) + 1;
        return end == data.Length ? data : data[..end];
    }

    private static byte[]? ReadGlobal(uint format, bool dword = false)
    {
        var memory = GetClipboardData(format);
        if (memory == 0) return null;
        var size = GlobalSize(memory);
        if (size == 0 || size > MaxBytes || (dword && size < 4)) return null;
        var address = GlobalLock(memory);
        if (address == 0) return null;
        try
        {
            var data = new byte[dword ? 4 : (int)size];
            Marshal.Copy(address, data, 0, data.Length);
            return data;
        }
        finally { GlobalUnlock(memory); }
    }

    private static string? DisplayFormatName(uint format) => format switch
    {
        0x80 => "CF_OWNERDISPLAY",
        0x81 => "CF_DSPTEXT",
        0x82 => "CF_DSPBITMAP",
        0x83 => "CF_DSPMETAFILEPICT",
        0x8e => "CF_DSPENHMETAFILE",
        _ => null,
    };

    private static uint Register(string name) => RegisterClipboardFormat(name) is var id && id != 0 ? id : throw new Win32Exception();

    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern nint GetClipboardOwner();
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool OpenClipboard(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern uint EnumClipboardFormats(uint format);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClipboardFormatName(uint format, StringBuilder name, int capacity);
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format, nint memory);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint memory);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint memory);
}
