namespace MaccyPlus.Core;

public enum PopupCycle { Toggle, Opening, Cycle }

public enum PopupCommand
{
    None, Pick, Close, Preview, Clear, ClearAll, Settings, Quit, Pin, Delete, Edit,
    ClearSearch, EraseCharacter, EraseWord, Next, Previous, First, Last,
    ExtendNext, ExtendPrevious, ExtendFirst, ExtendLast, RunAction
}

public readonly record struct PopupKey(PopupCommand Command, Clip? Clip = null, int ActionIndex = -1);

/// <summary>One navigation order, with stable row identities and stack picks in the order chosen.</summary>
public sealed class PopupState
{
    private IReadOnlyList<Guid> rows = [];
    private readonly List<Guid> selected = [];
    private Guid? anchor;
    private Guid[] beforeRange = [];

    public string Search { get; set; } = "";
    public PopupCycle Cycle { get; private set; }
    public Guid? Lead { get; private set; }
    public IReadOnlyList<Guid> Selected => selected;

    public void Open(bool fromShortcut, ItemModifiers held) =>
        Cycle = fromShortcut && held != ItemModifiers.None ? PopupCycle.Opening : PopupCycle.Toggle;

    public PopupCommand ShortcutPressed(ItemModifiers held)
    {
        var release = Release(held);
        if (release != PopupCommand.None) return release;
        if (Cycle == PopupCycle.Toggle) return PopupCommand.Close;
        Cycle = PopupCycle.Cycle;
        return PopupCommand.Next;
    }

    public PopupCommand Release(ItemModifiers held)
    {
        if (held != ItemModifiers.None || Cycle == PopupCycle.Toggle) return PopupCommand.None;
        var pick = Cycle == PopupCycle.Cycle;
        Cycle = PopupCycle.Toggle;
        return pick ? PopupCommand.Pick : PopupCommand.None;
    }

    public void SetRows(IReadOnlyList<Guid> items, Guid? preferred = null, bool reset = false, bool selectFirst = true)
    {
        if (!reset && rows.SequenceEqual(items)) return;
        rows = items;
        var present = items.ToHashSet();
        selected.RemoveAll(id => !present.Contains(id));
        if (reset || selected.Count == 0)
            Select(preferred is { } id && present.Contains(id) ? id : selectFirst && items.Count > 0 ? items[0] : null);
        else
        {
            if (Lead is not { } lead || !selected.Contains(lead)) Lead = selected[^1];
            StartRange();
        }
    }

    public void Select(Guid? id, bool add = false)
    {
        if (!add) selected.Clear();
        if (id is { } value)
        {
            if (!add || !selected.Remove(value)) selected.Add(value);
        }
        Lead = id is { } picked && selected.Contains(picked) ? picked : selected.Count == 0 ? null : selected[^1];
        StartRange();
    }

    private void StartRange()
    {
        anchor = Lead;
        beforeRange = selected.Where(id => id != anchor).ToArray();
    }

    public void Move(PopupCommand command, bool wrap = false, Func<Guid, bool>? canExtend = null)
    {
        if (rows.Count == 0) return;
        var current = IndexOf(Lead);
        var extend = command is PopupCommand.ExtendNext or PopupCommand.ExtendPrevious or PopupCommand.ExtendFirst or PopupCommand.ExtendLast;
        var target = command switch
        {
            PopupCommand.First or PopupCommand.ExtendFirst => 0,
            PopupCommand.Last or PopupCommand.ExtendLast => rows.Count - 1,
            PopupCommand.Previous or PopupCommand.ExtendPrevious => Math.Max(0, current - 1),
            _ => wrap && current == rows.Count - 1 ? 0 : Math.Min(current + 1, rows.Count - 1),
        };
        if (canExtend is not null && command == PopupCommand.First)
        {
            while (target < rows.Count - 1 && !canExtend(rows[target])) target++;
        }
        if (canExtend is not null && command == PopupCommand.Last && current >= 0 && canExtend(rows[current]))
        {
            while (target > current && !canExtend(rows[target])) target--;
            if (target == current && target + 1 < rows.Count) target++;
        }
        if (extend && current >= 0 && canExtend?.Invoke(rows[current]) != false)
        {
            while (target != current && canExtend?.Invoke(rows[target]) == false)
                target += Math.Sign(current - target);

            selected.Clear();
            selected.AddRange(beforeRange);
            var start = Math.Max(0, IndexOf(anchor));
            var step = Math.Sign(target - start);
            for (var i = start; ; i += step)
            {
                if (!selected.Contains(rows[i])) selected.Add(rows[i]);
                if (i == target) break;
            }
            Lead = rows[target];
        }
        else Select(rows[target]);
    }

    private int IndexOf(Guid? id)
    {
        for (var i = 0; i < rows.Count; i++)
            if (rows[i] == id) return i;
        return -1;
    }

    public PopupKey Key(uint key, ItemModifiers modifiers, AppSettings settings, IEnumerable<(Clip Clip, string Key)> shortcuts)
    {
        const ItemModifiers ctrl = ItemModifiers.Ctrl, alt = ItemModifiers.Alt, shift = ItemModifiers.Shift;
        var physical = new Hotkey(NativeModifiers(modifiers), key);
        var command = (key, modifiers) switch
        {
            (0x1B, _) => PopupCommand.Close,
            (0x0D, _) => PopupCommand.Pick,
            (0x08, ctrl | alt) => PopupCommand.Clear,
            (0x08, ctrl | alt | shift) => PopupCommand.ClearAll,
            (0xBC, ctrl) => PopupCommand.Settings,
            ('Q', ctrl) => PopupCommand.Quit,
            _ when IsDelete(physical, settings.DeleteShortcut) => PopupCommand.Delete,
            _ when Matches(physical, settings.PinShortcut) => PopupCommand.Pin,
            _ when Matches(physical, settings.TogglePreviewShortcut) => PopupCommand.Preview,
            _ => PopupCommand.None,
        };
        if (command != PopupCommand.None) return new(command);

        if (modifiers == (ctrl | alt) && key is >= '1' and <= '9')
            return new(PopupCommand.RunAction, ActionIndex: (int)(key - '1'));

        if (modifiers != ItemModifiers.None && ItemActions.Resolve(modifiers, settings) != ItemAction.Unknown)
        {
            foreach (var shortcut in shortcuts)
            {
                if (!Hotkey.TryParse(shortcut.Key, out var binding)) continue;
                if ((physical.Modifiers & binding.Modifiers) == binding.Modifiers && key == binding.VirtualKey)
                    return new(PopupCommand.Pick, shortcut.Clip);
            }
        }

        return new((key, modifiers) switch
        {
            ('U', ctrl) => PopupCommand.ClearSearch,
            ('H', ctrl) => PopupCommand.EraseCharacter,
            ('W', ctrl) => PopupCommand.EraseWord,
            ('E', ctrl | shift) => PopupCommand.Edit,
            (0x28, ItemModifiers.None) or ('N' or 'J', ctrl) => PopupCommand.Next,
            (0x26, ItemModifiers.None) or ('P' or 'K', ctrl) => PopupCommand.Previous,
            (0x28, shift) or ('N', ctrl | shift) => PopupCommand.ExtendNext,
            (0x26, shift) or ('P', ctrl | shift) => PopupCommand.ExtendPrevious,
            (0x28, ctrl | shift or alt | shift or ctrl | alt | shift) or ('N', ctrl | alt | shift) => PopupCommand.ExtendLast,
            (0x26, ctrl | shift or alt | shift or ctrl | alt | shift) or ('P', ctrl | alt | shift) => PopupCommand.ExtendFirst,
            (0x28, ctrl or alt or ctrl | alt) or ('N', ctrl | alt) or (0x22, ItemModifiers.None) => PopupCommand.Last,
            (0x26, ctrl or alt or ctrl | alt) or ('P', ctrl | alt) or (0x21, ItemModifiers.None) => PopupCommand.First,
            _ => PopupCommand.None,
        });
    }

    public static uint NativeModifiers(ItemModifiers flags) =>
        (flags.HasFlag(ItemModifiers.Ctrl) ? HotkeySpec.Control : 0) |
        (flags.HasFlag(ItemModifiers.Alt) ? HotkeySpec.Alt : 0) |
        (flags.HasFlag(ItemModifiers.Shift) ? HotkeySpec.Shift : 0) |
        (flags.HasFlag(ItemModifiers.Win) ? HotkeySpec.Win : 0);

    private static bool Matches(Hotkey physical, string? spec) => Hotkey.TryParse(spec, out var binding) && binding == physical;

    private static bool IsDelete(Hotkey physical, string? spec)
    {
        if (!Hotkey.TryParse(spec, out var binding)) return false;
        return physical == binding || binding.Modifiers == HotkeySpec.Alt && physical.Modifiers == HotkeySpec.Alt &&
            binding.VirtualKey is 0x08 or 0x2E && physical.VirtualKey is 0x08 or 0x2E;
    }
}
