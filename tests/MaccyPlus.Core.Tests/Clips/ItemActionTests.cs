namespace MaccyPlus.Core.Tests;

public sealed class ItemActionTests
{
    [Theory]
    [InlineData(false, false, ItemAction.Copy, ItemAction.Paste)]
    [InlineData(false, true, ItemAction.Copy, ItemAction.PasteWithoutFormatting)]
    [InlineData(true, false, ItemAction.Paste, ItemAction.Copy)]
    [InlineData(true, true, ItemAction.PasteWithoutFormatting, ItemAction.Copy)]
    public void CtrlAndAltMatchMacActions(bool pasteByDefault, bool plainByDefault, ItemAction ctrl, ItemAction alt)
    {
        var settings = new AppSettings { PasteByDefault = pasteByDefault, RemoveFormattingByDefault = plainByDefault };
        Assert.Equal(ctrl, ItemActions.Resolve(ItemModifiers.Ctrl, settings));
        Assert.Equal(alt, ItemActions.Resolve(ItemModifiers.Alt, settings));
        Assert.Equal(ItemModifiers.Ctrl, ItemActions.ModifiersFor(ctrl, settings));
        Assert.Equal(ItemModifiers.Alt, ItemActions.ModifiersFor(alt, settings));
        var shift = (pasteByDefault ? ItemModifiers.Ctrl : ItemModifiers.Alt) | ItemModifiers.Shift;
        Assert.Equal(plainByDefault ? ItemAction.Paste : ItemAction.PasteWithoutFormatting,
            ItemActions.Resolve(shift, settings));
        Assert.Equal(plainByDefault, ItemActions.RemoveFormatting(ItemModifiers.None, settings));
        Assert.Equal(ItemAction.Unknown, ItemActions.Resolve(ItemModifiers.Win | ItemModifiers.Ctrl, settings));
        Assert.Empty(KeyShortcut.ForKey("", settings));
        Assert.Equal(3, KeyShortcut.ForKey("b", settings).Count);
    }

    [Fact]
    public void StackStagesAndAdvancesInSelectionOrder()
    {
        var first = new Clip { Contents = [] };
        var second = new Clip { Contents = [] };
        var stack = new PasteStack([first, second], ItemModifiers.Alt | ItemModifiers.Shift, new());
        Assert.Same(first, stack.Current);
        Assert.True(stack.PasteFirstImmediately);
        Assert.True(stack.RemoveFormatting);
        Assert.Same(second, stack.Advance());
        stack.Interrupt();
        Assert.Null(stack.Current);
        Assert.Null(stack.Advance());
    }
}
