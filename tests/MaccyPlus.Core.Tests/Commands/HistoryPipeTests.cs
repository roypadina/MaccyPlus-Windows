using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;

namespace MaccyPlus.Core.Tests;

public class HistoryPipeTests
{
    [Fact]
    public async Task HistoryCommandsAndPokeUseARealCurrentUserPipe()
    {
        var name = PipeName();
        var client = new HistoryClient(name);
        var history = new History();
        var endpoint = new HistoryEndpoint(history);
        var reloaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = new CancellationTokenSource();
        var serving = new HistoryServer(name, endpoint.Handle, _ =>
        {
            reloaded.SetResult();
            return Task.CompletedTask;
        }).Run(stop.Token);
        try
        {
            var add = await Send("add", request =>
            {
                request["text"] = "New sample";
                request["label"] = "Inbox";
                request["note"] = "Example note";
                request["pin"] = true;
                request["copy"] = true;
            });
            Assert.Equal("New sample", (string?)add!["text"]);
            Assert.Equal("Inbox", (string?)add["label"]);
            Assert.Equal("a", (string?)add["pin"]);
            var id = (string)add["id"]!;
            Assert.Equal(add["id"]!.ToJsonString(), (await Send("get", request => request["id"] = id))!["id"]!.ToJsonString());
            Assert.Single((await Send("list", request => request["pinned"] = true))!.AsArray());
            await Send("update", request => { request["id"] = id; request["label"] = ""; });
            Assert.Null(history.All[0].Label);
            await Send("unpin", request => request["id"] = id);
            await Send("top", request => request["id"] = id);
            await Send("copy", request => request["id"] = id);
            Assert.Equal(2, history.Copied);
            Assert.Equal(id, (string?)(await Send("delete", request => request["id"] = id))!["deleted"]);
            Assert.Empty(history.All);

            await client.Poke();
            Assert.True(reloaded.Task.IsCompletedSuccessfully);
        }
        finally
        {
            await stop.CancelAsync();
            await serving;
        }

        async Task<JsonNode?> Send(string command, Action<JsonObject> edit)
        {
            var request = new JsonObject { ["cmd"] = command };
            edit(request);
            var response = await client.Send(request);
            Assert.NotNull(response);
            Assert.Null(response["error"]);
            return response["result"];
        }
    }

    [Fact]
    public async Task OversizedFrameIsRejectedBeforePayloadAndServerAcceptsNextClient()
    {
        var name = PipeName();
        var client = new HistoryClient(name);
        var handled = 0;
        using var stop = new CancellationTokenSource();
        var serving = new HistoryServer(name, (_, _) =>
        {
            handled++;
            return Task.FromResult<JsonNode?>(JsonValue.Create("ok"));
        }, _ => Task.CompletedTask).Run(stop.Token);
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using (var raw = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
            {
                await raw.ConnectAsync(deadline.Token);
                var prefix = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(prefix, HistoryPipe.MaxBytes + 1);
                await raw.WriteAsync(prefix, deadline.Token);
                Assert.Equal(0, await raw.ReadAsync(prefix, deadline.Token));
            }
            var reply = await client.Send(new() { ["cmd"] = "list" }, deadline.Token);
            Assert.Equal("ok", (string?)reply!["result"]);
            Assert.Equal(1, handled);
        }
        finally
        {
            await stop.CancelAsync();
            await serving;
        }
    }

    [Fact]
    public async Task ARunningAppThatRejectsAReloadProducesAWarningWithoutFailingTheWrite()
    {
        var name = PipeName();
        var folder = Directory.CreateTempSubdirectory("mpw-poke-").FullName;
        var requests = 0;
        using var stop = new CancellationTokenSource();
        var serving = new HistoryServer(name, (_, _) => Task.FromResult<JsonNode?>(null),
            _ =>
            {
                Interlocked.Increment(ref requests);
                throw new ActionException("Reload failed.");
            }).Run(stop.Token);
        try
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            var code = await Task.Run(() => CommandLine.Run(["rules", "add"], folder, new StringReader("{}"),
                output, error, new RuleProtector(), new HistoryClient(name)));
            Assert.Equal(0, code);
            Assert.Contains("did not acknowledge", error.ToString());
            Assert.NotNull(JsonNode.Parse(output.ToString()));
            Assert.Equal(2, Volatile.Read(ref requests));
        }
        finally
        {
            await stop.CancelAsync();
            await serving;
            Directory.Delete(folder, recursive: true);
        }
    }

    private static string PipeName() => "mp" + Guid.NewGuid().ToString("N")[..8];

    private sealed class History : IHistoryCommands
    {
        private readonly List<Clip> clips = [];
        public IReadOnlyList<Clip> All => clips;
        public int Copied { get; private set; }
        public string Text(Clip clip) => Encoding.UTF8.GetString(clip.Contents[0].Data()!);
        public Clip Add(string text, string? label, string? note)
        {
            var clip = new Clip { Contents = [ClipContent.OfText(text)], Title = text, Label = label, Note = note };
            clips.Add(clip);
            return clip;
        }
        public void Edit(Clip clip, string? label, string? note) { clip.Label = label; clip.Note = note; }
        public void Pin(Clip clip, bool pinned) => clip.Pin = pinned ? "a" : null;
        public void Top(Clip clip) { clips.Remove(clip); clips.Insert(0, clip); }
        public Task Copy(Clip clip, CancellationToken stop) { Copied++; return Task.CompletedTask; }
        public bool Delete(Clip clip) => clips.Remove(clip);
    }
}
