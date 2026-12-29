namespace MaccyPlus.Core.Tests;

public class HotkeyPlanTests
{
    [Theory]
    [InlineData("cmd+opt+c", 9u, 67u)]
    [InlineData("⌘+⇧+u", 12u, 85u)]
    [InlineData("ctrl+7", 2u, 55u)]
    [InlineData("ctrl+f24", 2u, 135u)]
    [InlineData("ctrl+return", 2u, 13u)]
    [InlineData("cmd+delete", 8u, 8u)]
    [InlineData("ctrl++", 6u, 187u)]
    [InlineData("ctrl+?", 6u, 191u)]
    public void ParsesAndFormatsMacAndWindowsSpecs(string spec, uint modifiers, uint key)
    {
        Assert.True(Hotkey.TryParse(spec, out var result));
        Assert.Equal(new Hotkey(modifiers, key), result);
        Assert.True(Hotkey.TryParse(result.Text, out var roundTrip));
        Assert.Equal(result, roundTrip);
    }

    [Theory]
    [InlineData("alt+win+c", "Win+Alt+C")]
    [InlineData("Shift+Alt+Ctrl+Delete", "Ctrl+Alt+Shift+Backspace")]
    [InlineData("alt+shift+cmd+ctrl+x", "Win+Ctrl+Alt+Shift+X")]
    public void DisplaysStoredShortcutsInWindowsModifierOrder(string stored, string shown)
    {
        Assert.Equal(shown, HotkeySpec.DisplayText(stored));
    }

    [Fact]
    public void AmbiguousActionIdsNeverGetSlotBindings()
    {
        var slot = new HotkeySlot(HotkeyPurpose.RuleAction, Guid.NewGuid());
        var plan = new HotkeyPlan([new(slot, "First", null), new(slot, "Second", "alt+b")]);
        Assert.Empty(plan.Bindings);
        Assert.NotNull(plan.Problems[slot]);
    }

    [Fact]
    public void AllClashesAreOffAndAltGrIsOnlyAWarning()
    {
        var popup = new HotkeySlot(HotkeyPurpose.Popup);
        var fallback = new HotkeySlot(HotkeyPurpose.DefaultAction);
        var reserved = new HotkeySlot(HotkeyPurpose.RuleAction, Guid.NewGuid());
        var altGr = new HotkeySlot(HotkeyPurpose.RuleAction, Guid.NewGuid());
        var perAction = new HotkeySlot(HotkeyPurpose.RuleAction, Guid.NewGuid());
        var plan = new HotkeyPlan(
        [
            new(popup, "Open MaccyPlus", "cmd+opt+c"),
            new(fallback, "Run default action", "Win+Alt+C"),
            new(reserved, "Reserved action", "win+l"),
            new(altGr, "Sample action", "ctrl+alt+e"),
            new(perAction, "Rule action", "win+opt+c"),
        ], key => key.VirtualKey == 'E');
        Assert.Contains("Run default action", plan.Problems[popup]);
        Assert.Contains("Rule action", plan.Problems[popup]);
        Assert.Contains("Open MaccyPlus", plan.Problems[fallback]);
        Assert.Contains("Open MaccyPlus", plan.Problems[perAction]);
        Assert.Contains("Windows", plan.Problems[reserved]);
        Assert.Contains("AltGr", plan.Warnings[altGr]);
        Assert.Equal(altGr, Assert.Single(plan.Bindings).Slot);
    }
}
