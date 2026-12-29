using MaccyPlus.Core;

namespace MaccyPlus.Core.Tests;

public sealed class UsageFactsTests
{
    [Fact]
    public void OnlyMacKeysWithWindowsEquivalentsAreInTheAppSnapshot()
    {
        // Mac relay schema minus the four kit-owned keys and the three Mac-only settings.
        string[] expected =
        [
            "launchAtLogin", "autoUpdateChecks", "searchMode", "popupPosition", "pinTo",
            "pasteByDefault", "removeFormattingByDefault", "showRecentCopyInMenuBar", "clearOnQuit",
            "storesText", "storesImages", "storesFiles", "historySize", "ignoredApps", "ignoreRegexps",
            "rules", "pluginSources", "clearSystemClipboard", "ignoreEvents", "ignoreAllApps", "ignoredTypes",
            "imageHeight", "previewAuto", "previewDelay", "highlightMatch", "showSpecialSymbols",
            "showSearch", "searchVisibility", "showTitle", "appIcons", "hexSwatch", "showFooter", "sortBy",
            "popupShortcut", "pinShortcut", "deleteShortcut", "previewShortcut", "ruleShortcut",
            "rulesOn", "rulesAutoRun", "actionShortcuts", "pluginsOff"
        ];
        Assert.Equal(expected.Order(), UsageFacts.Settings(new(), [], false, true, default).Keys.Order());
    }

    [Fact]
    public void SnapshotUsesMacBucketsAndNeverIncludesConfiguredValues()
    {
        var settings = new AppSettings
        {
            Size = 149, SearchVisibility = SearchVisibility.DuringSearch, SortBy = SortBy.FirstCopiedAt,
            SavedKinds = [SavedKind.Images], IgnoredApps = ["sample-private.exe"],
            IgnoreRegexp = ["^sample-private$"], IgnoredFormats = ["Sample Private Format"],
            PopupShortcut = "alt+WIN+c", PinShortcut = "Alt+F12", DeleteShortcut = null,
            RunDefaultActionShortcut = "Ctrl+Alt+W", ImageMaxHeight = 41
        };
        ActionRule[] rules =
        [
            new()
            {
                Name = "Sample private rule", Enabled = false, AutoRunDefault = true,
                Actions = [new() { Provider = "builtin.ntfy", Shortcut = "Ctrl+Alt+U",
                    Params = new() { ["topic"] = "sample-private-topic", ["server"] = "https://ntfy.example" } }]
            },
            new(),
            new(),
        ];

        var result = UsageFacts.Settings(settings, rules, true, false, (5, 6));

        Assert.Equal("1-2", result["historySize"]);
        Assert.Equal("3-5", result["rules"]);
        Assert.Equal("1-2", result["rulesOn"]);
        Assert.Equal("1-2", result["rulesAutoRun"]);
        Assert.Equal("1-2", result["actionShortcuts"]);
        Assert.Equal("1-2", result["ignoredApps"]);
        Assert.Equal("1-2", result["ignoreRegexps"]);
        Assert.Equal("1-2", result["ignoredTypes"]);
        Assert.Equal("3-5", result["pluginSources"]);
        Assert.Equal("6-10", result["pluginsOff"]);
        Assert.Equal("default", result["popupShortcut"]);
        Assert.Equal("custom", result["pinShortcut"]);
        Assert.Equal("unset", result["deleteShortcut"]);
        Assert.Equal("true", result["ruleShortcut"]);
        Assert.Equal("custom", result["imageHeight"]);
        Assert.Equal("true", result["launchAtLogin"]);
        Assert.Equal("false", result["autoUpdateChecks"]);
        Assert.Equal("true", result["storesImages"]);
        Assert.Equal("false", result["storesText"]);
        Assert.Equal("false", result["storesFiles"]);
        Assert.Equal("duringSearch", result["searchVisibility"]);
        Assert.Equal("firstCopiedAt", result["sortBy"]);
        Assert.All(result.Values, value => Assert.Matches("^[A-Za-z0-9+-]+$", value));
    }

    [Theory]
    [InlineData(49, "0")]
    [InlineData(149, "1-2")]
    [InlineData(150, "3-5")]
    [InlineData(300, "6-10")]
    [InlineData(550, "11+")]
    public void HistorySizeIsDividedByFiftyBeforeBucketing(int size, string expected) =>
        Assert.Equal(expected, UsageFacts.Settings(new() { Size = size }, [], false, true, default)["historySize"]);
}
