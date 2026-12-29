using System.Text.RegularExpressions;

namespace MaccyPlus.Core;

public static partial class ValueClassifier
{
    public static IReadOnlySet<ValueKind> Kinds(string text, IReadOnlyList<string>? files = null, bool hasImage = false)
    {
        var result = new HashSet<ValueKind>();
        if (hasImage) result.Add(ValueKind.Image);
        text = text.Trim();
        if (files is { Count: > 0 } || PathPolicy.Kind(text) != WindowsPathKind.None) result.Add(ValueKind.FilePath);
        if (text.Length == 0 && result.Count > 0) return result;
        result.Add(ValueKind.Text);
        if (IsEmail(text)) result.Add(ValueKind.Email);
        if (Color().IsMatch(text)) result.Add(ValueKind.ColorHex);
        if (IsUrl(text)) result.Add(ValueKind.Url);
        if (IsPhone(text)) result.Add(ValueKind.Phone);
        return result;
    }

    public static string Key(ValueKind kind) => kind switch
    {
        ValueKind.Url => "url", ValueKind.Email => "email", ValueKind.Phone => "phone",
        ValueKind.FilePath => "filePath", ValueKind.ColorHex => "colorHex",
        ValueKind.Image => "image", _ => "text",
    };

    public static bool IsEmail(string text) => Email().IsMatch(text);

    public static bool IsUrl(string text)
    {
        if (text.Length == 0 || text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == '\\')) return false;
        if (text.Contains("://", StringComparison.Ordinal))
            return Uri.TryCreate(text, UriKind.Absolute, out var url) &&
                   url.Scheme is "http" or "https" or "ftp" && url.HostNameType != UriHostNameType.Unknown;
        if (!Uri.TryCreate("https://" + text, UriKind.Absolute, out var bare) ||
            bare.HostNameType != UriHostNameType.Dns || bare.UserInfo.Length != 0) return false;
        var host = bare.IdnHost.TrimEnd('.');
        var dot = host.LastIndexOf('.');
        if (dot <= 0 || host[..dot].Split('.').Any(label => !DomainLabel().IsMatch(label))) return false;
        var tld = host[(dot + 1)..];
        return tld.Length == 2 && tld.All(char.IsAsciiLetter) || Tlds.Contains(tld) ||
               tld.StartsWith("xn--", StringComparison.OrdinalIgnoreCase) && DomainLabel().IsMatch(tld);
    }

    private static readonly HashSet<string> Tlds = new(StringComparer.OrdinalIgnoreCase)
    {
        "app", "art", "asia", "biz", "blog", "cloud", "club", "com", "dev", "digital", "edu", "email", "example",
        "global", "gov", "info", "int", "jobs", "live", "mil", "museum", "name", "net", "news", "online",
        "org", "page", "pro", "shop", "site", "store", "tech", "test", "travel", "website", "world", "xyz",
    };

    public static bool IsPhone(string text)
    {
        if (text.Length is < 7 or > 40 || !Phone().IsMatch(text) || Date().IsMatch(text)) return false;
        var digits = text.Count(char.IsAsciiDigit);
        return digits is >= 7 and <= 15 && digits < text.Length;
    }

    [GeneratedRegex(@"\A[A-Z0-9._%+\-]+@[A-Z0-9.\-]+\.[A-Z]{2,}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Email();
    [GeneratedRegex(@"\A#?(?:[0-9A-Fa-f]{8}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{3})\z")]
    private static partial Regex Color();
    [GeneratedRegex(@"\A[a-zA-Z0-9](?:[a-zA-Z0-9\-]{0,61}[a-zA-Z0-9])?\z")]
    private static partial Regex DomainLabel();
    [GeneratedRegex(@"\A\+? *(?:[0-9]+|\([0-9]+\))(?:[ .\-]*([0-9]+|\([0-9]+\)))*\z", RegexOptions.NonBacktracking)]
    private static partial Regex Phone();
    [GeneratedRegex(@"\A(?:[0-9]{4}([-./ ])[0-9]{1,2}\1[0-9]{1,2}|[0-9]{1,2}([-./ ])[0-9]{1,2}\2(?:[0-9]{2}|[0-9]{4}))\z")]
    private static partial Regex Date();
}
