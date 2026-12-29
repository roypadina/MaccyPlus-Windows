using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace MaccyPlus.Core;

public static class ClipText
{
    private const int MaxInput = 2 * 1024 * 1024;

    public static string PlainText(Clip clip) => PlainText(clip.Contents, clip.Title);

    public static string PlainText(IReadOnlyList<ClipContent> contents, string fallback = "")
    {
        var files = Files(contents);
        if (files.Count > 0) return string.Join('\n', files);

        foreach (var format in new[] { ClipFormat.Text, ClipFormat.Rtf, ClipFormat.Html })
        {
            foreach (var content in contents.Where(item => item.Format == format))
            {
                var value = TextFrom(content);
                if (value.Length > 0) return value;
            }
        }
        return fallback;
    }

    public static IReadOnlyList<string> Files(Clip clip) => Files(clip.Contents);

    public static IReadOnlyList<string> Files(IReadOnlyList<ClipContent> contents)
    {
        var paths = new List<string>();
        foreach (var content in contents.Where(item => item.Format == ClipFormat.Files && item.Length <= MaxInput))
        {
            var bytes = content.Data();
            if (bytes is null || bytes.Length > MaxInput) continue;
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
        contents.Any(content => content.Format == ClipFormat.Image) ? "" : FormatTitle(PlainText(contents), showSpecialSymbols);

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

    internal static string TextFrom(ClipContent content)
    {
        if (content.Data() is not { } bytes) return "";
        return content.Format switch
        {
            ClipFormat.Text => Encoding.UTF8.GetString(bytes.AsSpan(0, Math.Min(bytes.Length, MaxInput))),
            ClipFormat.Rtf => RtfToText(bytes),
            ClipFormat.Html => HtmlToText(bytes),
            _ => ""
        };
    }

    public static string HtmlToText(ReadOnlySpan<byte> bytes)
    {
        bytes = bytes[..Math.Min(bytes.Length, MaxInput)];
        var text = Encoding.UTF8.GetString(HtmlFragment(bytes));
        const string startMarker = "<!--StartFragment-->";
        var start = text.IndexOf(startMarker, StringComparison.OrdinalIgnoreCase);
        if (start >= 0)
        {
            start += startMarker.Length;
            var end = text.IndexOf("<!--EndFragment-->", start, StringComparison.OrdinalIgnoreCase);
            text = end >= 0 ? text[start..end] : text[start..];
        }
        else if (text.StartsWith("Version:", StringComparison.OrdinalIgnoreCase) && text.IndexOf('<') is var html && html >= 0)
        {
            text = text[html..];
        }

        var output = new StringBuilder();
        string? raw = null;
        var preformatted = false;
        var pendingSpace = false;
        var trailingBreaks = 0;
        for (var i = 0; i < text.Length;)
        {
            if (raw is not null)
            {
                var closing = text.IndexOf("</" + raw, i, StringComparison.OrdinalIgnoreCase);
                if (closing < 0) break;
                i = closing;
                // A longer tag name does not end a raw-text element.
                var after = i + raw.Length + 2;
                if (after < text.Length && text[after] != '>' && !char.IsWhiteSpace(text[after]))
                {
                    i = after;
                    continue;
                }
                raw = null;
            }

            if (text.AsSpan(i).StartsWith("<!--", StringComparison.Ordinal))
            {
                var end = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                if (end < 0) break;
                i = end + 3;
                continue;
            }

            if (text[i] == '<' && i + 1 < text.Length && (char.IsAsciiLetter(text[i + 1]) || text[i + 1] is '/' or '!'))
            {
                var end = EndOfTag(text, i + 1);
                if (end < 0) break;
                var closing = text[i + 1] == '/';
                var nameStart = i + (closing ? 2 : 1);
                var nameEnd = nameStart;
                while (nameEnd < end && !char.IsWhiteSpace(text[nameEnd]) && text[nameEnd] != '/') nameEnd++;
                var tag = text[nameStart..nameEnd].ToLowerInvariant();
                if (!closing && tag is "script" or "style") raw = tag;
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
            var segment = WebUtility.HtmlDecode(text[i..next]);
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
        output.Length -= trailingBreaks;
        return output.ToString();
    }

    private static ReadOnlySpan<byte> HtmlFragment(ReadOnlySpan<byte> bytes)
    {
        if (!bytes.StartsWith("Version:"u8) && !bytes.StartsWith("StartHTML:"u8)) return bytes;
        var header = bytes[..Math.Min(1024, bytes.Length)];
        var start = HeaderOffset(header, "StartFragment:"u8);
        var end = HeaderOffset(header, "EndFragment:"u8);
        if (start > 0 && start <= end && start < bytes.Length) return bytes[start..Math.Min(end, bytes.Length)];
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

    public static string RtfToText(ReadOnlySpan<byte> bytes)
    {
        bytes = bytes[..Math.Min(bytes.Length, MaxInput)];
        if (!bytes.StartsWith("{\\rtf"u8)) return "";
        var output = new StringBuilder();
        var groups = new Stack<RtfState>();
        var state = new RtfState(false, 1, Encoding.GetEncoding(1252));
        var pending = new List<byte>();
        var fallback = 0;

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
                    catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { }
                    break;
            }
        }

        Flush();
        return output.ToString();
    }
}
