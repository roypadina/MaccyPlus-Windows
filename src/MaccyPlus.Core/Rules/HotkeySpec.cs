using System.Globalization;

namespace MaccyPlus.Core;

public readonly record struct Hotkey(uint Modifiers, uint VirtualKey)
{
    public string Text => HotkeySpec.Format(this);
    public static bool TryParse(string? text, out Hotkey hotkey)
    {
        var success = HotkeySpec.TryParse(text, out var modifiers, out var key);
        hotkey = success ? new(modifiers, key) : default;
        return success;
    }
}

public static class HotkeySpec
{
    public const uint Alt = 1, Control = 2, Shift = 4, Win = 8;
    public const string DefaultPopup = "win+alt+c";

    private static readonly Dictionary<string, uint> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = 0x20, ["Enter"] = 0x0D, ["Return"] = 0x0D, ["Tab"] = 0x09,
        ["Escape"] = 0x1B, ["Esc"] = 0x1B, ["Backspace"] = 0x08, ["Delete"] = 0x08,
        ["Insert"] = 0x2D, ["Ins"] = 0x2D, ["ForwardDelete"] = 0x2E, ["Del"] = 0x2E,
        ["Home"] = 0x24, ["End"] = 0x23, ["PageUp"] = 0x21, ["PgUp"] = 0x21,
        ["PageDown"] = 0x22, ["PgDn"] = 0x22, ["Left"] = 0x25, ["Up"] = 0x26,
        ["Right"] = 0x27, ["Down"] = 0x28, ["Pause"] = 0x13, ["PrintScreen"] = 0x2C, ["PrtSc"] = 0x2C,
        [";"] = 0xBA, ["="] = 0xBB, [","] = 0xBC, ["-"] = 0xBD, ["."] = 0xBE,
        ["/"] = 0xBF, ["\x60"] = 0xC0, ["["] = 0xDB, ["\\"] = 0xDC, ["]"] = 0xDD, ["'"] = 0xDE,
        ["Plus"] = 0xBB, ["Minus"] = 0xBD, ["Comma"] = 0xBC, ["Period"] = 0xBE,
    };
    private const string Shifted = "~!@#$%^&*()_+{}|:\"<>?";
    private const string Unshifted = "\u00601234567890-=[]\\;',./";

    public static bool TryParse(string? spec, out uint modifiers, out uint virtualKey)
    {
        modifiers = virtualKey = 0;
        var text = spec?.Trim() ?? "";
        if (text == "+") text = "Plus";
        else if (text.EndsWith("++", StringComparison.Ordinal)) text = text[..^1] + "Plus";
        var words = text.Split('+', StringSplitOptions.TrimEntries);
        uint flags = 0;
        foreach (var word in words[..^1])
        {
            var flag = word.ToLowerInvariant() switch
            {
                "ctrl" or "control" or "⌃" => Control,
                "alt" or "opt" or "option" or "⌥" => Alt,
                "shift" or "⇧" => Shift,
                "win" or "cmd" or "command" or "⌘" => Win,
                _ => 0u,
            };
            if (flag == 0) return false;
            flags |= flag;
        }

        var key = words[^1];
        if (key.Equals("plus", StringComparison.OrdinalIgnoreCase)) key = "+";
        if (key.Length == 1 && Shifted.IndexOf(key[0]) is var shifted and >= 0)
        {
            key = Unshifted[shifted].ToString();
            flags |= Shift;
        }

        var upper = key.ToUpperInvariant();
        if (upper.Length == 1 && char.IsAsciiLetterOrDigit(upper[0])) virtualKey = upper[0];
        else if (upper.Length > 1 && upper[0] == 'F' && upper[1] != '0' &&
            int.TryParse(upper.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var f) && f is >= 1 and <= 24)
            virtualKey = (uint)(0x70 + f - 1);
        else if (upper.Length == 7 && upper.StartsWith("NUMPAD", StringComparison.Ordinal) && char.IsAsciiDigit(upper[6]))
            virtualKey = (uint)(0x60 + upper[6] - '0');
        else if (!Keys.TryGetValue(key, out virtualKey)) return false;
        modifiers = flags;
        return true;
    }

    public static string Format(Hotkey hotkey)
    {
        var parts = new List<string>(5);
        if ((hotkey.Modifiers & Win) != 0) parts.Add("Win");
        if ((hotkey.Modifiers & Control) != 0) parts.Add("Ctrl");
        if ((hotkey.Modifiers & Alt) != 0) parts.Add("Alt");
        if ((hotkey.Modifiers & Shift) != 0) parts.Add("Shift");
        parts.Add(hotkey.VirtualKey switch
        {
            >= '0' and <= '9' or >= 'A' and <= 'Z' => ((char)hotkey.VirtualKey).ToString(),
            >= 0x70 and <= 0x87 => $"F{hotkey.VirtualKey - 0x70 + 1}",
            >= 0x60 and <= 0x69 => $"NumPad{hotkey.VirtualKey - 0x60}",
            _ => Keys.FirstOrDefault(pair => pair.Value == hotkey.VirtualKey).Key ?? "",
        });
        return string.Join('+', parts);
    }

    public static string DisplayText(string? stored) =>
        Hotkey.TryParse(stored, out var hotkey) ? Format(hotkey) : stored ?? "";
}
