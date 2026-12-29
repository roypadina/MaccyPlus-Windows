using MaccyPlus.Core;

namespace MaccyPlus.Core.Tests;

public sealed class PopupLayoutTests
{
    [Fact]
    public void PreviewUsesTheLeftSpaceWithoutMovingHistoryOnAHighDpiMonitor()
    {
        var work = new DesktopRect(-1600, 0, 1600, 1000);
        var history = new DesktopRect(-940, 10, 900, 950);
        var preview = PopupLayout.Expand(history, work, 800);
        Assert.True(preview.PreviewLeft);
        Assert.Equal(660, preview.PreviewWidth);
        Assert.Equal(new DesktopRect(-1600, 10, 1560, 950), preview.Bounds);
        Assert.Equal(history, PopupLayout.Expand(history, work, 0).Bounds);
    }

    [Fact]
    public void PreviewUsesTheRightWhenItFits()
    {
        var work = new DesktopRect(0, 0, 1920, 1080);
        var history = new DesktopRect(450, 200, 450, 500);
        var preview = PopupLayout.Expand(history, work, 400);
        Assert.False(preview.PreviewLeft);
        Assert.Equal(new DesktopRect(450, 200, 850, 500), preview.Bounds);
    }

    [Fact]
    public void PreviewAndHistoryFitWhenHistoryAloneFillsTheScreen()
    {
        var work = new DesktopRect(0, 0, 900, 700);
        var preview = PopupLayout.Expand(work, work, 800, minimumHistory: 400, minimumPreview: 320);
        Assert.Equal(320, preview.PreviewWidth);
        Assert.Equal(580, preview.History.Width);
        Assert.Equal(work, preview.Bounds);
    }
}
