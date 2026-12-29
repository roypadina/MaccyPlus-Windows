using System.Text.RegularExpressions;

namespace MaccyPlus.Core;

public enum SearchField { Title, Label, Note }

/// <summary>UTF-16 offsets into one displayed field.</summary>
public readonly record struct ClipMatchRange(SearchField Field, int Start, int Length);

public sealed record ClipSearchResult(Clip Clip, double? Score, IReadOnlyList<ClipMatchRange> Ranges);

public static class ClipSearch
{
    private const double Threshold = .7;
    private const double Distance = 100;
    private const int TextLimit = 5000;
    private const int PatternLimit = 64;

    public static IReadOnlyList<ClipSearchResult> Search(string query, IEnumerable<Clip> clips, SearchMode mode)
    {
        var source = clips.ToArray();
        if (query.Length == 0) return source.Select(clip => new ClipSearchResult(clip, null, [])).ToArray();

        return mode switch
        {
            SearchMode.Exact => Exact(query, source),
            SearchMode.Regexp => Regexp(query, source),
            SearchMode.Fuzzy => Fuzzy(query, source),
            _ => Mixed(query, source)
        };
    }

    private static IReadOnlyList<ClipSearchResult> Mixed(string query, Clip[] clips)
    {
        var exact = Exact(query, clips);
        if (exact.Count != 0) return exact;
        var regexp = Regexp(query, clips);
        return regexp.Count != 0 ? regexp : Fuzzy(query, clips);
    }

    private static IReadOnlyList<ClipSearchResult> Exact(string query, Clip[] clips) => MatchFields(clips, (field, text) =>
    {
        var start = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        return start < 0 ? null : new ClipMatchRange(field, start, query.Length);
    });

    private static IReadOnlyList<ClipSearchResult> Regexp(string query, Clip[] clips)
    {
        try
        {
            var regex = new Regex(query, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
            return MatchFields(clips, (field, text) =>
            {
                var match = regex.Match(text);
                return match.Success ? new ClipMatchRange(field, match.Index, match.Length) : null;
            });
        }
        catch (ArgumentException) { return []; }
    }

    private static IReadOnlyList<ClipSearchResult> MatchFields(Clip[] clips, Func<SearchField, string, ClipMatchRange?> match)
    {
        var results = new List<ClipSearchResult>();
        try
        {
            foreach (var clip in clips)
            {
                var ranges = new List<ClipMatchRange>();
                foreach (var (field, text) in Fields(clip))
                    if (match(field, text) is { } range) ranges.Add(range);
                if (ranges.Count > 0) results.Add(new(clip, null, ranges.AsReadOnly()));
            }
        }
        catch (RegexMatchTimeoutException) { }
        return results;
    }

    private static IReadOnlyList<ClipSearchResult> Fuzzy(string query, Clip[] clips)
    {
        if (query.Length > PatternLimit) return Exact(query, clips);
        var pattern = query.ToUpperInvariant();
        var alphabet = new Dictionary<char, ulong>();
        for (var i = 0; i < pattern.Length; i++)
            alphabet[pattern[i]] = alphabet.GetValueOrDefault(pattern[i]) | (1UL << (pattern.Length - i - 1));

        var results = new List<ClipSearchResult>();
        foreach (var clip in clips)
        {
            var ranges = new List<ClipMatchRange>();
            double? score = null;
            foreach (var (field, text) in Fields(clip))
            {
                var candidate = FuzzyScore(text.AsSpan(0, Math.Min(text.Length, TextLimit)), pattern.Length, alphabet, field, ranges);
                if (candidate is { } value && (score is null || value < score)) score = value;
            }
            if (score is not null) results.Add(new(clip, score, ranges.AsReadOnly()));
        }
        return results.OrderBy(result => result.Score).ToArray();
    }

    private static double? FuzzyScore(ReadOnlySpan<char> text, int length, Dictionary<char, ulong> alphabet,
        SearchField field, List<ClipMatchRange> ranges)
    {
        if (text.IsEmpty) return null;
        var maxErrors = (int)(Threshold * length);
        var maxStart = Math.Min((int)(Threshold * Distance), text.Length - 1);
        var end = Math.Min(text.Length, maxStart + length + maxErrors);
        Span<ulong> letters = stackalloc ulong[end];
        for (var i = 0; i < end; i++) letters[i] = alphabet.GetValueOrDefault(char.ToUpperInvariant(text[i]));
        if (!letters.ContainsAnyExcept(0UL)) return null;

        Span<ulong> lower = stackalloc ulong[end + 1];
        Span<ulong> row = stackalloc ulong[end + 1];
        var match = 1UL << (length - 1);
        var best = Threshold;
        var bestStart = -1;
        var bestErrors = 0;

        // One bit per pattern position, one pass per number of edits.
        for (var errors = 0; errors <= maxErrors && (double)errors / length <= best; errors++)
        {
            row[end] = (1UL << errors) - 1;
            var errorScore = (double)errors / length;
            for (var i = end - 1; i >= 0; i--)
            {
                row[i] = ((row[i + 1] << 1) | 1) & letters[i];
                if (errors > 0)
                    row[i] |= (((lower[i + 1] | lower[i]) << 1) | 1) | lower[i + 1];

                var score = errorScore + i / Distance;
                if (i <= maxStart && (row[i] & match) != 0 && score <= best)
                {
                    best = score;
                    bestStart = i;
                    bestErrors = errors;
                }
            }
            var swap = lower;
            lower = row;
            row = swap;
        }

        if (bestStart < 0) return null;
        if (bestErrors == 0 && length > 1) end = Math.Min(end, bestStart + length);
        var start = -1;
        for (var i = 0; i <= end; i++)
        {
            if (i < end && letters[i] != 0)
            {
                if (start < 0) start = i;
            }
            else if (start >= 0)
            {
                ranges.Add(new(field, start, i - start));
                start = -1;
            }
        }
        return best;
    }

    private static IEnumerable<(SearchField Field, string Text)> Fields(Clip clip)
    {
        yield return (SearchField.Title, clip.Title);
        if (!string.IsNullOrEmpty(clip.Label)) yield return (SearchField.Label, clip.Label);
        if (!string.IsNullOrEmpty(clip.Note)) yield return (SearchField.Note, clip.Note);
    }
}
