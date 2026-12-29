using System.Text.Json;

namespace MaccyPlus.Core;

/// <summary>The Mac relay's settings fields that have a Windows equivalent. Values are flags, choices or buckets.</summary>
public static class UsageFacts
{
    public static IReadOnlyDictionary<string, string> Settings(AppSettings settings, IReadOnlyList<ActionRule> rules,
        bool startsWithWindows, bool checksForUpdates, (int Sources, int Disabled) plugins)
    {
        var defaults = new AppSettings();
        return new Dictionary<string, string>
        {
            ["launchAtLogin"] = Flag(startsWithWindows),
            ["autoUpdateChecks"] = Flag(checksForUpdates),
            ["searchMode"] = Choice(settings.SearchMode),
            ["popupPosition"] = Choice(settings.PopupPosition),
            ["pinTo"] = Choice(settings.PinTo),
            ["pasteByDefault"] = Flag(settings.PasteByDefault),
            ["removeFormattingByDefault"] = Flag(settings.RemoveFormattingByDefault),
            ["showRecentCopyInMenuBar"] = Flag(settings.ShowRecentCopyInMenuBar),
            ["clearOnQuit"] = Flag(settings.ClearOnQuit),
            ["storesText"] = Flag(settings.SavedKinds.Contains(SavedKind.Text)),
            ["storesImages"] = Flag(settings.SavedKinds.Contains(SavedKind.Images)),
            ["storesFiles"] = Flag(settings.SavedKinds.Contains(SavedKind.Files)),
            ["historySize"] = Bucket(settings.Size / 50),
            ["ignoredApps"] = Bucket(settings.IgnoredApps.Length),
            ["ignoreRegexps"] = Bucket(settings.IgnoreRegexp.Length),
            ["rules"] = Bucket(rules.Count),
            ["pluginSources"] = Bucket(plugins.Sources),
            ["clearSystemClipboard"] = Flag(settings.ClearSystemClipboard),
            ["ignoreEvents"] = Flag(settings.IgnoreEvents),
            ["ignoreAllApps"] = Flag(settings.IgnoreAllAppsExceptListed),
            ["ignoredTypes"] = Bucket(settings.IgnoredFormats.Length),
            ["imageHeight"] = Default(settings.ImageMaxHeight == defaults.ImageMaxHeight),
            ["previewAuto"] = Flag(settings.OpenPreviewAutomatically),
            ["previewDelay"] = Default(settings.PreviewDelay == defaults.PreviewDelay),
            ["highlightMatch"] = Choice(settings.HighlightMatch),
            ["showSpecialSymbols"] = Flag(settings.ShowSpecialSymbols),
            ["showSearch"] = Flag(settings.ShowSearch),
            ["searchVisibility"] = Choice(settings.SearchVisibility),
            ["showTitle"] = Flag(settings.ShowTitle),
            ["appIcons"] = Flag(settings.ShowApplicationIcons),
            ["hexSwatch"] = Flag(settings.ShowHexColorSwatch),
            ["showFooter"] = Flag(settings.ShowFooter),
            ["sortBy"] = Choice(settings.SortBy),
            ["popupShortcut"] = Shortcut(settings.PopupShortcut, defaults.PopupShortcut),
            ["pinShortcut"] = Shortcut(settings.PinShortcut, defaults.PinShortcut),
            ["deleteShortcut"] = Shortcut(settings.DeleteShortcut, defaults.DeleteShortcut),
            ["previewShortcut"] = Shortcut(settings.TogglePreviewShortcut, defaults.TogglePreviewShortcut),
            ["ruleShortcut"] = Flag(!string.IsNullOrWhiteSpace(settings.RunDefaultActionShortcut)),
            ["rulesOn"] = Bucket(rules.Count(rule => rule.Enabled)),
            ["rulesAutoRun"] = Bucket(rules.Count(rule => rule.AutoRunDefault)),
            ["actionShortcuts"] = Bucket(rules.Sum(rule => rule.Actions.Count(action => action.Shortcut is not null))),
            ["pluginsOff"] = Bucket(plugins.Disabled),
        };
    }

    /// <summary>Counts registered sources and disabled IDs, including packages whose files are currently absent.</summary>
    public static (int Sources, int Disabled) PluginCounts(string dataFolder)
    {
        var settings = new MarketplaceStore(dataFolder).ReadSettings();
        return (settings.Marketplaces.Count + settings.LocalFolders.Count, settings.Disabled.Count);
    }

    private static string Flag(bool on) => on ? "true" : "false";

    private static string Choice<T>(T value) where T : struct, Enum =>
        JsonNamingPolicy.CamelCase.ConvertName(value.ToString());

    private static string Default(bool unchanged) => unchanged ? "default" : "custom";

    private static string Shortcut(string? value, string? initial) =>
        string.IsNullOrWhiteSpace(value) ? "unset" :
        Default(Hotkey.TryParse(value, out var key) && Hotkey.TryParse(initial, out var usual) && key == usual);

    private static string Bucket(int count) => count switch
    {
        <= 0 => "0", <= 2 => "1-2", <= 5 => "3-5", <= 10 => "6-10", _ => "11+"
    };
}
