using Xunit;

namespace MaccyPlus.Core.Tests;

public sealed class SettingsPackageTextTests
{
    [Fact]
    public void BundledHelpUsesThePackageDescription()
    {
        Assert.Equal("Everyday clipboard text transforms: trim, UPPERCASE, lowercase, strip formatting, and fix keyboard layout.",
            SettingsPackageText.BundledDescription("com.maccyplus.text-transforms"));
        Assert.Equal("Detects terminal-copied, soft-wrapped text and joins it back into one line.",
            SettingsPackageText.BundledDescription("com.maccyplus.unwrap-terminal"));
        Assert.Empty(SettingsPackageText.BundledDescription("example.unknown"));
    }
}
