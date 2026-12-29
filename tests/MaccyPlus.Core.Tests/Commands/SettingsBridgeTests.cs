namespace MaccyPlus.Core.Tests;

public class SettingsBridgeTests
{
    [Fact]
    public void InvalidPrivacyPatternDoesNotReplaceSavedPatterns()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var bridge = new SettingsBridge(folder, new RuleLog());
            bridge.SetSetting("ignoreRegexp", """["example"]""");
            Assert.Throws<ActionException>(() => bridge.SetSetting("ignoreRegexp", """["["]"""));
            Assert.Equal("""["example"]""", bridge.GetSetting("ignoreRegexp")!.ToJsonString());
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void TheCommandLineChangesTheFilesTheAppReads()
    {
        var folder = Directory.CreateTempSubdirectory("maccyplus-bridge").FullName;
        try
        {
            var log = new RuleLog();
            var bridge = new SettingsBridge(folder, log);
            int Run(params string[] args) => CommandLine.Run(args, folder, new StringReader(""), new StringWriter(), new StringWriter(), new RuleProtector(),
                readSettings: bridge.Read, updateSettings: bridge.Update);

            Assert.Equal(0, Run("terminals", "add", "tabby.exe"));
            Assert.Equal(0, Run("plugins", "disable", "com.maccyplus.text-transforms"));
            Assert.Equal(0, Run("folders", "add", folder));

            Assert.Contains("tabby.exe", new SettingsStore(folder, log).Current.TerminalApps);
            using var manager = new PluginManager(new(), new MarketplaceStore(folder), (_, _) => false);
            Assert.Single(manager.LocalFolders);
            manager.Reload();
            Assert.Contains(manager.Packages, package => package.Id == "com.maccyplus.text-transforms" && package.State == PluginState.Disabled);
            Assert.NotEmpty(bridge.Read().PluginProviders);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
