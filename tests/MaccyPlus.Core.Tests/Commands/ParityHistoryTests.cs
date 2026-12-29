using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace MaccyPlus.Core.Tests;

public sealed class ParityHistoryTests
{
    private const string Id = "01234567-89AB-CDEF-8012-3456789ABCDE";
    private static readonly Guid ItemId = Guid.Parse(Id);
    private static readonly DateTimeOffset First = DateTimeOffset.Parse("2026-01-02T05:04:05.900+02:00");
    private static readonly DateTimeOffset Last = DateTimeOffset.Parse("2026-01-02T05:05:06.100+02:00");
    private const string Text = "שלום 🌿 \"sample\" %^\r\nsecond\nthird\rlast\n";
    private static readonly string LongText = string.Concat(Enumerable.Repeat("👩🏽‍💻", 500)) + "end";
    private const string Usage = """
        Usage: MaccyPlus history <command>
          list [--limit N] [--label L] [--search Q] [--pinned] [--full]
          get <id>
          add [--text T | stdin] [--label L] [--note N] [--pin] [--copy]
          update <id> [--label L] [--note N]      ("" clears)
          pin <id> | unpin <id> | top <id> | copy <id> | delete <id>
        """;

    [Theory]
    [InlineData("list")]
    [InlineData("get")]
    [InlineData("add")]
    [InlineData("update")]
    [InlineData("pin")]
    [InlineData("unpin")]
    [InlineData("top")]
    [InlineData("copy")]
    [InlineData("delete")]
    public async Task HistoryVerbs(string verb)
    {
        await using var pipe = new TestPipe();
        var clip = pipe.History.Add(LongText, "Sample", "Example description");
        var other = pipe.History.Add("Other", null, null);
        if (verb is "list" or "unpin") pipe.History.Pin(clip, true);
        string[] args = verb switch
        {
            "list" => ["--limit", "1", "--label", "sAmPlE", "--search", "DESCRIPTION", "--pinned", "--full"],
            "add" => ["--text", Text, "--label", "  New label ", "--note", "  first\r\nsecond  ", "--pin", "--copy", "--full"],
            "update" => [Id, "--label", "", "--note", " ", "--full"],
            _ => [Id],
        };
        var result = Run(TextReader.Null, pipe.Client, false, ["history", verb, .. args]);
        Assert.Equal((0, ""), (result.Code, result.Error));

        var expected = new JsonObject
        {
            ["id"] = Id,
            ["index"] = 1,
            ["kind"] = "text",
            ["title"] = "Example clip",
            ["text"] = verb is "get" or "update" or "list" ? LongText : LongText[..^3],
            ["label"] = "Sample",
            ["note"] = "Example description",
            ["pin"] = verb is "list" or "pin" ? "a" : null,
            ["app"] = "example.exe",
            ["copies"] = 2,
            ["firstCopiedAt"] = "2026-01-02T03:04:05Z",
            ["lastCopiedAt"] = "2026-01-02T03:05:06Z",
        };
        JsonNode wanted = expected;
        switch (verb)
        {
            case "list":
                wanted = new JsonArray(expected);
                break;
            case "add":
                var added = pipe.History.All[0];
                expected["id"] = added.Id.ToString("D").ToUpperInvariant();
                expected["index"] = 0;
                expected["text"] = Text;
                expected["label"] = "New label";
                expected["note"] = "first\r\nsecond";
                expected["pin"] = "a";
                Assert.Same(added, pipe.History.Copied);
                break;
            case "update":
                expected["label"] = null;
                expected["note"] = null;
                break;
            case "top":
                expected["index"] = 0;
                expected["lastCopiedAt"] = "2026-01-02T03:05:07Z";
                break;
            case "copy":
                Assert.Same(clip, pipe.History.Copied);
                break;
            case "delete":
                wanted = new JsonObject { ["deleted"] = Id };
                Assert.Same(other, Assert.Single(pipe.History.All));
                break;
        }
        Same(wanted, result.Output);
    }

    [Fact]
    public async Task DeleteReportsFailureWhenTheClipRemains()
    {
        var history = new TestHistory { RefuseDelete = true };
        var clip = history.Add("invented", null, null);
        var error = await Assert.ThrowsAsync<ActionException>(() => new HistoryEndpoint(history)
            .Handle(new JsonObject { ["cmd"] = "delete", ["id"] = Id }));
        Assert.Contains("could not be deleted", error.Message, StringComparison.Ordinal);
        Assert.Same(clip, Assert.Single(history.All));
    }

    [Theory]
    [InlineData("list", "--pinned")]
    [InlineData("list", "--limit", "-1")]
    [InlineData("list", "--label", "")]
    [InlineData("list", "--search", "")]
    public async Task HistoryFiltersMayReturnAnEmptyList(params string[] args)
    {
        await using var pipe = new TestPipe();
        pipe.History.Add("Example", "Label", null);
        var result = Run(TextReader.Null, pipe.Client, false, ["history", .. args]);
        Assert.Equal((0, ""), (result.Code, result.Error));
        Same(new JsonArray(), result.Output);
    }

    [Theory]
    [InlineData("garbage", 20)]
    [InlineData(" 1", 20)]
    [InlineData("2147483648", 21)]
    [InlineData("+2", 2)]
    public async Task HistoryLimitUsesSwiftsIntegerRangeAndFallback(string limit, int count)
    {
        await using var pipe = new TestPipe();
        for (var i = 0; i < 21; i++) pipe.History.Add("Example", null, null);
        var result = Run(TextReader.Null, pipe.Client, false, "history", "list", "--limit", limit);
        Assert.Equal((0, ""), (result.Code, result.Error));
        Assert.Equal(count, JsonNode.Parse(result.Output)!.AsArray().Count);
    }

    [Theory]
    [InlineData(ClipFormat.Image, "image")]
    [InlineData(ClipFormat.Files, "file")]
    public async Task HistoryKindAndNullFieldsUseTheSameShape(ClipFormat format, string kind)
    {
        await using var pipe = new TestPipe();
        var clip = pipe.History.Add("Example", null, null,
            new ClipContent(format, []), program: null);
        var result = Run(TextReader.Null, pipe.Client, false, "history", "get", Id);
        Assert.Equal((0, ""), (result.Code, result.Error));
        var data = JsonNode.Parse(result.Output)!;
        Assert.Equal(kind, (string?)data["kind"]);
        foreach (var key in new[] { "label", "note", "pin", "app" })
            Assert.True(data.AsObject().TryGetPropertyValue(key, out var value) && value is null);
        Assert.Same(clip, Assert.Single(pipe.History.All));
    }

    [Theory]
    [InlineData("Missing <id>.\n", "get")]
    [InlineData("Missing <id>.\n", "update")]
    [InlineData("Missing <id>.\n", "pin")]
    [InlineData("Missing <id>.\n", "unpin")]
    [InlineData("Missing <id>.\n", "top")]
    [InlineData("Missing <id>.\n", "copy")]
    [InlineData("Missing <id>.\n", "delete")]
    [InlineData("Unknown history command: sample.\n", "sample")]
    [InlineData("Unknown history command: poke.\n", "poke")]
    [InlineData("Unknown option --unknown.\n", "list", "--unknown")]
    [InlineData("No history item with id 01234567-89ab-cdef-8012-3456789abcde.", "get", "01234567-89ab-cdef-8012-3456789abcde")]
    [InlineData("No history item with id wrong.", "get", "wrong")]
    [InlineData("No history item with id 23456789-ABCD-EF01-8234-56789ABCDEF0.", "get", "23456789-ABCD-EF01-8234-56789ABCDEF0")]
    [InlineData("Missing value after --limit.", "list", "--limit")]
    [InlineData("Missing value after --label.", "list", "--label")]
    [InlineData("Missing value after --search.", "list", "--search")]
    [InlineData("Missing value after --note.", "add", "--note")]
    [InlineData("Missing value after --text.", "add", "--text")]
    [InlineData("Nothing to add: pass --text or pipe the value via stdin.", "add")]
    [InlineData("Nothing to add: pass --text or pipe the value via stdin.", "add", "--text", "")]
    [InlineData("Label must be a single line of at most 60 characters (use --note for detail).", "add", "--text", "sample", "--label", "a\nb")]
    [InlineData("Label must be a single line of at most 60 characters (use --note for detail).", "update", Id,
        "--note", "changed", "--label", "123456789012345678901234567890123456789012345678901234567890123")]
    public async Task HistoryErrors(string error, params string[] args)
    {
        await using var pipe = new TestPipe();
        var clip = pipe.History.Add("Example", null, "Original note");
        using var input = new ParityRulesTests.UnreadableInput();
        var result = Run(input, pipe.Client, false, ["history", .. args]);
        Assert.Equal(1, result.Code);
        Assert.Empty(result.Output);
        Assert.Equal(error + (error.EndsWith('\n') ? Usage : "") + Environment.NewLine, result.Error);
        Assert.Same(clip, Assert.Single(pipe.History.All));
        Assert.Equal("Original note", clip.Note);
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("-h", 0)]
    [InlineData("--help", 0)]
    [InlineData("help", 0)]
    public void HistoryHelp(string? option, int code)
    {
        var result = Run(TextReader.Null, null, false, option is null ? ["history"] : ["history", option]);
        Assert.Equal((code, Usage + Environment.NewLine, ""), result);
    }

    [Fact]
    public async Task RedirectedUtf8DropsOnlyTheBomAndPreservesEveryLineEnding()
    {
        await using var pipe = new TestPipe();
        const string withHereDocEnding = Text + "\n";
        var bytes = Encoding.UTF8.GetBytes("\uFEFF" + withHereDocEnding);
        using var input = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false);
        var result = Run(input, pipe.Client, true, "history", "add", "--full");
        Assert.Equal((0, ""), (result.Code, result.Error));
        Assert.Equal(withHereDocEnding, (string?)JsonNode.Parse(result.Output)!["text"]);
        Assert.Equal(withHereDocEnding, pipe.History.Text(Assert.Single(pipe.History.All)));

        using var unreadable = new ParityRulesTests.UnreadableInput();
        var explicitText = Run(unreadable, pipe.Client, true, "history", "add", "--text", Text);
        Assert.Equal(Text, (string?)JsonNode.Parse(explicitText.Output)!["text"]);
    }

    [Fact]
    public async Task ALongResponseReachesTheClientInFull()
    {
        await using var pipe = new TestPipe();
        var text = new string('x', 2 * 1024 * 1024) + Text;
        pipe.History.Add(text, null, null);
        var result = Run(TextReader.Null, pipe.Client, false, "history", "get", Id);
        Assert.Equal((0, ""), (result.Code, result.Error));
        Assert.Equal(text, (string?)JsonNode.Parse(result.Output)!["text"]);
    }

    [Fact]
    public void UnavailableHistoryReturnsTwoWithoutReadingInput()
    {
        using var input = new ParityRulesTests.UnreadableInput();
        var client = OperatingSystem.IsWindows() ? new HistoryClient("mp-parity-" + Guid.NewGuid().ToString("N")) : null;
        var start = Stopwatch.GetTimestamp();
        var result = Run(input, client, true, "history", "add");
        Assert.Equal((2, "", "No response from MaccyPlus — is the app running?" + Environment.NewLine), result);
        Assert.True(Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(1));
    }

    private static void Same(JsonNode? expected, string output) =>
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(output)), $"Expected {expected}, got {output}");

    private static (int Code, string Output, string Error) Run(TextReader input, HistoryClient? client, bool redirected, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = CommandLine.Run(args, "", input, output, error, new RuleProtector(), client, inputRedirected: redirected);
        return (code, output.ToString(), error.ToString());
    }

    private sealed class TestPipe : IAsyncDisposable
    {
        private readonly CancellationTokenSource stop = new();
        private readonly Task server;
        internal HistoryClient Client { get; }
        internal TestHistory History { get; } = new();

        internal TestPipe()
        {
            var name = "mp" + Guid.NewGuid().ToString("N")[..8];
            Client = new(name);
            server = new HistoryServer(name, new HistoryEndpoint(History).Handle, _ => Task.CompletedTask).Run(stop.Token);
        }

        public async ValueTask DisposeAsync()
        {
            using (stop)
            {
                await stop.CancelAsync();
                await server;
            }
        }
    }

    private sealed class TestHistory : IHistoryCommands
    {
        private readonly List<Clip> clips = [];
        public IReadOnlyList<Clip> All => clips;
        public Clip? Copied { get; private set; }
        public bool RefuseDelete { get; init; }

        public string Text(Clip clip) => ClipText.PlainText(clip);

        public Clip Add(string text, string? label, string? note) => Add(text, label, note, null);

        public Clip Add(string text, string? label, string? note, ClipContent? content, string? program = "example.exe")
        {
            var clip = new Clip
            {
                Id = clips.Count == 0 ? ItemId : Guid.NewGuid(),
                Contents = content is null ? [ClipContent.OfText(text)] : [ClipContent.OfText(text), content],
                Title = "Example clip", Label = label, Note = note, SourceApp = program, Copies = 2,
                FirstCopiedAt = First, LastCopiedAt = Last,
            };
            clips.Insert(0, clip);
            return clip;
        }

        public void Edit(Clip clip, string? label, string? note) { clip.Label = label; clip.Note = note; }
        public void Pin(Clip clip, bool pinned) => clip.Pin = pinned ? "a" : null;
        public void Top(Clip clip)
        {
            clip.LastCopiedAt = Last.AddSeconds(1);
            clips.Remove(clip);
            clips.Insert(0, clip);
        }
        public Task Copy(Clip clip, CancellationToken stop) { Copied = clip; return Task.CompletedTask; }
        public bool Delete(Clip clip) => !RefuseDelete && clips.Remove(clip);
    }
}
