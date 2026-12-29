using MaccyPlus.Core;

namespace MaccyPlus.Core.Tests;

public sealed class PopupStateTests
{
    private static readonly Guid[] Rows = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    public void DeletingUsesTheNextClipOrThePreviousClipBeforeTheFooter(int removed, int expected)
    {
        var popup = new PopupState();
        popup.SetRows(Rows, Rows[removed], reset: true);
        popup.SetRows(Rows.Where(id => id != Rows[removed]).ToArray(), Rows[0],
            selectFirst: false, deletionCandidate: id => id != Rows[3]);
        Assert.Equal(Rows[expected], popup.Lead);
    }

    [Theory]
    [InlineData("Ctrl+Q", "Ctrl+Q quits MaccyPlus")]
    [InlineData("Ctrl+Alt+1", "Ctrl+Alt+1 runs action 1")]
    [InlineData("Shift+Escape", "Shift+Escape closes the pop-up")]
    [InlineData("Ctrl+Shift+Down", "Ctrl+Shift+Down extends selection to the last row")]
    [InlineData("Alt+P", null)]
    public void FixedCommandsDescribeTheBindingsReservedByThePopup(string text, string? command)
    {
        Assert.True(Hotkey.TryParse(text, out var key));
        Assert.Equal(command, PopupState.FixedCommand(key));
    }

    [Fact]
    public void OpeningShortcutOnlyPicksAfterASecondPressAndModifierRelease()
    {
        var popup = new PopupState();
        popup.SetRows(Rows, Rows[1], reset: true);
        popup.Open(fromShortcut: true, held: ItemModifiers.Win | ItemModifiers.Alt);
        Assert.Equal(PopupCycle.Opening, popup.Cycle);
        Assert.Equal(PopupCommand.None, popup.Release(ItemModifiers.Win));
        Assert.Equal(PopupCommand.Next, popup.ShortcutPressed(ItemModifiers.Win | ItemModifiers.Alt));
        popup.Move(PopupCommand.Next, wrap: true);
        Assert.Equal(Rows[2], popup.Lead);
        Assert.Equal(PopupCommand.None, popup.Release(ItemModifiers.Alt));
        Assert.Equal(PopupCommand.Pick, popup.Release(ItemModifiers.None));

        popup.Open(fromShortcut: true, held: ItemModifiers.Alt);
        Assert.Equal(PopupCommand.None, popup.Release(ItemModifiers.None));
        Assert.Equal(PopupCommand.Close, popup.ShortcutPressed(ItemModifiers.Alt));
    }

    [Fact]
    public void RangeShrinksAndManualSelectionStaysInPickOrder()
    {
        var popup = new PopupState();
        popup.SetRows(Rows, Rows[2], reset: true);
        popup.Move(PopupCommand.ExtendFirst);
        Assert.Equal(new[] { Rows[2], Rows[1], Rows[0] }, popup.Selected);
        popup.Move(PopupCommand.ExtendNext);
        Assert.Equal(new[] { Rows[2], Rows[1] }, popup.Selected);
        popup.Select(Rows[3], add: true);
        popup.Select(Rows[1], add: true);
        Assert.Equal(new[] { Rows[2], Rows[3] }, popup.Selected);
        popup.SetRows([Rows[1], Rows[3], Rows[2]], Rows[1]);
        Assert.Equal(new[] { Rows[2], Rows[3] }, popup.Selected);
    }

    [Fact]
    public void PinsWinOverControlNavigationAndTheWindowsDeleteKeysBothWork()
    {
        var pinned = new Clip { Contents = [], Pin = "n" };
        var settings = new AppSettings();
        var popup = new PopupState();
        Assert.Equal(PopupCommand.Next, popup.Key('N', ItemModifiers.Ctrl, settings, []).Command);
        Assert.Equal(pinned, popup.Key('N', ItemModifiers.Ctrl, settings, [(pinned, "n")]).Clip);
        Assert.Equal(PopupCommand.Delete, popup.Key(0x2E, ItemModifiers.Alt, settings, []).Command);
        Assert.Equal(PopupCommand.Delete, popup.Key(0x08, ItemModifiers.Alt, settings, []).Command);
        Assert.Equal(PopupCommand.ClearAll, popup.Key(0x08, ItemModifiers.Ctrl | ItemModifiers.Alt | ItemModifiers.Shift, settings, []).Command);
        Assert.Equal(PopupCommand.Preview, popup.Key(0x20, ItemModifiers.Ctrl, settings, []).Command);
        Assert.Equal(8, popup.Key('9', ItemModifiers.Ctrl | ItemModifiers.Alt, settings, []).ActionIndex);
    }

    [Fact]
    public void ShiftRangeStopsAtTheHistoryBoundary()
    {
        var popup = new PopupState();
        popup.SetRows(Rows, Rows[1], reset: true);
        popup.Move(PopupCommand.ExtendLast, canExtend: id => id != Rows[3]);
        Assert.Equal(new[] { Rows[1], Rows[2] }, popup.Selected);
        popup.Move(PopupCommand.Next);
        Assert.Equal(new[] { Rows[3] }, popup.Selected);
    }

    [Fact]
    public void AnEmptySearchDoesNotSelectTheFirstFooterCommand()
    {
        var popup = new PopupState();
        popup.SetRows([Rows[0]], reset: true, selectFirst: false);
        Assert.Null(popup.Lead);
        popup.Move(PopupCommand.Next);
        Assert.Equal(Rows[0], popup.Lead);
    }
}
