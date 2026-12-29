using MaccyPlus.Core;

namespace MaccyPlus.Core.Tests;

public sealed class PlatformDecisionTests
{
    [Theory]
    [InlineData(false, true, true, true, PasteStep.Refuse)]
    [InlineData(true, false, true, true, PasteStep.Wait)]
    [InlineData(true, false, true, false, PasteStep.Refuse)]
    [InlineData(true, true, false, true, PasteStep.Refuse)]
    [InlineData(true, true, true, true, PasteStep.Send)]
    public void FocusMustBeSafe(bool exists, bool foreground, bool canInject, bool timeLeft, PasteStep expected) =>
        Assert.Equal(expected, PasteDecision.Focus(exists, foreground, canInject, timeLeft));

    [Theory]
    [InlineData(false, true, true, true, PasteStep.Refuse)]
    [InlineData(true, false, true, true, PasteStep.Refuse)]
    [InlineData(true, true, false, true, PasteStep.Send)]
    [InlineData(true, true, true, true, PasteStep.Wait)]
    [InlineData(true, true, true, false, PasteStep.ReleaseAndSend)]
    public void ClipboardAndModifiersAreCheckedTogether(bool target, bool own, bool held, bool timeLeft, PasteStep expected) =>
        Assert.Equal(expected, PasteDecision.Input(target, own, held, timeLeft));

    [Theory]
    [InlineData(@"C:\Example\tools\sample.EXE", null, true)]
    [InlineData(@"C:\Example\sample.url", null, true)]
    [InlineData(@"C:\Example\sample.ps1.", null, true)]
    [InlineData(@"C:\Example\sample.txt:other", null, true)]
    [InlineData(@"C:\Example\sample.xyz", ".COM;.xYZ", true)]
    [InlineData(@"C:\Example\sample.txt", null, false)]
    public void OnlyRevealProgramsAndScripts(string path, string? pathExt, bool expected) =>
        Assert.Equal(expected, FileLaunchPolicy.RevealOnly(path, pathExt));

    [Fact]
    public void CursorUsesTheDestinationScreenScaleAndWorkArea()
    {
        PopupScreen[] screens =
        [
            new(new(-1920, 0, 1920, 1080), new(-1920, 0, 1920, 1040), 1.5, 1.5),
            new(new(0, 0, 1920, 1080), new(0, 0, 1920, 1040), 1, 1),
        ];
        var placed = PopupPlace.Place(PopupAnchor.Cursor, 400, 300, screens, new(-30, 1030));
        Assert.Equal(new DesktopRect(-600, 590, 600, 450), placed);
    }

    [Fact]
    public void RemovedScreenAndOversizedPopupFitOnTheRemainingScreen()
    {
        PopupScreen[] screens = [new(new(0, 0, 900, 700), new(0, 40, 900, 660), 2, 2)];
        var placed = PopupPlace.Place(PopupAnchor.LastPosition, 700, 500, screens, new(5, 50), last: new(-1500, 20));
        Assert.Equal(new DesktopRect(0, 40, 900, 660), placed);
    }

    [Fact]
    public void StartMessagesRoundTripAndRejectCleanupAndPluginHost()
    {
        var options = StartOptions.Read(["--updated-from", "2.13.0", "--background"]);
        Assert.Equal(new(StartAction.Background, true, "2.13.0"), options);
        Assert.Equal(options, StartMessage.Decode(StartMessage.Encode(options)));
        Assert.Null(StartMessage.Decode(StartMessage.Encode(StartOptions.Read(["--cleanup"]))));
        Assert.Null(StartMessage.Decode("--plugin-host"));
        Assert.Null(StartMessage.Decode("{}"));
        Assert.Null(StartMessage.Decode("{\"Action\":999}"));
        Assert.Throws<ArgumentException>(() => StartOptions.Read(["--open", "--quit"]));
        Assert.Throws<ArgumentException>(() => StartOptions.Read(["--updated-from", "--open"]));
        Assert.Throws<ArgumentException>(() => StartOptions.Read(["--updated-from", "2.13.0", "--update-failed", "2.14.0"]));
    }
}
