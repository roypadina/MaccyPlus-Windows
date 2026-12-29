using System.Collections.Frozen;
using System.Text.RegularExpressions;
using System.Runtime.CompilerServices;

namespace MaccyPlus.Core;

public enum CopyIgnoreReason { Private, Paused, NextOnly, App, Format, NothingWanted }

public sealed record CopyDecision(CopyIgnoreReason? Reason, IReadOnlySet<ClipFormat> Wanted)
{
    public bool Take => Reason is null;
}

public sealed record FilteredCopy(IReadOnlyList<ClipContent> Contents, CopyIgnoreReason? Reason);

public static class CopyFilter
{
    private sealed record IgnorePatterns(IReadOnlyList<Regex> Patterns, bool Invalid);
    private static readonly ConditionalWeakTable<AppSettings, IgnorePatterns> PatternCache = new();

    public static bool HasInvalidPatterns(AppSettings settings) => Patterns(settings).Invalid;

    private static IgnorePatterns Patterns(AppSettings settings) => PatternCache.GetValue(settings, static preferences =>
    {
        var patterns = new List<Regex>();
        var invalid = false;
        foreach (var pattern in preferences.IgnoreRegexp)
        {
            try { patterns.Add(new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))); }
            catch (ArgumentException) { invalid = true; }
        }
        return new(patterns, invalid);
    });

    private static readonly IReadOnlySet<ClipFormat> NoFormats = Array.Empty<ClipFormat>().ToFrozenSet();
    private static readonly FrozenDictionary<string, ClipFormat> Formats = new Dictionary<string, ClipFormat>
    {
        ["CF_UNICODETEXT"] = ClipFormat.Text,
        ["CF_TEXT"] = ClipFormat.Text,
        ["CF_OEMTEXT"] = ClipFormat.Text,
        ["Rich Text Format"] = ClipFormat.Rtf,
        ["HTML Format"] = ClipFormat.Html,
        ["PNG"] = ClipFormat.Image,
        ["CF_DIB"] = ClipFormat.Image,
        ["CF_DIBV5"] = ClipFormat.Image,
        ["CF_BITMAP"] = ClipFormat.Image,
        ["CF_HDROP"] = ClipFormat.Files
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    public static CopyDecision Decide(ClipboardMarks marks, AppSettings settings)
    {
        if (marks.ExcludeFromMonitors || marks.ViewerIgnore || marks.CanIncludeInHistory == false)
            return new(CopyIgnoreReason.Private, NoFormats);
        if (settings.IgnoreEvents)
            return new(settings.IgnoreOnlyNextEvent ? CopyIgnoreReason.NextOnly : CopyIgnoreReason.Paused, NoFormats);

        if (marks.Own == OwnWrite.None && AppIsIgnored(marks, settings)) return new(CopyIgnoreReason.App, NoFormats);
        if (marks.Formats.Any(format => settings.IgnoredFormats.Contains(format, StringComparer.OrdinalIgnoreCase)))
            return new(CopyIgnoreReason.Format, NoFormats);

        var wanted = marks.Formats.Where(Formats.ContainsKey).Select(format => Formats[format])
            .Where(format => Wanted(format, settings)).ToFrozenSet();
        return wanted.Count == 0 ? new(CopyIgnoreReason.NothingWanted, NoFormats) : new(null, wanted);
    }

    public static FilteredCopy Contents(IReadOnlyList<ClipContent> contents, AppSettings settings)
    {
        var wanted = contents.Where(content => Wanted(content.Format, settings)).ToList();
        var plain = wanted.Where(content => content.Format == ClipFormat.Text).ToArray();
        var text = new List<string>(plain.Length);
        var inspect = !settings.IgnoreRegexp.IsEmpty;
        List<string?>? richText = null;
        foreach (var content in plain)
        {
            var value = inspect ? ClipText.FilterText(content) : ClipText.TextFrom(content);
            if (value is null) return new([], CopyIgnoreReason.Format);
            text.Add(value);
            if (string.IsNullOrWhiteSpace(value))
            {
                richText ??= RichText(wanted, inspect);
                if (!richText.Any(value => value is { Length: > 0 })) wanted.Remove(content);
            }
        }

        if (inspect)
        {
            var hasPlainText = text.Any(value => !string.IsNullOrWhiteSpace(value));
            foreach (var value in richText ?? RichText(wanted, inspect))
            {
                if (value is null) return new([], CopyIgnoreReason.Format);
                text.Add(value);
            }
            if (!hasPlainText)
            {
                foreach (var html in wanted.Where(content => content.Format == ClipFormat.Html))
                {
                    if (ClipText.VisibleHtml(html) is not { } visible) return new([], CopyIgnoreReason.Format);
                    text.Add(visible);
                }
            }
            try
            {
                if (Patterns(settings).Patterns.Any(regex => text.Any(regex.IsMatch)))
                    return new([], CopyIgnoreReason.Format);
            }
            catch (RegexMatchTimeoutException) { return new([], CopyIgnoreReason.Format); }
        }

        return wanted.Count == 0
            ? new([], CopyIgnoreReason.NothingWanted)
            : new(wanted.AsReadOnly(), null);
    }

    private static List<string?> RichText(IEnumerable<ClipContent> contents, bool inspect) =>
        contents.Where(content => content.Format is ClipFormat.Rtf or ClipFormat.Html)
            .Select(content => inspect ? ClipText.FilterText(content) : ClipText.TextFrom(content)).ToList();

    private static bool AppIsIgnored(ClipboardMarks marks, AppSettings settings)
    {
        bool Listed(string? app) => app is not null && settings.IgnoredApps.Contains(app, StringComparer.OrdinalIgnoreCase);

        if (!settings.IgnoreAllAppsExceptListed) return Listed(marks.SourceApp) || Listed(marks.OwnerApp);
        return !Listed(marks.SourceApp) || (!string.IsNullOrEmpty(marks.OwnerApp) && !Listed(marks.OwnerApp) &&
            !string.Equals(marks.OwnerApp, marks.SourceApp, StringComparison.OrdinalIgnoreCase));
    }

    private static bool Wanted(ClipFormat format, AppSettings settings) => format switch
    {
        ClipFormat.Files => settings.SavedKinds.Contains(SavedKind.Files),
        ClipFormat.Image => settings.SavedKinds.Contains(SavedKind.Images),
        ClipFormat.Text or ClipFormat.Rtf or ClipFormat.Html => settings.SavedKinds.Contains(SavedKind.Text),
        _ => false
    };
}
