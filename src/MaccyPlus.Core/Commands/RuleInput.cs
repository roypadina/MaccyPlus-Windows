using System.Text.Json;
using System.Text.Json.Nodes;

namespace MaccyPlus.Core;

internal static class RuleInput
{
    public static JsonNode Parse(string text)
    {
        const string error = "The data couldn’t be read because it isn’t in the correct format.";
        try
        {
            var json = JsonNode.Parse(text.StartsWith('\uFEFF') ? text[1..] : text);
            return json is JsonArray or JsonObject ? json : throw new ActionException(error);
        }
        catch (JsonException) { throw new ActionException(error); }
    }

    public static JsonObject Normalize(JsonObject rule, Guid? forcedId = null)
    {
        if (forcedId is { } id) rule["id"] = id.ToString("D").ToUpperInvariant();
        if (rule.TryGetPropertyValue("actions", out var actions) &&
            (actions is not JsonArray rows || rows.Any(action => action is not JsonObject)))
            throw new ActionException("Rule 'actions' must be a JSON array of action objects.");

        CheckId(rule, required: false);
        if (rule.TryGetPropertyValue("schemaVersion", out var version))
        {
            Expect(version, JsonValueKind.Number, "Int");
            // Foundation accepts whole-valued JSON numbers such as 3.0 as an Int.
            if (version is not JsonValue number || !number.TryGetValue<decimal>(out var value) ||
                value != decimal.Truncate(value) || value is < int.MinValue or > int.MaxValue)
                throw Invalid("The given data was not valid JSON.");
            rule["schemaVersion"] = (int)value;
        }
        Optional(rule, "name", JsonValueKind.String, "String");
        Boolean(rule, "enabled");
        if (rule.TryGetPropertyValue("matchMode", out var mode))
        {
            Expect(mode, JsonValueKind.String, "String");
            var name = (string)mode!;
            if (name is not ("all" or "any")) throw Invalid($"Cannot initialize MatchMode from invalid String value {name}");
        }
        if (rule.TryGetPropertyValue("conditions", out var conditions))
        {
            Expect(conditions, JsonValueKind.Array, "Array<RuleCondition>");
            foreach (var item in conditions!.AsArray())
            {
                Expect(item, JsonValueKind.Object, "Dictionary<String, Any>");
                var condition = item!.AsObject();
                CheckId(condition, required: true);
                CheckProvider(Required(condition, "provider"), "condition");
                CheckParameters(Required(condition, "params"));
            }
        }

        if (actions is JsonArray array)
        {
            foreach (var action in array.OfType<JsonObject>())
            {
                CheckId(action, required: false);
                if (action.TryGetPropertyValue("provider", out var provider)) CheckProvider(provider, "action");
                if (action.TryGetPropertyValue("params", out var parameters)) CheckParameters(parameters);
                if (action["shortcut"] is { } shortcut) Expect(shortcut, JsonValueKind.String, "String");
            }
        }
        Boolean(rule, "autoRunDefault");
        return RuleJson.NormalizeWithDefaults(rule);
    }

    private static ActionException Invalid(string reason) => new("Invalid rule: " + reason);

    private static JsonNode? Required(JsonObject row, string key) =>
        row.TryGetPropertyValue(key, out var value) ? value : throw Invalid($"Missing required field '{key}'.");

    private static void CheckId(JsonObject row, bool required)
    {
        if (!row.TryGetPropertyValue("id", out var id))
        {
            if (required) throw Invalid("Missing required field 'id'.");
            return;
        }
        Expect(id, JsonValueKind.String, "String");
        var text = (string)id!;
        if (text.Length != 36 || !Guid.TryParseExact(text, "D", out _))
            throw Invalid("Attempted to decode UUID from invalid UUID string.");
    }

    private static void CheckProvider(JsonNode? value, string kind)
    {
        Expect(value, JsonValueKind.String, "String");
        var provider = (string)value!;
        if (string.IsNullOrWhiteSpace(provider)) throw Invalid($"unknown {kind} provider \"{provider}\"");
    }

    private static void Optional(JsonObject row, string key, JsonValueKind kind, string type)
    {
        if (row.TryGetPropertyValue(key, out var value)) Expect(value, kind, type);
    }

    private static void Boolean(JsonObject row, string key)
    {
        if (row.TryGetPropertyValue(key, out var value) && value?.GetValueKind() != JsonValueKind.False)
            Expect(value, JsonValueKind.True, "Bool");
    }

    private static void CheckParameters(JsonNode? value)
    {
        if (value is not (null or JsonObject)) throw Invalid("Provider 'params' must be a JSON object on Windows.");
    }

    private static void Expect(JsonNode? value, JsonValueKind expected, string type)
    {
        var kind = value?.GetValueKind() ?? JsonValueKind.Null;
        if (kind == expected) return;
        if (kind == JsonValueKind.Null) throw Invalid($"Cannot get value of type {type} -- found null value instead");
        var actual = kind switch
        {
            JsonValueKind.Object => "a dictionary",
            JsonValueKind.Array => "an array",
            JsonValueKind.String => "a string",
            JsonValueKind.Number => "number",
            _ => "bool",
        };
        throw Invalid($"Expected to decode {type} but found {actual} instead.");
    }
}
