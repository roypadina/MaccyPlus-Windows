using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MaccyPlus.Core;

public static class DeclarativeEngine
{
    private static readonly TimeSpan TimeLimit = TimeSpan.FromMilliseconds(250);
    private const int MaxOutputBytes = 1024 * 1024;
    private const int MaxOperations = 4096;
    private const int MaxPredicateDepth = 64;

    public static string Transform(JsonNode? spec, string text) => Transform(spec, text, new(default));

    private static string Transform(JsonNode? spec, string text, Budget budget)
    {
        if (Property(spec, "transform") is not JsonArray operations) throw BadSpec();
        foreach (var operation in operations)
        {
            budget.Step();
            text = RequiredText(operation, "op") switch
            {
                "regexReplace" => Replace(operation, text, budget),
                "case" => ChangeCase(text, RequiredText(operation, "value")),
                "trim" => CheckedText(text.AsSpan().Trim()),
                "prepend" => Join(RequiredText(operation, "text"), text),
                "append" => Join(text, RequiredText(operation, "text")),
                _ => throw new ActionException("Unknown declarative transform operation."),
            };
        }
        CheckSize(text);
        budget.Check();
        return text;
    }

    public static bool Matches(JsonNode? spec, PluginInput input, Func<string, string?, bool> sourceApp) =>
        Matches(spec, input, sourceApp, new(default));

    private static bool Matches(JsonNode? spec, PluginInput input, Func<string, string?, bool> sourceApp, Budget budget)
    {
        var matched = Evaluate(Property(spec, "predicate"), input, sourceApp, budget, 0);
        budget.Check();
        return matched;
    }

    private static bool Evaluate(JsonNode? node, PluginInput input, Func<string, string?, bool> sourceApp, Budget budget, int depth)
    {
        budget.Step();
        if (depth >= MaxPredicateDepth || node is not JsonObject predicate) throw BadSpec();
        if (predicate["all"] is JsonArray all) return all.All(Child);
        if (predicate["any"] is JsonArray any) return any.Any(Child);
        if (predicate.TryGetPropertyValue("not", out var negated)) return !Child(negated);
        if (Text(node, "regex") is { } pattern)
            return UsingRegex(() => RegexFor(pattern, false, budget).IsMatch(input.Text));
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

        bool Child(JsonNode? child) => Evaluate(child, input, sourceApp, budget, depth + 1);
    }

    private static string Replace(JsonNode? operation, string text, Budget budget) => UsingRegex(() =>
    {
        var regex = RegexFor(RequiredText(operation, "pattern"), Text(operation, "flags")?.Contains('i') == true, budget);
        var template = RequiredText(operation, "replacement");
        var parts = ReplacementParts(template, regex.GetGroupNumbers().Length - 1, budget);
        var output = new BoundedOutput();
        var end = 0;
        for (var match = regex.Match(text); match.Success; match = match.NextMatch())
        {
            budget.Check();
            output.Append(text.AsSpan(end, match.Index - end));
            foreach (var part in parts)
            {
                budget.Check();
                output.Append(part.Group < 0 ? template.AsSpan(part.Start, part.Length) : match.Groups[part.Group].ValueSpan);
            }
            end = match.Index + match.Length;
        }
        output.Append(text.AsSpan(end));
        return output.ToString();
    });

    private static Regex RegexFor(string pattern, bool ignoreCase, Budget budget) =>
        new(pattern, RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None), budget.Remaining());

    private static T UsingRegex<T>(Func<T> operation)
    {
        try { return operation(); }
        catch (RegexMatchTimeoutException) { throw TimedOut(); }
        catch (ArgumentException) { throw BadSpec(); }
    }

    private readonly record struct ReplacementPart(int Start, int Length, int Group = -1);

    // Foundation treats backslash as a literal escape and dollar + digits as a capture.
    private static List<ReplacementPart> ReplacementParts(string template, int captures, Budget budget)
    {
        var result = new List<ReplacementPart>();
        var maxDigits = captures.ToString(CultureInfo.InvariantCulture).Length;
        var start = 0;
        for (var i = 0; i < template.Length; i++)
        {
            budget.Check();
            if (template[i] == '\\')
            {
                Literal(i);
                if (++i < template.Length) result.Add(new(i, 1));
                start = i + 1;
            }
            else if (template[i] == '$' && i + 1 < template.Length && char.IsAsciiDigit(template[i + 1]))
            {
                Literal(i);
                var group = template[++i] - '0';
                for (var digit = 1; digit < maxDigits && i + 1 < template.Length && char.IsAsciiDigit(template[i + 1]); digit++)
                    group = group * 10 + template[++i] - '0';
                if (group <= captures) result.Add(new(0, 0, group));
                start = i + 1;
            }
        }
        Literal(template.Length);
        return result;

        void Literal(int end)
        {
            if (end > start) result.Add(new(start, end - start));
        }
    }

    private static string ChangeCase(string text, string value)
    {
        if (text.Length > MaxOutputBytes) throw TooLarge();
        var result = value switch
        {
            "upper" => text.ToUpperInvariant(),
            "lower" => text.ToLowerInvariant(),
            _ => throw BadSpec(),
        };
        CheckSize(result);
        return result;
    }

    private static string CheckedText(ReadOnlySpan<char> value)
    {
        CheckSize(value);
        return value.ToString();
    }

    private static string Join(string first, string second)
    {
        var output = new BoundedOutput();
        output.Append(first);
        output.Append(second);
        return output.ToString();
    }

    private static void CheckSize(ReadOnlySpan<char> value)
    {
        if (value.Length > MaxOutputBytes || Encoding.UTF8.GetByteCount(value) > MaxOutputBytes) throw TooLarge();
    }

    private sealed class BoundedOutput
    {
        private readonly StringBuilder text = new();
        private int bytes;

        public void Append(ReadOnlySpan<char> value)
        {
            if (value.IsEmpty) return;
            if (value.Length > MaxOutputBytes - text.Length) throw TooLarge();
            bytes += Encoding.UTF8.GetByteCount(value);
            // Two UTF-8 replacement characters cost two bytes more than one surrogate pair.
            if (text.Length > 0 && char.IsHighSurrogate(text[^1]) && char.IsLowSurrogate(value[0])) bytes -= 2;
            if (bytes > MaxOutputBytes) throw TooLarge();
            text.Append(value);
        }

        public override string ToString() => text.ToString();
    }

    private sealed class Budget(CancellationToken stop)
    {
        private readonly long started = Stopwatch.GetTimestamp();
        private int operations;

        public TimeSpan Remaining()
        {
            stop.ThrowIfCancellationRequested();
            var left = TimeLimit - Stopwatch.GetElapsedTime(started);
            return left > TimeSpan.Zero ? left : throw TimedOut();
        }

        public void Check() => Remaining();

        public void Step()
        {
            Check();
            if (++operations > MaxOperations) throw new ActionException("The plugin exceeded its operation limit.");
        }
    }

    private static async Task<T> RunBounded<T>(Func<Budget, T> run, CancellationToken stop)
    {
        // The limit counts from the moment it runs: a busy PC may start it late.
        try { return await Task.Run(() => run(new(stop)), stop).WaitAsync(TimeLimit + TimeSpan.FromSeconds(2), stop); }
        catch (TimeoutException) { throw TimedOut(); }
    }

    private static ActionException TimedOut() => new("The plugin exceeded its 250 ms time limit.");
    private static ActionException TooLarge() => new("The plugin output exceeds 1 MB.");
    private static JsonNode? Property(JsonNode? node, string key) => (node as JsonObject)?[key];
    private static string? Text(JsonNode? node, string key) =>
        Property(node, key) is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    private static string RequiredText(JsonNode? node, string key) => Text(node, key) ?? throw BadSpec();
    private static ActionException BadSpec() => new("Invalid declarative plugin specification.");

    internal sealed class Condition(ProviderDescriptor descriptor, JsonNode? spec, Func<string, string?, bool> sourceApp)
        : IConditionProvider
    {
        public ProviderDescriptor Descriptor { get; } = descriptor;
        public ValueTask<bool> Evaluate(PluginInput input, JsonObject parameters, CancellationToken stop = default) =>
            new(RunBounded(budget => Matches(spec, input, sourceApp, budget), stop));
    }

    internal sealed class Action(ProviderDescriptor descriptor, JsonNode? spec) : IActionProvider
    {
        public ProviderDescriptor Descriptor { get; } = descriptor;
        public Task<ActionOutcome> Run(PluginInput input, JsonObject parameters, CancellationToken stop = default) =>
            RunBounded<ActionOutcome>(budget => new ActionOutcome.Replace(Transform(spec, input.Text, budget)), stop);
    }
}
