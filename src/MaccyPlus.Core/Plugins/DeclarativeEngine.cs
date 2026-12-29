using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MaccyPlus.Core;

public static class DeclarativeEngine
{
    private static readonly TimeSpan RegexBudget = TimeSpan.FromMilliseconds(250);

    public static string Transform(JsonNode? spec, string text)
    {
        if (Property(spec, "transform") is not JsonArray operations) throw BadSpec();
        foreach (var operation in operations)
        {
            text = RequiredText(operation, "op") switch
            {
                "regexReplace" => Replace(operation, text),
                "case" => RequiredText(operation, "value") switch
                {
                    "upper" => text.ToUpperInvariant(),
                    "lower" => text.ToLowerInvariant(),
                    _ => throw BadSpec(),
                },
                "trim" => text.Trim(),
                "prepend" => RequiredText(operation, "text") + text,
                "append" => text + RequiredText(operation, "text"),
                _ => throw new ActionException("Unknown declarative transform operation."),
            };
        }
        return text;
    }

    public static bool Matches(JsonNode? spec, PluginInput input, Func<string, string?, bool> sourceApp) =>
        Evaluate(Property(spec, "predicate"), input, sourceApp);

    private static bool Evaluate(JsonNode? node, PluginInput input, Func<string, string?, bool> sourceApp)
    {
        if (node is not JsonObject predicate) throw BadSpec();
        if (predicate["all"] is JsonArray all) return all.All(child => Evaluate(child, input, sourceApp));
        if (predicate["any"] is JsonArray any) return any.Any(child => Evaluate(child, input, sourceApp));
        if (predicate.TryGetPropertyValue("not", out var negated)) return !Evaluate(negated, input, sourceApp);
        if (Text(node, "regex") is { } pattern) return UsingRegex(() => RegexFor(pattern).IsMatch(input.Text));
        if (Text(node, "contains") is { } needle)
            return needle.Length > 0 && CultureInfo.CurrentCulture.CompareInfo.IndexOf(
                input.Text, needle, CompareOptions.IgnoreCase | CompareOptions.IgnoreWidth) >= 0;
        if (Text(node, "kind") is { } kind)
        {
            var value = kind switch
            {
                "url" => ValueKind.Url,
                "email" => ValueKind.Email,
                "phone" => ValueKind.Phone,
                "filePath" => ValueKind.FilePath,
                "colorHex" => ValueKind.ColorHex,
                "image" => ValueKind.Image,
                "text" => ValueKind.Text,
                _ => throw BadSpec(),
            };
            return input.Kinds.Contains(value);
        }
        if (Text(node, "sourceApp") is { } id) return sourceApp(id, input.SourceApp);
        throw BadSpec();
    }

    private static string Replace(JsonNode? operation, string text) => UsingRegex(() =>
    {
        var regex = RegexFor(RequiredText(operation, "pattern"), Text(operation, "flags")?.Contains('i') == true);
        var template = RequiredText(operation, "replacement");
        var translated = TranslateTemplate(template, regex.GetGroupNumbers().Length - 1);
        return regex.Replace(text, translated);
    });

    private static Regex RegexFor(string pattern, bool ignoreCase = false) =>
        new(pattern, RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None), RegexBudget);

    private static T UsingRegex<T>(Func<T> operation)
    {
        try { return operation(); }
        catch (RegexMatchTimeoutException) { throw new ActionException("The plugin regular expression timed out."); }
        catch (ArgumentException) { throw BadSpec(); }
    }

    // Foundation treats backslash as a literal escape and dollar + digits as a capture.
    private static string TranslateTemplate(string template, int captures)
    {
        var result = new StringBuilder(template.Length);
        var maxDigits = captures.ToString(CultureInfo.InvariantCulture).Length;
        for (var i = 0; i < template.Length; i++)
        {
            var c = template[i];
            if (c == '\\')
            {
                if (++i < template.Length) AppendLiteral(template[i]);
                continue;
            }
            if (c == '$' && i + 1 < template.Length && char.IsAsciiDigit(template[i + 1]))
            {
                var group = template[++i] - '0';
                for (var digit = 1; digit < maxDigits && i + 1 < template.Length && char.IsAsciiDigit(template[i + 1]); digit++)
                    group = group * 10 + template[++i] - '0';
                if (group <= captures) result.Append("${").Append(group).Append('}');
                continue;
            }
            AppendLiteral(c);
        }
        return result.ToString();

        void AppendLiteral(char c)
        {
            if (c == '$') result.Append('$');
            result.Append(c);
        }
    }

    private static JsonNode? Property(JsonNode? node, string key) => (node as JsonObject)?[key];
    private static string? Text(JsonNode? node, string key) =>
        Property(node, key) is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    private static string RequiredText(JsonNode? node, string key) => Text(node, key) ?? throw BadSpec();
    private static ActionException BadSpec() => new("Invalid declarative plugin specification.");

    internal sealed class Condition(ProviderDescriptor descriptor, JsonNode? spec, Func<string, string?, bool> sourceApp)
        : IConditionProvider
    {
        public ProviderDescriptor Descriptor { get; } = descriptor;
        public ValueTask<bool> Evaluate(PluginInput input, JsonObject parameters, CancellationToken stop = default)
        {
            stop.ThrowIfCancellationRequested();
            return ValueTask.FromResult(Matches(spec, input, sourceApp));
        }
    }

    internal sealed class Action(ProviderDescriptor descriptor, JsonNode? spec) : IActionProvider
    {
        public ProviderDescriptor Descriptor { get; } = descriptor;
        public Task<ActionOutcome> Run(PluginInput input, JsonObject parameters, CancellationToken stop = default)
        {
            stop.ThrowIfCancellationRequested();
            return Task.FromResult<ActionOutcome>(new ActionOutcome.Replace(Transform(spec, input.Text)));
        }
    }
}
