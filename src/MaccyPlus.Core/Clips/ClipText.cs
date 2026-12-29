using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MaccyPlus.Core;

public static partial class ClipText
{
    public const int PreviewByteLimit = 2 * 1024 * 1024;
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

    public static string PlainText(Clip clip) => PlainText(clip.Contents, clip.Title);

    public static string PlainText(IReadOnlyList<ClipContent> contents, string fallback = "")
        => ReadText(contents, fallback, preview: false).Text;

    public static (string Text, bool Truncated) Preview(IReadOnlyList<ClipContent> contents, string fallback = "")
        => ReadText(contents, fallback, preview: true);

    private static (string Text, bool Truncated) ReadText(IReadOnlyList<ClipContent> contents, string fallback, bool preview)
    {
        var files = Files(preview ? contents.Where(c => c.Length <= PreviewByteLimit).ToArray() : contents);
        if (files.Count > 0) return (string.Join('\n', files), false);

        foreach (var format in new[] { ClipFormat.Text, ClipFormat.Rtf, ClipFormat.Html })
        {
            foreach (var content in contents.Where(item => item.Format == format))
            {
                if (content.Data() is not { } data) continue;
                var truncated = preview && data.Length > PreviewByteLimit;
                var bytes = truncated ? PreviewBytes(data, format) : data.AsSpan();
                var value = Decode(format, bytes);
                if (value.Length > 0 || truncated) return (value, truncated);
            }
        }
        return (fallback, false);
    }

    public static IReadOnlyList<string> Files(Clip clip) => Files(clip.Contents);

    public static IReadOnlyList<string> Files(IReadOnlyList<ClipContent> contents)
    {
        var paths = new List<string>();
        foreach (var content in contents.Where(item => item.Format == ClipFormat.Files))
        {
            var bytes = content.Data();
            if (bytes is null) continue;
            try
            {
                var files = JsonSerializer.Deserialize<string[]>(bytes);
                if (files is not null) paths.AddRange(files.Where(path => !string.IsNullOrEmpty(path)));
            }
            catch (JsonException) { }
        }
        return paths.AsReadOnly();
    }

    public static string Title(Clip clip, bool showSpecialSymbols = true) => Title(clip.Contents, showSpecialSymbols);

    public static string Title(IReadOnlyList<ClipContent> contents, bool showSpecialSymbols = true) =>
        contents.Any(content => content.Format == ClipFormat.Image) ? "" : FormatTitle(Preview(contents).Text, showSpecialSymbols);

    internal static string FormatTitle(string text, bool showSpecialSymbols)
    {
        var title = Shorten(text, 1000).Replace("\uFFFC", "", StringComparison.Ordinal);
        if (!showSpecialSymbols) return title.Trim();

        var start = 0;
        while (start < title.Length && title[start] == ' ') start++;
        var end = title.Length;
        while (end > start && title[end - 1] == ' ') end--;
        return new string('·', start) + title[start..end].ReplaceLineEndings("⏎").Replace('\t', '⇥') +
               new string('·', title.Length - end);
    }

    internal static string Shorten(string text, int maxLength)
    {
        if (text.Length <= maxLength) return text;
        var characters = StringInfo.GetTextElementEnumerator(text);
        for (var i = 0; characters.MoveNext(); i++)
            if (i == maxLength) return text[..characters.ElementIndex];
        return text;
    }

    internal static string? FilterText(ClipContent content)
    {
        if (content.Data() is not { } bytes) return null;
        try
        {
            if (content.Format == ClipFormat.Text) return StrictUtf8.GetString(bytes);
            string text;
            bool complete;
            if (content.Format == ClipFormat.Html)
                text = HtmlToText(bytes, StrictUtf8, out complete);
            else
                text = RtfToText(bytes, out complete);
            return complete ? text : null;
        }
        catch (DecoderFallbackException) { return null; }
    }

    internal static string? VisibleHtml(ClipContent content)
    {
        if (content.Data() is not { } bytes) return null;
        try
        {
            var text = HtmlToText(bytes, StrictUtf8, out var complete, visible: true);
            return complete ? text : null;
        }
        catch (Exception ex) when (ex is DecoderFallbackException or RegexMatchTimeoutException) { return null; }
    }

    internal static string TextFrom(ClipContent content) => content.Data() is { } bytes ? Decode(content.Format, bytes) : "";

    private static string Decode(ClipFormat format, ReadOnlySpan<byte> bytes) => format switch
    {
        ClipFormat.Text => Encoding.UTF8.GetString(bytes),
        ClipFormat.Rtf => RtfToText(bytes),
        ClipFormat.Html => HtmlToText(bytes),
        _ => ""
    };

    private static ReadOnlySpan<byte> PreviewBytes(byte[] bytes, ClipFormat format)
    {
        var end = PreviewByteLimit;
        if (format is ClipFormat.Text or ClipFormat.Html)
            while (end > 0 && (bytes[end] & 0xc0) == 0x80) end--;
        return bytes.AsSpan(0, end);
    }

    public static string HtmlToText(ReadOnlySpan<byte> bytes) => HtmlToText(bytes, Encoding.UTF8, out _);

    private static string HtmlToText(ReadOnlySpan<byte> bytes, Encoding encoding, out bool complete, bool visible = false)
    {
        var fragment = HtmlFragment(bytes, out complete);
        var text = encoding.GetString(visible ? bytes : fragment);
        var emitFrom = 0;
        var emitTo = text.Length;
        if (visible && fragment.Length != bytes.Length && bytes.Overlaps(fragment, out var offset))
        {
            emitFrom = encoding.GetCharCount(bytes[..offset]);
            emitTo = emitFrom + encoding.GetCharCount(fragment);
        }
        else
        {
            const string startMarker = "<!--StartFragment-->";
            var start = text.IndexOf(startMarker, StringComparison.OrdinalIgnoreCase);
            if (start >= 0)
            {
                emitFrom = start + startMarker.Length;
                var end = text.IndexOf("<!--EndFragment-->", emitFrom, StringComparison.OrdinalIgnoreCase);
                if (end < 0) complete = false;
                else emitTo = end;
            }
        }
        var documentStart = 0;
        if ((text.StartsWith("Version:", StringComparison.OrdinalIgnoreCase) ||
             text.StartsWith("StartHTML:", StringComparison.OrdinalIgnoreCase)) && text.IndexOf('<') is var html && html >= 0)
            documentStart = html;
        if (!visible)
        {
            text = text[Math.Max(documentStart, emitFrom)..emitTo];
            (documentStart, emitFrom, emitTo) = (0, 0, text.Length);
        }

        var output = new StringBuilder();
        string? raw = null;
        var preformatted = false;
        var pendingSpace = false;
        var trailingBreaks = 0;
        var hidden = new Stack<string>();
        for (var i = documentStart; i < text.Length;)
        {
            if (raw is not null)
            {
                var rawStart = i;
                while (true)
                {
                    var closing = text.IndexOf("</" + raw, i, StringComparison.OrdinalIgnoreCase);
                    if (closing < 0) { complete = false; i = text.Length; break; }
                    var after = closing + raw.Length + 2;
                    i = closing;
                    if (after == text.Length || text[after] is '>' or '/' || char.IsWhiteSpace(text[after])) break;
                    i = after;
                }
                if (i == text.Length) break;
                if (visible && raw == "style" && UncertainStylesheet(text[rawStart..i]))
                {
                    complete = false;
                    return "";
                }
                raw = null;
            }

            if (text.AsSpan(i).StartsWith("<!--", StringComparison.Ordinal))
            {
                var end = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                if (end < 0) { complete = false; break; }
                i = end + 3;
                continue;
            }

            if (text[i] == '<' && i + 1 < text.Length && (char.IsAsciiLetter(text[i + 1]) || text[i + 1] is '/' or '!'))
            {
                var end = EndOfTag(text, i + 1);
                if (end < 0) { complete = false; break; }
                var closing = text[i + 1] == '/';
                var nameStart = i + (closing ? 2 : 1);
                var nameEnd = nameStart;
                while (nameEnd < end && !char.IsWhiteSpace(text[nameEnd]) && text[nameEnd] != '/') nameEnd++;
                var tag = text[nameStart..nameEnd].ToLowerInvariant();
                if (!closing && tag is "script" or "style") raw = tag;
                if (visible && raw is null && tag is not ("script" or "style") && !tag.StartsWith('!'))
                {
                    if (hidden.Count > 0)
                    {
                        if (closing)
                        {
                            if (hidden.Pop() != tag) { complete = false; break; }
                        }
                        else
                        {
                            var nested = HtmlVisibility(tag, text.AsSpan(nameEnd, end - nameEnd), insideHidden: true);
                            if (nested is null) { complete = false; break; }
                            if (!VoidHtml.Contains(tag)) hidden.Push(tag);
                        }
                        i = end + 1;
                        continue;
                    }

                    if (!closing)
                    {
                        var visibility = HtmlVisibility(tag, text.AsSpan(nameEnd, end - nameEnd));
                        if (visibility is null) { complete = false; break; }
                        if (visibility == false)
                        {
                            if (!VoidHtml.Contains(tag)) hidden.Push(tag);
                            i = end + 1;
                            continue;
                        }
                    }
                }
                if (i < emitFrom || i >= emitTo || hidden.Count > 0)
                {
                    i = end + 1;
                    continue;
                }
                if (tag == "pre") preformatted = !closing;
                if (tag is "br" or "p" or "div" or "li" or "tr" or "pre")
                {
                    pendingSpace = false;
                    if ((tag == "br" && !closing) || (output.Length > 0 && output[^1] != '\n'))
                    {
                        output.Append('\n');
                        if (tag == "br") trailingBreaks = 0;
                        else trailingBreaks++;
                    }
                }
                i = end + 1;
                continue;
            }

            var next = text.IndexOf('<', i + 1);
            if (next < 0) next = text.Length;
            if (next <= emitFrom || i >= emitTo || hidden.Count > 0)
            {
                i = next;
                continue;
            }
            var segment = DecodeHtmlReferences(text[Math.Max(i, emitFrom)..Math.Min(next, emitTo)], out var resolved);
            complete &= resolved;
            foreach (var ch in segment)
            {
                if (!preformatted && ch is ' ' or '\r' or '\n' or '\t' or '\f')
                {
                    pendingSpace = true;
                    continue;
                }
                if (pendingSpace && output.Length > 0 && output[^1] != '\n') output.Append(' ');
                pendingSpace = false;
                trailingBreaks = 0;
                output.Append(ch);
            }
            i = next;
        }
        complete &= hidden.Count == 0;
        output.Length -= trailingBreaks;
        return output.ToString();
    }

    private static readonly HashSet<string> VoidHtml = new(StringComparer.Ordinal)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr"
    };

    private static readonly Regex CssComments = new(@"/\*.*?\*/", RegexOptions.Singleline, TimeSpan.FromMilliseconds(100));
    private static readonly Regex VisibilityRules = new(@"\b(?:display|visibility|font-size|content-visibility)\s*:|@import\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex ZeroFontSize = new(@"^[+-]?(?:0+(?:\.0*)?|\.0+)(?:[a-z]+|%)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex CssImportant = new(@"!\s*important\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    private static bool UncertainStylesheet(string css) =>
        css.Contains('\\') || VisibilityRules.IsMatch(CssComments.Replace(css, ""));

    private static bool? HtmlVisibility(string tag, ReadOnlySpan<char> attributes, bool insideHidden = false)
    {
        var visible = tag != "template";
        while (!(attributes = attributes.TrimStart()).IsEmpty)
        {
            if (attributes[0] == '/') { attributes = attributes[1..]; continue; }
            var length = 0;
            while (length < attributes.Length && !char.IsWhiteSpace(attributes[length]) && attributes[length] is not ('=' or '/'))
                length++;
            if (length == 0) return null;
            var name = attributes[..length].ToString();
            attributes = attributes[length..].TrimStart();

            ReadOnlySpan<char> value = [];
            if (!attributes.IsEmpty && attributes[0] == '=')
            {
                attributes = attributes[1..].TrimStart();
                if (attributes.IsEmpty) return null;
                if (attributes[0] is '"' or '\'')
                {
                    var end = attributes[1..].IndexOf(attributes[0]) + 1;
                    if (end == 0) return null;
                    value = attributes[1..end];
                    attributes = attributes[(end + 1)..];
                }
                else
                {
                    var end = 0;
                    while (end < attributes.Length && !char.IsWhiteSpace(attributes[end])) end++;
                    value = attributes[..end];
                    attributes = attributes[end..];
                }
            }

            if (name.Equals("hidden", StringComparison.OrdinalIgnoreCase)) visible = false;
            if (tag == "link" && name.Equals("rel", StringComparison.OrdinalIgnoreCase) &&
                DecodeHtmlReferences(value.ToString(), out _).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                    .Contains("stylesheet", StringComparer.OrdinalIgnoreCase)) return null;
            if (!name.Equals("style", StringComparison.OrdinalIgnoreCase)) continue;
            var css = DecodeHtmlReferences(value.ToString(), out var resolved);
            if (!resolved || css.Contains('\\')) return null;
            foreach (var declaration in CssComments.Replace(css, "").Split(';'))
            {
                var colon = declaration.IndexOf(':');
                if (colon < 0) continue;
                var property = declaration[..colon].Trim().ToLowerInvariant();
                if (property is not ("display" or "visibility" or "font-size" or "content-visibility")) continue;
                var setting = CssImportant.Replace(declaration[(colon + 1)..], "").Trim().ToLowerInvariant();
                if (setting.Contains('(') || setting is "inherit" or "revert" or "revert-layer") return null;
                var zeroFont = property == "font-size" && ZeroFontSize.IsMatch(setting);
                if (insideHidden && (property == "visibility" && setting == "visible" || property == "font-size" && !zeroFont))
                    return null;
                if ((property, setting) is ("display", "none") or ("visibility", "hidden" or "collapse") or
                    ("content-visibility", "hidden") || zeroFont) visible = false;
            }
        }
        return visible;
    }

    // These HTML5 names are absent from WebUtility's HTML4 table.
    private static readonly Dictionary<string, string> HtmlNames = new(StringComparer.Ordinal)
    {
        ["AMP"] = "&",
        ["ast"] = "*",
        ["bsol"] = "\u005c",
        ["colon"] = ":",
        ["comma"] = ",",
        ["commat"] = "@",
        ["dash"] = "\u2010",
        ["DiacriticalGrave"] = "`",
        ["dollar"] = "$",
        ["equals"] = "=",
        ["excl"] = "!",
        ["grave"] = "`",
        ["GT"] = ">",
        ["Hat"] = "^",
        ["hyphen"] = "\u2010",
        ["lbrace"] = "{",
        ["lbrack"] = "[",
        ["lcub"] = "{",
        ["lowbar"] = "_",
        ["lpar"] = "(",
        ["lsqb"] = "[",
        ["LT"] = "<",
        ["mdash"] = "\u2014",
        ["midast"] = "*",
        ["ndash"] = "\u2013",
        ["NewLine"] = "\u000a",
        ["NoBreak"] = "\u2060",
        ["num"] = "#",
        ["percnt"] = "%",
        ["period"] = ".",
        ["plus"] = "+",
        ["quest"] = "?",
        ["QUOT"] = "\u0022",
        ["rbrace"] = "}",
        ["rbrack"] = "]",
        ["rcub"] = "}",
        ["rpar"] = ")",
        ["rsqb"] = "]",
        ["semi"] = ";",
        ["sol"] = "/",
        ["Tab"] = "\u0009",
        ["UnderBar"] = "_",
        ["verbar"] = "|",
        ["vert"] = "|",
        ["VerticalLine"] = "|",
        ["ZeroWidthSpace"] = "\u200b",
    };

    // HTML permits these named references to omit the semicolon in text.
    private static readonly HashSet<string> LegacyHtmlNames = new((
        "AElig AMP Aacute Acirc Agrave Aring Atilde Auml COPY Ccedil ETH Eacute Ecirc Egrave Euml GT " +
        "Iacute Icirc Igrave Iuml LT Ntilde Oacute Ocirc Ograve Oslash Otilde Ouml QUOT REG THORN Uacute " +
        "Ucirc Ugrave Uuml Yacute aacute acirc acute aelig agrave amp aring atilde auml brvbar ccedil " +
        "cedil cent copy curren deg divide eacute ecirc egrave eth euml frac12 frac14 frac34 gt iacute " +
        "icirc iexcl igrave iquest iuml laquo lt macr micro middot nbsp not ntilde oacute ocirc ograve " +
        "ordf ordm oslash otilde ouml para plusmn pound quot raquo reg sect shy sup1 sup2 sup3 szlig " +
        "thorn times uacute ucirc ugrave uml uuml yacute yen yuml").Split(' '), StringComparer.Ordinal);

    [GeneratedRegex(@"&(?:#(?:[xX][0-9a-fA-F]*|[0-9]*);?|[A-Za-z][A-Za-z0-9]*;?)")]
    private static partial Regex HtmlReference();

    private static string DecodeHtmlReferences(string text, out bool complete)
    {
        var allResolved = true;
        var decoded = HtmlReference().Replace(text, reference =>
        {
            var value = reference.Value;
            var terminated = value.EndsWith(';');
            var name = value[1..(terminated ? ^1 : ^0)];
            var rest = "";
            if (!terminated && name[0] != '#')
            {
                var length = Math.Min(6, name.Length);
                while (length > 0 && !LegacyHtmlNames.Contains(name[..length])) length--;
                if (length == 0) return value;
                rest = name[length..];
                name = name[..length];
            }

            var entity = "&" + name + ";";
            if (!HtmlNames.TryGetValue(name, out var result)) result = WebUtility.HtmlDecode(entity);
            if (result == entity || result.Length == 1 && (result[0] == '\0' || result[0] is >= '\u0080' and <= '\u009f'))
            {
                allResolved = false;
                return value;
            }
            return result + rest;
        });
        complete = allResolved;
        return decoded;
    }

    private static ReadOnlySpan<byte> HtmlFragment(ReadOnlySpan<byte> bytes, out bool complete)
    {
        complete = true;
        if (!bytes.StartsWith("Version:"u8) && !bytes.StartsWith("StartHTML:"u8)) return bytes;
        var header = bytes[..Math.Min(1024, bytes.Length)];
        var start = HeaderOffset(header, "StartFragment:"u8);
        var end = HeaderOffset(header, "EndFragment:"u8);
        if (start > 0 && end >= 0)
        {
            complete = start <= end && end <= bytes.Length;
            if (start <= end && start <= bytes.Length) return bytes[start..Math.Min(end, bytes.Length)];
        }
        return bytes;
    }

    private static int HeaderOffset(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> key)
    {
        var index = bytes.IndexOf(key);
        if (index < 0) return -1;
        var value = bytes[(index + key.Length)..];
        var end = value.IndexOfAny((byte)'\r', (byte)'\n');
        if (end >= 0) value = value[..end];
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var offset) ? offset : -1;
    }

    private static int EndOfTag(string text, int start)
    {
        char quote = '\0';
        for (var i = start; i < text.Length; i++)
        {
            var ch = text[i];
            if (quote != '\0')
            {
                if (ch == quote) quote = '\0';
            }
            else if (ch is '"' or '\'') quote = ch;
            else if (ch == '>') return i;
        }
        return -1;
    }

    private static readonly HashSet<string> RtfDestinations = new(StringComparer.Ordinal)
    {
        "fonttbl", "filetbl", "colortbl", "stylesheet", "listtable", "listoverridetable", "revtbl", "rsidtbl",
        "info", "pict", "object", "objdata", "shp", "shpinst", "nonshppict", "shppict", "themedata", "datastore",
        "header", "headerl", "headerr", "headerf", "footer", "footerl", "footerr", "footerf", "footnote",
        "annotation", "fldinst", "generator", "xmlnstbl", "mmathPr"
    };

    static ClipText() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private readonly record struct RtfState(bool Ignore, int FallbackLength, Encoding Encoding);

    public static string RtfToText(ReadOnlySpan<byte> bytes) => RtfToText(bytes, out _);

    private static string RtfToText(ReadOnlySpan<byte> bytes, out bool complete)
    {
        complete = false;
        if (!bytes.StartsWith("{\\rtf"u8)) return "";
        var output = new StringBuilder();
        var groups = new Stack<RtfState>();
        var state = new RtfState(false, 1, Encoding.GetEncoding(1252));
        var pending = new List<byte>();
        var fallback = 0;
        var valid = true;

        void Flush()
        {
            if (pending.Count == 0) return;
            output.Append(state.Encoding.GetString(CollectionsMarshal.AsSpan(pending)));
            pending.Clear();
        }

        void Byte(byte value)
        {
            if (fallback > 0) fallback--;
            else if (!state.Ignore) pending.Add(value);
        }

        void Character(char value)
        {
            if (fallback > 0) fallback--;
            else if (!state.Ignore)
            {
                Flush();
                output.Append(value);
            }
        }

        for (var i = 0; i < bytes.Length;)
        {
            var ch = bytes[i++];
            switch (ch)
            {
                case (byte)'{':
                    groups.Push(state);
                    fallback = 0;
                    continue;
                case (byte)'}':
                    if (groups.Count == 0) return output.ToString();
                    var parent = groups.Pop();
                    if (state.Encoding != parent.Encoding || state.Ignore != parent.Ignore) Flush();
                    state = parent;
                    fallback = 0;
                    if (groups.Count == 0)
                    {
                        Flush();
                        complete = valid && bytes[i..].IndexOfAnyExcept("\0 \r\n\t"u8) < 0;
                        return output.ToString();
                    }
                    continue;
                case (byte)'\r' or (byte)'\n':
                    continue;
                case not (byte)'\\':
                    Byte(ch);
                    continue;
            }
            if (i >= bytes.Length) break;
            var symbol = bytes[i];
            if (!char.IsAsciiLetter((char)symbol))
            {
                i++;
                switch (symbol)
                {
                    case (byte)'\\' or (byte)'{' or (byte)'}': Byte(symbol); break;
                    case (byte)'\'' when i + 1 < bytes.Length:
                        if (byte.TryParse(bytes.Slice(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)) Byte(value);
                        else valid = false;
                        i += 2;
                        break;
                    case (byte)'~': Character('\u00a0'); break;
                    case (byte)'_': Character('\u2011'); break;
                    case (byte)'-': Character('\u00ad'); break;
                    case (byte)'*': state = state with { Ignore = true }; break;
                }
                continue;
            }

            var wordStart = i;
            while (i < bytes.Length && char.IsAsciiLetter((char)bytes[i])) i++;
            var wordLength = i - wordStart;
            var numberStart = i;
            if (i + 1 < bytes.Length && bytes[i] == '-' && char.IsAsciiDigit((char)bytes[i + 1])) i++;
            while (i < bytes.Length && char.IsAsciiDigit((char)bytes[i])) i++;
            var hasNumber = int.TryParse(bytes[numberStart..i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var number);
            if (i < bytes.Length && bytes[i] == ' ') i++;
            if (wordLength > 24) continue;
            var word = Encoding.ASCII.GetString(bytes.Slice(wordStart, wordLength));
            if (word == "bin" && hasNumber && number >= 0)
            {
                i += Math.Min(number, bytes.Length - i);
                continue;
            }
            if (state.Ignore) continue;
            if (fallback > 0 && word != "u")
            {
                fallback--;
                continue;
            }
            if (RtfDestinations.Contains(word))
            {
                state = state with { Ignore = true };
                continue;
            }

            switch (word)
            {
                case "par" or "line": Character('\n'); break;
                case "tab": Character('\t'); break;
                case "emdash": Character('—'); break;
                case "endash": Character('–'); break;
                case "bullet": Character('•'); break;
                case "lquote": Character('‘'); break;
                case "rquote": Character('’'); break;
                case "ldblquote": Character('“'); break;
                case "rdblquote": Character('”'); break;
                case "uc" when hasNumber: state = state with { FallbackLength = Math.Max(number, 0) }; break;
                case "u" when hasNumber:
                    fallback = 0;
                    Character(unchecked((char)number));
                    fallback = state.FallbackLength;
                    break;
                case "ansi" or "mac" or "pc" or "pca" or "ansicpg":
                    var codePage = word switch
                    {
                        "mac" => 10000, "pc" => 437, "pca" => 850, "ansicpg" when hasNumber => number, _ => 1252
                    };
                    Flush();
                    try { state = state with { Encoding = Encoding.GetEncoding(codePage) }; }
                    catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { valid = false; }
                    break;
            }
        }

        Flush();
        return output.ToString();
    }
}
