using System.Text.Json.Nodes;

namespace MaccyPlus.Core.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory().FullName;
    private string PathTo(string suffix = "") => Path.Combine(folder, "settings.json" + suffix);

    [Fact]
    public void RepairPreservesBothDamagedFilesAndRestartsWithPausedDefaults()
    {
        File.WriteAllText(PathTo(), "{damaged main");
        File.WriteAllText(PathTo(".bak"), "{damaged backup");
        var store = new SettingsStore(folder, new TestLog());
        Assert.True(store.Broken);
        Assert.True(store.Repair());
        Assert.False(store.Broken);
        Assert.True(store.Current.IgnoreEvents);
        Assert.False(store.Current.IgnoreOnlyNextEvent);
        Assert.Equal(new AppSettings().Size, store.Current.Size);
        Assert.Equal("{damaged main", File.ReadAllText(PathTo(".invalid")));
        Assert.Equal("{damaged backup", File.ReadAllText(PathTo(".bak.invalid")));
        Assert.True(new SettingsStore(folder, new TestLog()).Current.IgnoreEvents);
    }

    [Fact]
    public void UpdatesUseDiskUnderTheLockAndKeepUnknownFields()
    {
        File.WriteAllText(PathTo(), """{"historySize":10000,"previewDelay":1,"future":{"flag":true}}""");
        var a = new SettingsStore(folder, new TestLog());
        var b = new SettingsStore(folder, new TestLog());
        Assert.Equal(999, a.Current.Size);
        Assert.Equal(200, a.Current.PreviewDelay);
        a.Update(s => s with { ShowTitle = false });
        b.Update(s => s with { ShowSearch = false });
        Assert.False(b.Current.ShowTitle);
        var saved = JsonNode.Parse(File.ReadAllText(PathTo()))!;
        Assert.True(saved["future"]!["flag"]!.GetValue<bool>());
        Assert.False(saved["showSearch"]!.GetValue<bool>());
    }

    [Fact]
    public void BadMainIsKeptAndBackupIsUsedUntilBothAreBad()
    {
        var store = new SettingsStore(folder, new TestLog());
        store.Update(s => s with { Size = 401 });
        store.Update(s => s with { Size = 402 });
        File.WriteAllText(PathTo(), "{bad main");
        Assert.Equal(401, new SettingsStore(folder, new TestLog()).Current.Size);
        Assert.Equal("{bad main", File.ReadAllText(PathTo(".invalid")));
        File.WriteAllText(PathTo(".bak"), "{bad backup");
        var broken = new SettingsStore(folder, new TestLog());
        Assert.True(broken.Broken);
        Assert.Equal(200, broken.Current.Size);
        Assert.False(broken.Update(s => s with { Size = 3 }));
        Assert.False(broken.Reload());
        File.WriteAllText(PathTo(), """{"historySize":9}""");
        Assert.True(broken.Reload());
        Assert.Equal(9, broken.Current.Size);
        File.WriteAllText(PathTo(), "{also bad");
        broken.Repair();
        Assert.False(broken.Broken);
        Assert.Equal(200, broken.Current.Size);
    }

    [Fact]
    public void KeyNamesAndDefaultsMatchTheWindowsPreferences()
    {
        var store = new SettingsStore(folder, new TestLog());
        Assert.False(store.Broken);
        Assert.Equal(new WindowSize(450, 800), store.Current.WindowSize);
        Assert.True(store.Update(settings => settings));
        var json = JsonNode.Parse(File.ReadAllText(PathTo()))!;
        Assert.Equal("Win+Alt+C", json["popup"]!.GetValue<string>());
        Assert.Equal("Alt+P", json["pin"]!.GetValue<string>());
        Assert.Equal("Alt+Delete", json["delete"]!.GetValue<string>());
        Assert.Equal("Ctrl+Space", json["togglePreview"]!.GetValue<string>());
        Assert.Null(json["runDefaultAction"]);
        Assert.Equal("lastCopiedAt", json["sortBy"]!.GetValue<string>());
    }

    [Fact]
    public void TakesAnExclusiveLockAndKeepsItsFileWhenReleased()
    {
        var path = Path.Combine(folder, "settings.json.lock");
        using (FileLock.Take(path, TimeSpan.Zero))
            Assert.ThrowsAny<IOException>(() => FileLock.Take(path, TimeSpan.Zero));
        Assert.True(File.Exists(path));
        using var reacquired = FileLock.Take(path, TimeSpan.Zero);
    }

    [Fact]
    public void AccessFailureKeepsTheLastSettingsAndStopsRecordingUntilReload()
    {
        var store = new SettingsStore(folder, new TestLog());
        Assert.True(store.Update(s => s with { IgnoreEvents = true }));
        using (new FileStream(PathTo(), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.False(store.Reload());
            Assert.True(store.Broken);
            Assert.True(store.Current.IgnoreEvents);
            Assert.False(store.Repair());
            Assert.False(File.Exists(PathTo(".invalid")));
        }

        Assert.True(store.Reload());
        Assert.False(store.Broken);
        Assert.True(store.Current.IgnoreEvents);
    }

    [Fact]
    public void QuitReadsCurrentPolicyAndKeepsTheLastGoodPolicyDuringAReadFailure()
    {
        var store = new SettingsStore(folder, new TestLog());
        var editor = new SettingsStore(folder, new TestLog());
        Assert.True(editor.Update(s => s with { ClearOnQuit = true, ClearSystemClipboard = true }));
        Assert.True(store.ReadForQuit().ClearOnQuit);
        using (FileLock.Take(PathTo(".lock"), TimeSpan.Zero))
        {
            var policy = store.ReadForQuit();
            Assert.True(store.Broken);
            Assert.True(policy.ClearOnQuit);
            Assert.True(policy.ClearSystemClipboard);
        }

        Assert.True(editor.Update(s => s with { ClearOnQuit = false }));
        Assert.False(store.ReadForQuit().ClearOnQuit);
        Assert.False(store.Broken);
    }

    [Fact]
    public async Task TheWatcherReportsExternalSettingsAndInvalidPatterns()
    {
        var store = new SettingsStore(folder, new TestLog());
        var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.Changed += () => changed.TrySetResult();
        using var watcher = store.Watch(run => run());
        File.WriteAllText(PathTo(), """{"ignoreRegexp":["[","example:secret"]}""");
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(store.Broken);
        Assert.NotNull(store.IgnorePatternProblem);
        Assert.Empty(CopyFilter.Contents([ClipContent.OfText("example:secret")], store.Current).Contents);
        Assert.Single(CopyFilter.Contents([ClipContent.OfText("ordinary")], store.Current).Contents);
    }

    public void Dispose() => Directory.Delete(folder, true);
}
