using System.Globalization;
using System.Text.Json.Nodes;

namespace MaccyPlus.Core;

/// <summary>App operations used by the history CLI. Call the endpoint on the history's owning thread.</summary>
public interface IHistoryCommands
{
    IReadOnlyList<Clip> All { get; }
    string Text(Clip clip);
    Clip Add(string text, string? label, string? note);
    void Edit(Clip clip, string? label, string? note);
    void Pin(Clip clip, bool pinned);
    void Top(Clip clip);
    Task Copy(Clip clip, CancellationToken stop);
    void Delete(Clip clip);
}

public sealed class HistoryEndpoint(IHistoryCommands history)
{
    public const string Usage = """
        Usage: maccyplus-cli history <command>
          list [--limit N] [--label L] [--search Q] [--pinned] [--full]
          get <id>
          add [--text T | stdin] [--label L] [--note N] [--pin] [--copy]
          update <id> [--label L] [--note N]      ("" clears)
          pin <id> | unpin <id> | top <id> | copy <id> | delete <id>
        """;

    public async Task<JsonNode?> Handle(JsonObject request, CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
        var cmd = RuleJson.Text(request, "cmd");
        var full = Flag(request, "full");
        switch (cmd)
        {
            case "list":
                var all = history.All;
                var filter = RuleJson.Text(request, "label");
                var query = RuleJson.Text(request, "search");
                var limit = int.TryParse(RuleJson.Text(request, "limit"), NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out var n) ? Math.Max(n, 0) : 20;
                var pinned = Flag(request, "pinned");
                var rows = all.Select((clip, index) => (clip, index))
                    .Where(row => !pinned || row.clip.IsPinned)
                    .Where(row => filter is null || Contains(row.clip.Label, filter))
                    .Where(row => query is null || Contains(row.clip.Label, query) ||
                        Contains(row.clip.Note, query) || Contains(history.Text(row.clip), query))
                    .Take(limit);
                return new JsonArray(rows.Select(row => Encode(row.clip, row.index, full)).ToArray<JsonNode?>());

            case "add":
                var text = RuleJson.Text(request, "text");
                if (string.IsNullOrEmpty(text)) throw new ActionException("Nothing to add: pass --text or pipe the value via stdin.");
                var added = history.Add(text, Label(request), NonEmpty(request, "note"));
                if (Flag(request, "pin") && !added.IsPinned) history.Pin(added, true);
                if (Flag(request, "copy")) await history.Copy(added, stop);
                return EncodeCurrent(added, full);

            case "get":
            case "update":
            case "pin":
            case "unpin":
            case "top":
            case "copy":
            case "delete":
                var id = RuleJson.Text(request, "id");
                if (id is null) throw new ActionException("Missing <id>.\n" + Usage);
                if (!Guid.TryParse(id, out var guid)) throw new ActionException("Invalid history item id.");
                var index = Index(guid);
                if (index < 0) throw new ActionException($"No history item with id {guid:D}.");
                var item = history.All[index];
                switch (cmd)
                {
                    case "update":
                        history.Edit(item, request.ContainsKey("label") ? Label(request) : item.Label,
                            request.ContainsKey("note") ? NonEmpty(request, "note") : item.Note);
                        break;
                    case "pin":
                    case "unpin":
                        if (item.IsPinned != (cmd == "pin")) history.Pin(item, cmd == "pin");
                        break;
                    case "top": history.Top(item); break;
                    case "copy": await history.Copy(item, stop); break;
                    case "delete":
                        history.Delete(item);
                        return new JsonObject { ["deleted"] = id };
                }
                return EncodeCurrent(item, full || cmd == "get");

            default: throw new ActionException("Unknown history command.\n" + Usage);
        }
    }

    private int Index(Guid id)
    {
        var all = history.All;
        for (var i = 0; i < all.Count; i++) if (all[i].Id == id) return i;
        return -1;
    }

    private JsonObject EncodeCurrent(Clip clip, bool full)
    {
        var index = Index(clip.Id);
        return Encode(index < 0 ? clip : history.All[index], index, full);
    }

    private JsonObject Encode(Clip clip, int index, bool full)
    {
        var text = history.Text(clip);
        if (!full && text.Length > 500)
        {
            var graphemes = StringInfo.ParseCombiningCharacters(text);
            if (graphemes.Length > 500) text = text[..graphemes[500]];
        }
        return new()
        {
            ["id"] = clip.Id.ToString("D").ToUpperInvariant(),
            ["index"] = index,
            ["kind"] = clip.Content(ClipFormat.Image) is not null ? "image" : clip.Content(ClipFormat.Files) is not null ? "file" : "text",
            ["title"] = clip.Title,
            ["text"] = text,
            ["label"] = clip.Label,
            ["note"] = clip.Note,
            ["pin"] = clip.Pin,
            ["app"] = clip.SourceApp,
            ["copies"] = clip.Copies,
            ["firstCopiedAt"] = clip.FirstCopiedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            ["lastCopiedAt"] = clip.LastCopiedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        };
    }

    private static bool Flag(JsonObject data, string key) => data[key] is JsonValue flag && flag.TryGetValue<bool>(out var yes) && yes;
    private static bool Contains(string? text, string needle) => text?.Contains(needle, StringComparison.CurrentCultureIgnoreCase) == true;
    private static string? NonEmpty(JsonObject data, string key) => RuleJson.Text(data, key)?.Trim() is { Length: > 0 } text ? text : null;
    private static string? Label(JsonObject data)
    {
        var label = NonEmpty(data, "label");
        if (label is not null && (label.IndexOfAny(['\r', '\n', '\v', '\f', '\u0085', '\u2028', '\u2029']) >= 0 ||
            new StringInfo(label).LengthInTextElements > 60))
            throw new ActionException("Label must be a single line of at most 60 characters (use --note for detail).");
        return label;
    }
}
