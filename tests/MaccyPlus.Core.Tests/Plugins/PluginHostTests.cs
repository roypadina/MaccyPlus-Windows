using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text.Json;
using Xunit.Abstractions;

namespace MaccyPlus.Core.Tests;

public sealed class PluginHostTests(ITestOutputHelper output)
{
    [Fact]
    public void RefusesAnOversizeRequestBeforeReadingItsBody()
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, PluginWire.MaxRequest + 1);
        using var stdin = new MemoryStream(bytes);
        using var stdout = new MemoryStream();
        Assert.Equal(2, PluginHost.Run(stdin, stdout, abort: null));
        Assert.Empty(stdout.ToArray());
    }

    [Fact]
    public void RunsBatchInOrderWithNoHostGlobalsAndRejectsWrongTypes()
    {
        using var input = new MemoryStream();
        using var output = new MemoryStream();
        Write(input, """
            let calls = 0;
            function matches(s) {
                if (typeof fetch !== 'undefined' || typeof require !== 'undefined' || typeof process !== 'undefined'
                    || typeof System !== 'undefined' || typeof CLR !== 'undefined') return false;
                return s === String(++calls);
            }
            function transform(s) { return true; }
            """, "matches", true, ["1", "2", "9"]);
        Write(input, null, "transform", false, ["example"]);
        input.Position = 0;

        Assert.Equal(0, PluginHost.Run(input, output, abort: null));
        output.Position = 0;
        var batch = Read(output);
        Assert.Null(batch.Error);
        Assert.Equal(new[] { true, true, false }, batch.Results!.Select(value => value.GetBoolean()));
        Assert.Equal(JsonValueKind.Null, Assert.Single(Read(output).Results!).ValueKind);
    }

    [Fact]
    public void TimesOutInAnIsolatedTurnAndEndsTheHost()
    {
        using var input = new MemoryStream();
        using var output = new MemoryStream();
        Write(input, "function matches(s) { while (true) {} }", "matches", true, ["example"]);
        input.Position = 0;
        Assert.Equal(0, PluginHost.Run(input, output, abort: null));
        output.Position = 0;
        Assert.Equal("timeout", Read(output).Error);
    }

    [Fact]
    public async Task LoadsTheFourEmbeddedPackagesAndKeepsEveryMacProvider()
    {
        using var root = new PluginTestFolder();
        var registry = new ProviderRegistry();
        var launches = 0;
        using var manager = new PluginManager(registry, new MarketplaceStore(root.Path),
            (rule, app) => rule == "com.apple.Terminal" && app == "terminal.exe", (_, _) =>
            {
                Interlocked.Increment(ref launches);
                return new TestHost();
            });
        manager.Reload();

        Assert.Equal(4, manager.Packages.Count);
        Assert.All(manager.Packages, package =>
        {
            Assert.Equal(PluginState.Loaded, package.State);
            Assert.True(package.Source.IsVerified);
        });
        Assert.Equal(10, registry.Actions.Count + registry.Conditions.Count);
        Assert.Equal(0, launches);
        await Replaces("example.shout", "hi", "SHOUT: HI");
        await Replaces("trim", "  hello world \r\n", "hello world");
        await Replaces("uppercase", "Hello", "HELLO");
        await Replaces("lowercase", "HELLO", "hello");
        await Replaces("strip-formatting", "hello", "hello");
        await Replaces("fix-keyboard-layout", "akuo", "שלום");
        await Replaces("fix-keyboard-layout", "שלום", "akuo");
        var firstLine = new string('a', 40);
        var wrapped = firstLine + "\r\nbbb";
        await Replaces("unwrap", wrapped, firstLine + "bbb");
        await Replaces("unwrap", "  one\n  two  ", "one two");
        Assert.True(await Condition("soft-wrap").Evaluate(Input(wrapped), []));
        Assert.False(await Condition("soft-wrap").Evaluate(Input("one\ntwo"), []));
        Assert.True(await Condition("terminal-source").Evaluate(Input("some text", "terminal.exe"), []));
        Assert.False(await Condition("terminal-source").Evaluate(Input("some text", "app.exe"), []));
        Assert.False(await Condition("terminal-source").Evaluate(Input("some text"), []));
        var urls = Assert.IsAssignableFrom<IBatchedPluginCondition>(Condition("example.has-url"));
        Assert.Equal(new[] { true, true, false }, await urls.EvaluateBatch(
            [Input("visit https://example.com"), Input("http://example.com"), Input("hello")]));
        Assert.Equal(3, launches);

        var cases = Enumerable.Repeat(Input("https://example.com"), 512).ToArray();
        var benchmark = System.Diagnostics.Stopwatch.StartNew();
        var results = await urls.EvaluateBatch(cases);
        output.WriteLine($"Warm test transport with batching: {benchmark.Elapsed.TotalMilliseconds / cases.Length:F3} ms per clip.");
        Assert.All(results, match => Assert.True(match));
        Assert.Equal(3, launches);

        IConditionProvider Condition(string id) => registry.Condition("com.maccyplus." + id)!;
        async Task Replaces(string id, string text, string expected) =>
            Assert.Equal(new ActionOutcome.Replace(expected), await registry.Action("com.maccyplus." + id)!.Run(Input(text), []));
    }

    internal static PluginInput Input(string text, string? source = null) => new(text, new HashSet<ValueKind>(), source, [], () => null);

    private static PluginReply Read(Stream output) => PluginWire.Read<PluginReply>(output, PluginWire.MaxResponse)!;

    private static void Write(Stream input, string? script, string function, bool condition, string[] texts) =>
        PluginWire.Write(input, PluginWire.Encode(new PluginRequest("main.js", script, function, condition, texts), PluginWire.MaxRequest));

    internal sealed class TestHost : IPluginProcess
    {
        private readonly Pipe request = new();
        private readonly Pipe response = new();
        private readonly Task<int> host;

        internal TestHost() => host = Task.Factory.StartNew(() =>
        {
            try { return PluginHost.Run(request, response, abort: null); }
            finally { response.Complete(); }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        public Stream Input => request;
        public Stream Output => response;
        internal bool Closed { get; private set; }

        public void Dispose()
        {
            request.Complete();
            host.GetAwaiter().GetResult();
            Closed = true;
        }
    }

    private sealed class Pipe : Stream
    {
        private readonly BlockingCollection<byte[]> queue = new();
        private ReadOnlyMemory<byte> remaining;
        internal void Complete() => queue.CompleteAdding();

        public override int Read(Span<byte> buffer)
        {
            if (remaining.IsEmpty)
            {
                if (!queue.TryTake(out var next, Timeout.Infinite)) return 0;
                remaining = next;
            }
            var count = Math.Min(buffer.Length, remaining.Length);
            remaining.Span[..count].CopyTo(buffer);
            remaining = remaining[count..];
            return count;
        }

        public override void Write(ReadOnlySpan<byte> buffer) => queue.Add(buffer.ToArray());
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Flush() { }
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Length => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    }
}
