using System.Globalization;

namespace MaccyPlus.Core;

public static class PopupTitle
{
    /// <summary>Source ranges in display order. A null range is an ellipsis.</summary>
    public static Range?[] Fit(string text, ClipMatchRange? firstMatch, Func<Range?[], bool> fits)
    {
        Range?[] full = [0..text.Length];
        if (fits(full)) return full;

        var starts = StringInfo.ParseCombiningCharacters(text);
        var end = starts.Length;
        int Offset(int index) => index == end ? text.Length : starts[index];

        var middle = Longest(end - 1, keep => AroundCut(keep, 0, end));
        if (firstMatch is not { Start: >= 0, Length: > 0 } hit || hit.Start > text.Length - hit.Length) return middle;
        if (middle.Any(part => part is { } range && range.Start.Value <= hit.Start && range.End.Value >= hit.Start + hit.Length))
            return middle;

        var startIndex = Array.BinarySearch(starts, hit.Start);
        var stopIndex = Array.BinarySearch(starts, hit.Start + hit.Length);
        var first = startIndex >= 0 ? startIndex : ~startIndex - 1;
        var after = stopIndex >= 0 ? stopIndex : ~stopIndex;
        var context = AroundCut(0, first, after, keepMatch: true);
        if (fits(context)) return Longest(first + end - after, keep => AroundCut(keep, first, after, keepMatch: true));

        // At very narrow widths prioritize the beginning of the match over the surrounding text.
        Range?[] match = [Offset(first)..Offset(after)];
        if (fits(match)) return match;
        return Longest(after - first, keep => [Offset(first)..Offset(first + keep), null]);

        Range?[] AroundCut(int keep, int from, int to, bool keepMatch = false)
        {
            var leftLimit = keepMatch ? from : end;
            var rightLimit = keepMatch ? end - to : end;
            var left = Math.Min(leftLimit, Math.Max((keep + 1) / 2, keep - rightLimit));
            var right = end - (keep - left);
            if (!keepMatch) return [0..Offset(left), null, Offset(right)..text.Length];

            var parts = new List<Range?>(5);
            if (left > 0) parts.Add(0..Offset(left));
            if (left < from) parts.Add(null);
            parts.Add(Offset(from)..Offset(to));
            if (to < right) parts.Add(null);
            if (right < end) parts.Add(Offset(right)..text.Length);
            return [.. parts];
        }

        Range?[] Longest(int limit, Func<int, Range?[]> cut)
        {
            Range?[] best = [];
            var min = 0;
            while (min <= limit)
            {
                var keep = min + (limit - min) / 2;
                var candidate = cut(keep);
                if (fits(candidate))
                {
                    best = candidate;
                    min = keep + 1;
                }
                else limit = keep - 1;
            }
            return best;
        }
    }
}
