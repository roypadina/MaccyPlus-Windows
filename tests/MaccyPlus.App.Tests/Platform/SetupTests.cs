using System.IO;
using MaccyPlus.Core;

namespace MaccyPlus.App.Tests;

public sealed class SetupTests
{
    [Theory]
    [InlineData("--quit", StartAction.Quit)]
    [InlineData("--cleanup", StartAction.Cleanup)]
    [InlineData("--install-update", StartAction.InstallUpdate)]
    [InlineData("--open", StartAction.Open)]
    [InlineData("--background", StartAction.Background)]
    public void KitCommandsAreAccepted(string flag, StartAction action) =>
        Assert.Equal(action, StartOptions.Read([flag]).Action);

    [Fact]
    public void PublishedConsoleAppIsTheOnlyFileInBin()
    {
        if (Environment.GetEnvironmentVariable("MACCYPLUS_PROGRAM") is not { Length: > 0 } folder) return;
        Assert.True(File.Exists(Path.Combine(folder, "MaccyPlus.exe")));
        var cli = Assert.Single(Directory.EnumerateFileSystemEntries(Path.Combine(folder, "bin")));
        Assert.Equal("maccyplus.exe", Path.GetFileName(cli));
    }
}
