using static MaccyPlus.Core.HotkeySpec;

namespace MaccyPlus.Core;

public enum HotkeyPurpose { Popup, DefaultAction, RuleAction }

public readonly record struct HotkeySlot(HotkeyPurpose Purpose, Guid? ActionId = null);

public sealed class HotkeyPlan
{
    public sealed record Request(HotkeySlot Slot, string Name, string? Spec);
    public sealed record Binding(HotkeySlot Slot, string Name, Hotkey Hotkey)
    {
        public uint Modifiers => Hotkey.Modifiers;
        public uint VirtualKey => Hotkey.VirtualKey;
    }

    public IReadOnlyList<Binding> Bindings { get; }
    public IReadOnlyDictionary<HotkeySlot, string> Problems { get; }
    public IReadOnlyDictionary<HotkeySlot, string> Warnings { get; }

    public HotkeyPlan(string? popup, string? defaultAction, IEnumerable<ActionRule> rules, ProviderRegistry registry,
        Func<Hotkey, bool>? typesWithAltGr = null)
        : this(
            new Request[] { new(new(HotkeyPurpose.Popup), "Open MaccyPlus", popup), new(new(HotkeyPurpose.DefaultAction), "Run default action", defaultAction) }
                .Concat(rules.SelectMany(rule => rule.Actions.Select(action =>
                    new Request(new(HotkeyPurpose.RuleAction, action.Id),
                        rule.Name + " / " + (registry.Action(action.Provider)?.Descriptor.Name ?? "Rule action"), action.Shortcut)))),
            typesWithAltGr)
    { }

    public HotkeyPlan(IEnumerable<Request> requests, Func<Hotkey, bool>? typesWithAltGr = null)
    {
        var candidates = new List<Binding>();
        var bindings = new List<Binding>();
        var problems = new Dictionary<HotkeySlot, string>();
        var warnings = new Dictionary<HotkeySlot, string>();
        foreach (var slot in requests.GroupBy(request => request.Slot))
        {
            if (slot.Count() > 1)
            {
                problems[slot.Key] = "More than one action has this ID";
                continue;
            }
            var request = slot.Single();
            if (string.IsNullOrWhiteSpace(request.Spec)) continue;
            if (!Hotkey.TryParse(request.Spec, out var key)) problems[request.Slot] = "Enter a valid shortcut";
            else if (Reserved(key) is { } reason) problems[request.Slot] = reason;
            else candidates.Add(new(request.Slot, request.Name, key));
        }
        foreach (var group in candidates.GroupBy(binding => binding.Hotkey))
        {
            var conflicting = group.ToArray();
            if (conflicting.Length > 1)
            {
                foreach (var binding in conflicting)
                    problems[binding.Slot] = $"Also used by {string.Join(", ", conflicting.Where(other => !ReferenceEquals(other, binding)).Select(other => other.Name))}";
                continue;
            }
            var single = conflicting[0];
            if ((single.Modifiers & (Control | Alt | Win)) == (Control | Alt) && typesWithAltGr?.Invoke(single.Hotkey) == true)
                warnings[single.Slot] = "This shortcut also types a character with AltGr on your current keyboard";
            bindings.Add(single);
        }
        Bindings = bindings;
        Problems = problems;
        Warnings = warnings;
    }

    public static string? Reserved(Hotkey key)
    {
        var m = key.Modifiers;
        var v = key.VirtualKey;
        if (v == 0x7B) return "Windows reserves F12 for the debugger";
        if ((m & (Control | Alt)) == (Control | Alt) && v == 0x2E) return "Windows reserves Ctrl+Alt+Delete";
        if ((v == 0x1B && m is Control or (Control | Shift) or Alt) ||
            (v == 0x09 && (m & Alt) != 0) ||
            (m == Alt && v is 0x20 or 0x73) || v == 0x2C)
            return "Windows uses this shortcut";
        if ((m & Win) == 0) return null;
        if ((v is >= '0' and <= '9' && (m & Alt) == 0) ||
            (m == Win && ("ABCDEFGHIJKLMNOPQRSTUVWXYZ".Contains((char)v) || v is 0x09 or 0x1B or 0x20 or 0xBB or 0xBD or 0xBE
                or 0xBA or 0x13 or 0x0D or >= 0x25 and <= 0x28)) ||
            (m == (Win | Alt) && v is 'B' or 'G' or 'R' or 'M' or 0x26 or 0x28) ||
            (m == (Win | Shift) && v is 'A' or 'C' or 'S' or 'T' or 'V' or 0x09 or 0x25 or 0x27) ||
            (m == (Win | Control) && v is 'D' or 'F' or 'O' or 'Q' or 'V' or 0x20 or 0x73 or 0x25 or 0x27))
            return "Windows uses this shortcut";
        return null;
    }
}
