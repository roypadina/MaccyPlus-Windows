using System.Windows;
using System.Windows.Input;
using MaccyPlus.Core;

namespace MaccyPlus.App.Popup;

/// <summary>The history pop-up. Part E builds it.</summary>
internal sealed class PopupWindow(AppModel model) : Window
{
    /// <summary>The modifiers that are held now, as clips use them.</summary>
    public static ItemModifiers HeldModifiers
    {
        get
        {
            var held = Keyboard.Modifiers;
            return (held.HasFlag(ModifierKeys.Control) ? ItemModifiers.Ctrl : 0) | (held.HasFlag(ModifierKeys.Alt) ? ItemModifiers.Alt : 0) |
                (held.HasFlag(ModifierKeys.Shift) ? ItemModifiers.Shift : 0) | (held.HasFlag(ModifierKeys.Windows) ? ItemModifiers.Win : 0);
        }
    }

    /// <param name="front">The window that was in front, for "window centre"; 0: none.</param>
    /// <param name="byShortcut">Opened by the global shortcut, whose keys may still be held: a second press moves on (cycle mode).</param>
    public void Open(PopupPosition place, nint front, bool byShortcut) => Show();

    /// <summary>The global shortcut was pressed while the pop-up is open.</summary>
    public void ShortcutPressed() => Dismiss();

    /// <summary>Hides it; nothing happens when it is not open. Tells the model.</summary>
    public void Dismiss()
    {
        if (!IsVisible) return;
        Hide();
        model.PopupClosed();
    }
}
