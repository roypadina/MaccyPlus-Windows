namespace MaccyPlus.Core;

[Flags]
public enum ItemModifiers { None = 0, Ctrl = 1, Alt = 2, Shift = 4, Win = 8 }

public enum ItemAction { Unknown, Copy, Paste, PasteWithoutFormatting }

public static class ItemActions
{
    public static ItemAction Resolve(ItemModifiers modifiers, AppSettings settings)
    {
        var paste = settings.PasteByDefault ? ItemModifiers.Ctrl : ItemModifiers.Alt;
        var copy = settings.PasteByDefault ? ItemModifiers.Alt : ItemModifiers.Ctrl;
        if (modifiers == ItemModifiers.None && !settings.PasteByDefault || modifiers == copy) return ItemAction.Copy;
        if (modifiers == ItemModifiers.None || modifiers == paste)
            return settings.RemoveFormattingByDefault ? ItemAction.PasteWithoutFormatting : ItemAction.Paste;
        if (modifiers == (paste | ItemModifiers.Shift))
            return settings.RemoveFormattingByDefault ? ItemAction.Paste : ItemAction.PasteWithoutFormatting;
        return ItemAction.Unknown;
    }

    public static ItemModifiers ModifiersFor(ItemAction action, AppSettings settings)
    {
        var paste = settings.PasteByDefault ? ItemModifiers.Ctrl : ItemModifiers.Alt;
        return action switch
        {
            ItemAction.Copy => settings.PasteByDefault ? ItemModifiers.Alt : ItemModifiers.Ctrl,
            ItemAction.Paste => settings.RemoveFormattingByDefault ? paste | ItemModifiers.Shift : paste,
            ItemAction.PasteWithoutFormatting => settings.RemoveFormattingByDefault ? paste : paste | ItemModifiers.Shift,
            _ => ItemModifiers.None
        };
    }

    public static bool RemoveFormatting(ItemModifiers modifiers, AppSettings settings) =>
        modifiers == ItemModifiers.None ? settings.RemoveFormattingByDefault :
        Resolve(modifiers, settings) == ItemAction.PasteWithoutFormatting;
}

public readonly record struct KeyShortcut(string Key, ItemModifiers Modifiers)
{
    public static IReadOnlyList<KeyShortcut> ForKey(string key, AppSettings settings) =>
        string.IsNullOrEmpty(key) ? [] :
        [
            new(key, ItemModifiers.Ctrl), new(key, ItemModifiers.Alt),
            new(key, (settings.PasteByDefault ? ItemModifiers.Ctrl : ItemModifiers.Alt) | ItemModifiers.Shift)
        ];

    public bool IsVisible(IReadOnlyList<KeyShortcut> shortcuts, ItemModifiers pressed) =>
        shortcuts.Count == 1 || pressed == Modifiers ||
        (Modifiers == ItemModifiers.Ctrl && !shortcuts.Any(shortcut => shortcut.Modifiers == pressed));
}
