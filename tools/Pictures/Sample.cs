using System.IO;
using System.Net.Http;
using MaccyPlus.App;
using MaccyPlus.Core;
using PadinaKit;

namespace Pictures;

/// <summary>
/// The app with invented clips and rules, for pictures and tests. Nothing here touches the real clipboard, the network, a program or the
/// user's own data: every folder is a new one in the temp folder. Dispose deletes it.
/// </summary>
internal sealed class Sample : IDisposable
{
    public Sample(bool clips = true, bool rules = true, Func<uint, Task<bool>>? paste = null, Uri? feedbackEndpoint = null,
        string? offeredUpdate = null, Uri? updateFeed = null, string? updateKey = null)
    {
        Folder = Directory.CreateTempSubdirectory("maccyplus-sample").FullName;
        var app = new KitApp
        {
            Name = "MaccyPlus", Slug = KitParts.Slug, Repo = new(KitParts.Repository), Version = "2.14.0", DataFolder = Folder,
            FeedbackEndpoint = feedbackEndpoint,
            UpdateFeed = updateFeed ?? (offeredUpdate is null ? null : new Uri("http://127.0.0.1:1/appcast.xml")),
            UpdateKey = updateKey ?? "fixture"
        };
        if (offeredUpdate is not null)
        {
            var store = KitStore.For(app);
            store.Set("updates.offeredVersion", offeredUpdate);
            store.Set("updates.offeredVersionText", offeredUpdate);
        }
        Model = new(new(Folder, Clipboard, Clipboard.IsOwn, Shell, Notices, new PlainProtector(), new QuietLog())
        {
            Preview = true, Time = Time, Paste = (_, sequence) => paste?.Invoke(sequence) ?? Task.FromResult(false)
        }, app);
        if (rules) AddRules();
        if (clips) AddClips();
        // Picture mode renders synchronously, so warm the worker's results before drawing.
        WarmActions();
        Model.Settings.Changed += WarmActions;
    }

    public string Folder { get; }
    public AppModel Model { get; }
    public SampleClipboard Clipboard { get; } = new();
    public SampleShell Shell { get; } = new();
    public SampleNotices Notices { get; } = new();
    public SampleTime Time { get; } = new();

    public Clip Add(string text, string app, string? label = null, string? note = null)
    {
        var clip = Model.History.Add([ClipContent.OfText(text)], app);
        if (label is not null || note is not null) Model.History.SetLabelAndNote(clip.Id, label, note);
        Model.Actions(clip).GetAwaiter().GetResult();
        return clip;
    }

    private void WarmActions() => Task.WhenAll(Model.History.Items.Select(Model.Actions)).GetAwaiter().GetResult();

    private void AddRules() => Model.Rules.Update(list =>
    {
        list.Clear();
        list.AddRange([
            new() { Name = "Open links", Conditions = [Kind("url")], Actions = [Does("builtin.openURL"), Does("builtin.webSearch")] },
            new()
            {
                Name = "Open ticket",
                Conditions =
                [
                    new() { Provider = "builtin.regex", Params = new() { ["pattern"] = @"^[A-Z]{2,5}-\d+$" } },
                    new() { Provider = "builtin.sourceApp", Params = new() { ["bundleID"] = "msedge.exe" } },
                ],
                Actions =
                [
                    new() { Provider = "builtin.webSearch", Params = new() { ["template"] = "https://example.com/browse/{query}" }, Shortcut = "ctrl+alt+win+j" },
                    new() { Provider = "builtin.ntfy", Params = new() { ["topic"] = "sam-notes" } },
                ],
            },
            new() { Name = "Email address", Conditions = [Kind("email")], Actions = [Does("builtin.openURL"), Does("com.maccyplus.lowercase")] },
            new()
            {
                Name = "Unwrap terminal command", Enabled = false, AutoRunDefault = true,
                Conditions = [new() { Provider = "com.maccyplus.terminal-source" }, new() { Provider = "com.maccyplus.soft-wrap" }],
                Actions = [Does("com.maccyplus.unwrap")],
            },
            new() { Name = "Search selected text", Conditions = [Kind("text")], Actions = [Does("builtin.webSearch")] },
        ]);
    });

    private static RuleCondition Kind(string kind) => new() { Provider = "builtin.kind", Params = new() { ["kind"] = kind } };
    private static ActionConfig Does(string provider) => new() { Provider = provider };

    private void AddClips()
    {
        Add("שלום, נפגשים מחר בעשר ליד הכניסה הראשית", "ms-teams.exe");
        Add("#2F9E7A", "notepad.exe");
        Add("Can you send me the address again? They close at six this evening", "OUTLOOK.EXE");
        Model.History.Add([new(ClipFormat.Image, SamplePicture.Png())], "mspaint.exe");
        Add("sam.rivers@example.com", "OUTLOOK.EXE");
        Add("npm run build -- --watch", "WindowsTerminal.exe");
        Add("https://example.com/docs/getting-started", "msedge.exe");
        var query = Add("SELECT id, name FROM customers WHERE city = 'Paris' LIMIT 10;", "WindowsTerminal.exe",
            "orders-debug", "Database tool, test database. Reads only.");
        var notes = Add("Meeting notes: launch on Thursday, Sam brings the slides", "notepad.exe");
        Model.History.SetPin(notes.Id, "n");
        Model.History.SetPin(query.Id, "m");
        Add("ABC-123", "msedge.exe");
    }

    public void Dispose()
    {
        Model.Settings.Changed -= WarmActions;
        Model.Dispose();
        Directory.Delete(Folder, recursive: true);
    }
}

internal static class SamplePicture
{
    /// <summary>Six white bars on blue.</summary>
    public static byte[] Png(int width = 448, int height = 256)
    {
        var visual = new System.Windows.Media.DrawingVisual();
        using (var draw = visual.RenderOpen())
        {
            var back = new System.Windows.Media.LinearGradientBrush(System.Windows.Media.Color.FromRgb(0x12, 0xC4, 0xD8), System.Windows.Media.Color.FromRgb(0x6B, 0x7B, 0xF7), 0);
            draw.DrawRectangle(back, null, new(0, 0, width, height));
            double[] bars = [0.2, 0.45, 0.35, 0.7, 0.6];
            for (var i = 0; i < bars.Length; i++)
                draw.DrawRectangle(System.Windows.Media.Brushes.White, null,
                    new(width * (0.17 + i * 0.14), height * (0.82 - bars[i]), width * 0.09, height * bars[i]));
        }
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder { Frames = { System.Windows.Media.Imaging.BitmapFrame.Create(bitmap) } };
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}

/// <summary>A clipboard in memory. Copy() is another program.</summary>
internal sealed class SampleClipboard : IClipboardPort
{
    private ClipboardMarks marks = Marked(0, OwnWrite.None);
    public IReadOnlyList<ClipContent> Contents { get; private set; } = [];
    public bool Busy { get; set; }
    public event Action? Changed;
    public uint Sequence => marks.Sequence;
    public bool IsOwn(uint sequence) => sequence == Sequence && marks.Own != OwnWrite.None;

    public void Copy(string text, string app = "notepad.exe", bool excluded = false)
    {
        Contents = [ClipContent.OfText(text)];
        marks = Marked(Sequence + 1, OwnWrite.None) with { SourceApp = app, OwnerApp = app, ExcludeFromMonitors = excluded };
        Changed?.Invoke();
    }

    public Task<ClipboardMarks?> Marks() => Task.FromResult(Busy ? null : marks);
    public Task<IReadOnlyList<ClipContent>?> Read(ClipboardMarks from, IReadOnlySet<ClipFormat> wanted) =>
        Task.FromResult<IReadOnlyList<ClipContent>?>(Busy || from.Sequence != Sequence ? null : [.. Contents.Where(c => wanted.Contains(c.Format))]);

    public Task<uint?> Write(IReadOnlyList<ClipContent> contents, OwnWrite own, bool keepLocal, uint? onlyIf = null,
        CancellationToken stop = default)
    {
        if (stop.IsCancellationRequested || Busy || onlyIf is { } expected && expected != Sequence)
            return Task.FromResult<uint?>(null);
        Contents = contents;
        var committed = Sequence + 1;
        marks = Marked(committed, own) with { CanUploadToCloud = keepLocal ? false : null };
        Changed?.Invoke();
        return Task.FromResult<uint?>(committed);
    }

    public Task Clear()
    {
        Contents = [];
        marks = Marked(Sequence + 1, OwnWrite.None) with { Formats = new HashSet<string>() };
        Changed?.Invoke();
        return Task.CompletedTask;
    }

    private static ClipboardMarks Marked(uint sequence, OwnWrite own) =>
        new(sequence, new HashSet<string> { "CF_UNICODETEXT" }, "notepad.exe", null, "notepad.exe", false, false, null, null, own);
}

/// <summary>Starts at ten in the morning of a December day; every reading is 7 minutes later.</summary>
internal sealed class SampleTime : TimeProvider
{
    private int readings;
    public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero).AddMinutes(7 * readings++);
}

/// <summary>Writes down what would have happened.</summary>
internal sealed class SampleShell : IShell
{
    public List<string> Done { get; } = [];
    public void OpenUrl(Uri url) => Done.Add($"url {url}");
    public void OpenInApp(string fileOrUrl, string app) => Done.Add($"app {app} {fileOrUrl}");
    public string? ResolveApp(string app) => $@"C:\Program Files\Sample\{app}";
    public void OpenResolvedApp(string fileOrUrl, string app) => OpenInApp(fileOrUrl, app);
    public void Reveal(string path) => Done.Add($"reveal {path}");
    public void OpenFile(string path) => Done.Add($"file {path}");
    public Task RunCommand(string script, string text, CancellationToken stop) { Done.Add($"command {script}"); return Task.CompletedTask; }
}

internal sealed class SampleNotices : INotices
{
    public List<string> Shown { get; } = [];
    public void Show(string text) => Shown.Add(text);
    public void Beep() { }
}

/// <summary>Not encrypted: the data is invented and gone at the end.</summary>
internal sealed class PlainProtector : IProtector
{
    public byte[] Protect(byte[] plain) => [.. plain];
    public byte[] Unprotect(byte[] cipher) => [.. cipher];
}

internal sealed class QuietLog : ILog
{
    public void Info(string message) { }
    public void Error(string message) { }
}
