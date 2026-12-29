using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;

namespace MaccyPlus.Core.Tests;

public sealed class ActionEngineTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("mpw-engine-").FullName;
    private readonly Clock clock = new();
    private readonly ProviderRegistry registry = new();
    private readonly RuleStore store;
    private readonly Notices notices = new();
    private readonly List<(string, bool, uint)> writes = [];
    private CurrentCopy current = new(1, CopyState.Nothing);
    private int sent;
    private Func<PluginInput, Task<ActionOutcome>>? send;

    public ActionEngineTests()
    {
        registry.Add(new Condition());
        registry.Add(new Provider(input => { sent++; return send?.Invoke(input) ?? Task.FromResult<ActionOutcome>(new ActionOutcome.SideEffect()); }));
        store = new(folder, new RuleProtector(), new RuleLog(), watch: false);
        store.Update(rules =>
        {
            rules.Clear();
            rules.Add(new ActionRule
            {
                Conditions = [new() { Provider = "test.always" }],
                Actions = [new() { Provider = "builtin.ntfy" }],
                AutoRunDefault = true,
            });
        });
    }

    [Fact]
    public async Task ClearingPreventsADefaultShortcutFromStartingAfterItsConditionReturns()
    {
        var engine = Engine();
        var condition = new PendingCondition();
        registry.Add(condition);
        store.Update(rules => rules[0] = rules[0] with { Conditions = [new() { Provider = "test.pending" }] });
        current = Copy(1, "sample");
        var run = engine.RunDefaultForCurrent();
        await condition.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        engine.CancelPending();
        condition.Result.SetResult(true);
        await run;
        Assert.Equal(0, sent);
        Assert.Empty(notices.Messages);
    }

    [Fact]
    public async Task AManuallySentLargeImageIsComparedByPixels()
    {
        var engine = Engine();
        await engine.Run(store.Rules[0].Actions[0], Image(1, CompressionLevel.Fastest, width: 5000, height: 4001));
        await engine.NewCopy(Image(2, CompressionLevel.SmallestSize, width: 5000, height: 4001));
        Assert.Equal(1, sent);
    }

    [Fact]
    public async Task OwnWritesNtfyOwnerAndEquivalentLineEndingsAreSkipped()
    {
        var engine = Engine();
        await engine.NewCopy(Copy(1, "first") with { Own = OwnWrite.Picked });
        await engine.NewCopy(Copy(2, "first") with { Own = OwnWrite.ActionResult });
        await engine.NewCopy(Copy(3, "first") with { KeepLocal = true });
        await engine.NewCopy(Copy(4, "a\r\nb") with { OwnerApp = "NtfyBar.exe" });
        await engine.NewCopy(Copy(5, "a\nb") with { SourceApp = "editor.exe" });
        Assert.Equal(0, sent);
        clock.Now += TimeSpan.FromMinutes(10);
        await engine.NewCopy(Copy(6, "a\nb"));
        await engine.NewCopy(Copy(7, "a\r\nb"));
        Assert.Equal(1, sent);
    }

    [Fact]
    public async Task ImagePixelsAreComparedAcrossEncodings()
    {
        var engine = Engine();
        await engine.NewCopy(Image(1, CompressionLevel.NoCompression) with { OwnerApp = "NtfyBar.exe" });
        await engine.NewCopy(Image(2, CompressionLevel.SmallestSize));
        Assert.Equal(0, sent);
        clock.Now += TimeSpan.FromMinutes(10);
        await engine.NewCopy(Image(3, CompressionLevel.SmallestSize));
        Assert.Equal(1, sent);
    }

    [Fact]
    public async Task ImageFallbackAppliesOnlyToEqualDimensions()
    {
        var engine = Engine();
        var unreadable = Image(1, CompressionLevel.Fastest, width: 3, invalid: true);
        await engine.Run(store.Rules[0].Actions[0], unreadable);
        await engine.NewCopy(Image(2, CompressionLevel.SmallestSize, width: 3));
        await engine.NewCopy(Image(3, CompressionLevel.SmallestSize, width: 4));
        Assert.Equal(2, sent);
    }

    [Fact]
    public async Task InterlacedAndSequentialScanlinesHaveTheSameIdentity()
    {
        var engine = Engine();
        static byte Pixel(int x, int y) => (byte)((x * 7 + y * 13) % 256);
        await engine.Run(store.Rules[0].Actions[0], Image(1, CompressionLevel.Fastest, 4103, 19, pixel: Pixel));
        await engine.NewCopy(Image(2, CompressionLevel.SmallestSize, 4103, 19, interlaced: true, pixel: Pixel));
        Assert.Equal(1, sent);
        await engine.NewCopy(Image(3, CompressionLevel.SmallestSize, 4103, 19, pixel: (x, y) => (byte)(Pixel(x, y) ^ 1)));
        Assert.Equal(2, sent);
    }

    [Fact]
    public async Task ClearingLetsAnActiveRequestFinishWithoutStartingTheNextFile()
    {
        using var handler = new WaitingSend();
        using var http = new HttpClient(handler);
        var ntfyRegistry = new ProviderRegistry();
        ntfyRegistry.Add(new NtfyProvider(http, new Secrets(new RuleProtector()), notices, new(new FileProbe()),
            openFile: _ => new MemoryStream("sample"u8.ToArray())));
        var engine = new ActionEngine(store, ntfyRegistry, new TestShell(), notices, new RuleLog(), clock,
            () => Task.FromResult(current), (_, _, _, _) => Task.FromResult(false), _ => "");
        var config = new ActionConfig
        {
            Provider = "builtin.ntfy",
            Params = new() { ["server"] = "https://example.test", ["topic"] = "sample" },
        };
        var run = engine.Run(config, new CurrentCopy(1, CopyState.Taken,
            Contents: [ClipContent.OfFiles([@"C:\Samples\first.txt", @"C:\Samples\second.txt"])]));
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        engine.CancelPending();
        Assert.False(handler.RequestToken.IsCancellationRequested);
        handler.Complete.SetResult();
        await run;
        Assert.Equal(1, handler.Requests);
        Assert.Empty(notices.Messages);
    }

    [Fact]
    public async Task AnUnrelatedSmallImageIsSentAfterReceivingALargeImage()
    {
        var engine = Engine();
        var received = Image(1, CompressionLevel.Fastest, width: 5000, height: 4001) with { OwnerApp = "NtfyBar.exe" };
        var reencoded = Image(3, CompressionLevel.SmallestSize, width: 5000, height: 4001);
        Assert.NotEqual(received.Contents![0].Hash, reencoded.Contents![0].Hash);
        await engine.NewCopy(received);
        await engine.NewCopy(Image(2, CompressionLevel.SmallestSize));
        await engine.NewCopy(reencoded);
        Assert.Equal(1, sent);
        clock.Now += TimeSpan.FromMinutes(10);
        await engine.NewCopy(reencoded with { Sequence = 4 });
        Assert.Equal(2, sent);
    }

    [Fact]
    public async Task ClearingCancelsAutomaticMatchesAndDiscardsManualReplacements()
    {
        var engine = Engine();
        var condition = new PendingCondition();
        registry.Add(condition);
        store.Update(rules => rules[0] = rules[0] with { Conditions = [new() { Provider = "test.pending" }] });
        var auto = engine.NewCopy(Copy(1, "example"));
        await condition.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        engine.CancelPending();
        condition.Result.SetResult(true);
        await auto;
        Assert.Equal(0, sent);

        var pending = new TaskCompletionSource<ActionOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        send = _ => pending.Task;
        current = Copy(2, "manual");
        var manual = engine.Run(store.Rules[0].Actions[0], current);
        Assert.Equal(1, sent);
        engine.CancelPending();
        pending.SetResult(new ActionOutcome.Replace("late result"));
        await manual;
        Assert.Empty(writes);
        Assert.Empty(notices.Messages);
    }

    [Fact]
    public async Task DifferentCopiesProceedConcurrentlyAndFailedSendCanBeRetried()
    {
        var engine = Engine();
        var pending = new TaskCompletionSource<ActionOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        send = input => input.Text == "one" ? pending.Task : Task.FromResult<ActionOutcome>(new ActionOutcome.SideEffect());
        var first = engine.NewCopy(Copy(1, "one"));
        await engine.NewCopy(Copy(2, "two"));
        await engine.NewCopy(Copy(3, "one"));
        Assert.Equal(2, sent);
        pending.SetException(new ActionException("Could not send"));
        await first;
        send = null;
        await engine.NewCopy(Copy(4, "one"));
        Assert.Equal(3, sent);
        Assert.Equal(1, notices.Beeps);
    }

    [Fact]
    public async Task ShortcutUsesOnlyCurrentCopyAndSendsEvenAfterAutomaticSend()
    {
        var engine = Engine();
        current = Copy(1, "one");
        await engine.NewCopy(current);
        await engine.RunActionForCurrent(store.Rules[0].Actions[0].Id);
        Assert.Equal(2, sent);
        current = current with { State = CopyState.Ignored };
        await engine.RunDefaultForCurrent();
        Assert.Equal(2, sent);
        Assert.Contains("The last copy was marked private or is ignored, so nothing was done", notices.Messages);
    }

    [Fact]
    public async Task ManualSendAlsoSuppressesALaterAutomaticEcho()
    {
        var engine = Engine();
        current = Copy(1, "example");
        await engine.RunDefaultForCurrent();
        await engine.NewCopy(Copy(2, "example"));
        Assert.Equal(1, sent);
        await engine.RunDefaultForCurrent();
        Assert.Equal(2, sent);
    }

    [Fact]
    public async Task ReplacementUsesOriginalSequenceAndKeepLocal()
    {
        var engine = Engine();
        var pending = new TaskCompletionSource<ActionOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        send = _ => pending.Task;
        current = Copy(8, "old") with { KeepLocal = true };
        var run = engine.RunDefaultForCurrent();
        current = Copy(9, "new");
        pending.SetResult(new ActionOutcome.Replace("replacement"));
        await run;
        Assert.Equal(new[] { ("replacement", true, 8u) }, writes);
    }

    [Fact]
    public async Task EmptyConditionsNeverMatchAndOnlyOneAutoRuleRuns()
    {
        var engine = Engine();
        store.Update(rules =>
        {
            var rule = rules[0];
            rules.Insert(0, rule with { Id = Guid.NewGuid(), Conditions = [], Actions = [new() { Provider = "builtin.ntfy" }] });
            rules.Add(rule with { Id = Guid.NewGuid(), Actions = [new() { Provider = "builtin.ntfy" }] });
        });
        current = Copy(1, "one");
        await engine.NewCopy(current);
        Assert.Equal(1, sent);
        var clip = new Clip { Contents = current.Contents! };
        Assert.Equal(2, (await engine.Matching(clip)).Count);
        Assert.Single(await engine.Resolve(clip));
    }

    [Fact]
    public async Task RemovingARuleWhileItsConditionWaitsPreventsTheAutomaticSend()
    {
        var condition = new PendingCondition();
        registry.Add(condition);
        store.Update(rules => rules[0] = rules[0] with { Conditions = [new() { Provider = "test.pending" }] });
        var run = Engine().NewCopy(Copy(1, "example"));
        await condition.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        store.Update(rules => rules.Clear());
        condition.Result.SetResult(true);
        await run;
        Assert.Equal(0, sent);
    }

    [Fact]
    public async Task ActionChecksTheTimestampEvenWithNoWatcherOrPoke()
    {
        using var before = new RuleStore(folder, new RuleProtector(), new RuleLog(), watch: false);
        var engine = Engine(before);
        store.Update(rules => rules.Clear());
        File.SetLastWriteTimeUtc(Path.Combine(folder, "rules.json"), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        await engine.NewCopy(Copy(1, "sample"));
        Assert.Equal(0, sent);
        Assert.Empty(before.Rules);
    }

    private sealed class PendingCondition : IConditionProvider
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ProviderDescriptor Descriptor { get; } = new("test.pending", "Pending", "", null, ProviderKind.Condition,
            ProviderEngine.Native, [], [], new(SourceKind.Builtin));

        public ValueTask<bool> Evaluate(PluginInput input, JsonObject parameters, CancellationToken stop = default)
        {
            Started.SetResult();
            return new(Result.Task);
        }
    }

    private ActionEngine Engine(RuleStore? rules = null) => new(rules ?? store, registry, new TestShell(), notices, new RuleLog(), clock,
        () => Task.FromResult(current), (text, keepLocal, seq, _) =>
        {
            writes.Add((text, keepLocal, seq));
            return Task.FromResult(seq == current.Sequence);
        }, contents => Encoding.UTF8.GetString(contents[0].Data()!));

    private static CurrentCopy Copy(uint sequence, string text) => new(sequence, CopyState.Taken, Contents: [ClipContent.OfText(text)]);

    private static CurrentCopy Image(uint sequence, CompressionLevel compression, int width = 1, int height = 1,
        bool invalid = false, bool interlaced = false, Func<int, int, byte>? pixel = null)
    {
        using var png = new MemoryStream();
        png.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        byte[] header = [0, 0, 0, 0, 0, 0, 0, 0, 8, 0, 0, 0, 0];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        if (interlaced) header[12] = 1;
        Chunk("IHDR", header);
        using var bytes = new MemoryStream();
        var row = new byte[width + 1];
        if (invalid) row[0] = 5;
        (int X, int Y, int Dx, int Dy)[] passes = interlaced
            ? [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)]
            : [(0, 0, 1, 1)];
        using (var zlib = new ZLibStream(bytes, compression, leaveOpen: true))
        {
            foreach (var (startX, startY, dx, dy) in passes)
            {
                var count = (width - startX + dx - 1) / dx;
                if (count <= 0) continue;
                for (var y = startY; y < height; y += dy)
                {
                    if (pixel is not null)
                        for (var x = 0; x < count; x++) row[x + 1] = pixel(startX + x * dx, y);
                    zlib.Write(row.AsSpan(0, count + 1));
                }
            }
        }
        Chunk("IDAT", bytes.ToArray());
        Chunk("IEND", []);
        return new(sequence, CopyState.Taken, Contents: [new ClipContent(ClipFormat.Image, png.ToArray())]);

        void Chunk(string name, byte[] payload)
        {
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length, payload.Length);
            var type = Encoding.ASCII.GetBytes(name);
            png.Write(length);
            png.Write(type);
            png.Write(payload);
            var crc = uint.MaxValue;
            foreach (var b in type.Concat(payload))
            {
                crc ^= b;
                for (var i = 0; i < 8; i++) crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xedb88320u : 0);
            }
            BinaryPrimitives.WriteUInt32BigEndian(length, ~crc);
            png.Write(length);
        }
    }

    public void Dispose() => Directory.Delete(folder, recursive: true);

    private sealed class Condition : IConditionProvider
    {
        public ProviderDescriptor Descriptor { get; } = new("test.always", "Always", "", null, ProviderKind.Condition,
            ProviderEngine.Native, [], [], new(SourceKind.Builtin));
        public ValueTask<bool> Evaluate(PluginInput input, JsonObject parameters, CancellationToken stop = default) => new(true);
    }

    private sealed class Provider(Func<PluginInput, Task<ActionOutcome>> send) : IActionProvider
    {
        public ProviderDescriptor Descriptor { get; } = NtfyProvider.Info;
        public Task<ActionOutcome> Run(PluginInput input, JsonObject parameters, CancellationToken stop = default) => send(input);
    }

    private sealed class FileProbe : IPathProbe
    {
        public bool IsFixedDrive(string root) => root == @"C:\";
        public FileAttributes? Attributes(string path) =>
            path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? FileAttributes.Normal : FileAttributes.Directory;
    }

    private sealed class WaitingSend : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Complete { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken RequestToken { get; private set; }
        public int Requests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            RequestToken = cancellationToken;
            Started.TrySetResult();
            await Complete.Task.WaitAsync(cancellationToken);
            return new(System.Net.HttpStatusCode.OK);
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}

internal sealed class Notices : INotices
{
    public int Beeps { get; private set; }
    public List<string> Messages { get; } = [];
    public void Show(string text) => Messages.Add(text);
    public void Beep() => Beeps++;
}

internal sealed class TestShell : IShell
{
    public List<string> Opened { get; } = [];
    public List<(string Script, string Input)> Commands { get; } = [];
    public string ResolvedApp { get; set; } = @"C:\Apps\example.exe";
    public string? ResolveApp(string app) => ResolvedApp;
    public List<string> ResolvedLaunches { get; } = [];
    public void OpenResolvedApp(string fileOrUrl, string app)
    {
        Opened.Add(fileOrUrl);
        ResolvedLaunches.Add(app);
    }
    public void OpenUrl(Uri url) => Opened.Add(url.OriginalString);
    public void OpenInApp(string fileOrUrl, string app) => Opened.Add(fileOrUrl);
    public void Reveal(string path) => Opened.Add(path);
    public void OpenFile(string path) => Opened.Add(path);
    public Task RunCommand(string script, string text, CancellationToken stop) { Commands.Add((script, text)); return Task.CompletedTask; }
}
