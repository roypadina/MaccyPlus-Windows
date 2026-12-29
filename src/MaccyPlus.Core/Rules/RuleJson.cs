using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace MaccyPlus.Core;

internal static class RuleJson
{
    public static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Converters = { new UpperGuid() } };

    public static JsonObject Normalize(JsonObject source)
    {
        foreach (var key in new[] { "conditions", "actions" })
            if (source[key] is JsonArray values)
                foreach (var row in values.OfType<JsonObject>())
                    if (row["params"] is null) row["params"] = new JsonObject();
        var rule = source.Deserialize<ActionRule>(Options) ?? throw new JsonException();
        if (rule.Name is null || rule.Actions is null || rule.Conditions is null ||
            rule.Actions.Any(a => a is null || string.IsNullOrWhiteSpace(a.Provider) || a.Params is null) ||
            rule.Conditions.Any(c => c is null || string.IsNullOrWhiteSpace(c.Provider) || c.Params is null) ||
            !Enum.IsDefined(rule.MatchMode))
            throw new JsonException();
        return Encode(rule, source, matchByPosition: true);
    }

    public static JsonArray Normalize(JsonArray source)
    {
        var normalized = new JsonArray(source.Select(n => n is JsonObject rule
            ? NormalizeWithDefaults(rule) : throw new JsonException()).ToArray<JsonNode?>());
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in normalized.OfType<JsonObject>())
            foreach (var action in rule["actions"]!.AsArray().OfType<JsonObject>())
                if (!ids.Add((string)action["id"]!))
                    throw new ActionException("Action IDs must be unique across all rules.");
        return normalized;
    }

    public static JsonObject NormalizeWithDefaults(JsonObject source)
    {
        if (source["actions"] is JsonArray actions)
            foreach (var action in actions.OfType<JsonObject>())
                if (!action.ContainsKey("provider")) action["provider"] = "builtin.openURL";
        return Normalize(source);
    }

    public static JsonObject Encode(ActionRule rule, JsonObject? previous = null, bool matchByPosition = false)
    {
        var result = JsonSerializer.SerializeToNode(rule, Options)!.AsObject();
        if (previous is not null) InheritUnknown(result, previous, matchByPosition);
        return result;
    }

    public static void InheritUnknown(JsonObject result, JsonObject previous, bool matchByPosition = false)
    {
        Preserve(result, previous);
        foreach (var key in new[] { "conditions", "actions" })
        {
            if (previous[key] is not JsonArray old) continue;
            var encoded = result[key]!.AsArray();
            for (var i = 0; i < encoded.Count; i++)
            {
                var row = encoded[i]!.AsObject();
                var id = Guid.Parse((string)row["id"]!);
                var oldRow = matchByPosition ? old[i]?.AsObject() : old.OfType<JsonObject>().FirstOrDefault(o =>
                    Guid.TryParse(Text(o, "id"), out var oldId) && oldId == id);
                if (oldRow is not null) Preserve(row, oldRow, omittedKey: "shortcut");
            }
        }
    }

    private static void Preserve(JsonObject result, JsonObject previous, string? omittedKey = null)
    {
        foreach (var (key, value) in previous)
            if (key != omittedKey && !result.ContainsKey(key)) result[key] = value?.DeepClone();
    }

    public static string? Text(JsonObject obj, string key) =>
        obj[key] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    public static IReadOnlyList<ActionRule> Decode(JsonArray rows) => rows.Deserialize<ActionRule[]>(Options)!;

    private sealed class UpperGuid : JsonConverter<Guid>
    {
        public override Guid Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.GetGuid();

        public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString("D").ToUpperInvariant());
    }
}
