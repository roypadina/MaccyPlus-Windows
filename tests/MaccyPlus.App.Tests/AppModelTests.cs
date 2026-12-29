using System.IO;
using System.Windows.Threading;
using MaccyPlus.Core;
using Pictures;

namespace MaccyPlus.App.Tests;

public sealed class AppModelTests
{
    [Fact]
    public Task FailedPauseStaysPausedInMemoryAfterOtherSettingsAreReloaded() => OnSta(async () =>
    {
        using var sample = new Sample(clips: false, rules: false);
        var model = sample.Model;
        Assert.True(model.Settings.Update(settings => settings));
        var backup = Path.Combine(model.DataFolder, "settings.json.bak");
        File.Delete(backup);
        Directory.CreateDirectory(backup);

        Assert.False(model.SetPaused(true, onlyNext: true));
        Assert.True(model.RecordingPaused);
        Assert.False(model.Settings.Current.IgnoreOnlyNextEvent);
        Assert.Contains(sample.Notices.Shown, text => text.Contains("could not be saved"));
        Assert.False(new SettingsStore(model.DataFolder, new QuietLog()).Current.IgnoreEvents);

        Directory.Delete(backup);
        Assert.True(model.Settings.Update(settings => settings with { ShowFooter = false }));
        sample.Clipboard.Copy("discard sample one");
        Assert.Equal(CopyState.Ignored, (await model.Intake.TakeIn()).State);
        sample.Clipboard.Copy("discard sample two");
        Assert.Equal(CopyState.Ignored, (await model.Intake.TakeIn()).State);
        Assert.Empty(model.History.Items);
    });

    [Fact]
    public Task RepairKeepsTheDamagedFileAndLeavesIntakePaused() => OnSta(async () =>
    {
        using var sample = new Sample(clips: false, rules: false);
        var model = sample.Model;
        var settings = Path.Combine(model.DataFolder, "settings.json");
        File.WriteAllText(settings, "{sample damage");
        Assert.False(model.Settings.Reload());
        Assert.True(model.RepairSettings());
        Assert.True(model.RecordingPaused);
        Assert.Equal("{sample damage", File.ReadAllText(settings + ".invalid"));

        sample.Clipboard.Copy("discard until rules are reviewed");
        Assert.Equal(CopyState.Ignored, (await model.Intake.TakeIn()).State);
        Assert.Empty(model.History.Items);
        Assert.True(model.SetPaused(false));
        sample.Clipboard.Copy("record this sample");
        Assert.Equal(CopyState.Taken, (await model.Intake.TakeIn()).State);
    });

    [Fact]
    public Task QuitHonorsTheLastGoodClearPolicyWhenReloadStillFails() => OnSta(async () =>
    {
        using var sample = new Sample(clips: false, rules: false);
        var model = sample.Model;
        model.Settings.Update(s => s with { ClearOnQuit = true, ClearSystemClipboard = true });
        Assert.True(await model.CopyText("invented text"));
        using var locked = FileLock.Take(Path.Combine(model.DataFolder, "settings.json.lock"), TimeSpan.Zero);
        Assert.False(model.Settings.Reload());

        model.EndSession();

        Assert.Empty(sample.Clipboard.Contents);
        Assert.Empty(model.History.Items);
    });

    [Fact]
    public async Task ASettingIsSavedWithAWarningWhenOnlyTheDataLockIsHeld()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var lockPath = Path.Combine(folder, "instance.lock");
            Assert.False(FileLock.IsHeld(lockPath));
            Assert.False(File.Exists(lockPath));
            using var owner = FileLock.Take(lockPath, TimeSpan.Zero);
            Assert.True(FileLock.IsHeld(lockPath));
            var client = new HistoryClient("mpw" + Guid.NewGuid().ToString("N"), () => FileLock.IsHeld(lockPath));
            using var output = new StringWriter();
            using var error = new StringWriter();

            var exit = await Task.Run(() => CommandLine.Run(["settings", "set", "ignoreEvents", "true"],
                folder, TextReader.Null, output, error, new PlainProtector(), client));

            Assert.Equal(0, exit);
            Assert.Contains("did not acknowledge the reload in this Windows session", error.ToString());
            Assert.True(new SettingsStore(folder, new QuietLog()).Current.IgnoreEvents);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task ClearingDuringAnActionDiscardsItsReplacement(bool automatic, bool all) => OnSta(async () =>
    {
        using var sample = new Sample(clips: false, rules: false);
        var model = sample.Model;
        var provider = new PendingTransform();
        model.Registry.Add(provider);
        var config = new ActionConfig { Provider = provider.Descriptor.Id };
        model.Rules.Update(rules => rules.Add(new()
        {
            AutoRunDefault = true,
            Conditions = [new() { Provider = "builtin.kind", Params = new() { ["kind"] = "text" } }],
            Actions = [config],
        }));
        await model.CopyText("invented text");
        var copy = model.Intake.Current with { Own = OwnWrite.None };
        var pending = automatic ? model.Engine.NewCopy(copy) : model.Engine.Run(config, copy);
        await provider.Started.Task;
        await model.Clear(all);
        provider.Result.SetResult(new ActionOutcome.Replace("late result"));
        await pending;
        await model.Intake.TakeIn();

        Assert.Empty(model.History.Items);
        Assert.Equal("invented text", ClipText.PlainText(sample.Clipboard.Contents));
    });

    private sealed class PendingTransform : IActionProvider
    {
        public ProviderDescriptor Descriptor { get; } = new("test.transform", "Transform", "", null,
            ProviderKind.Action, ProviderEngine.Native, [], [], new(SourceKind.Builtin));
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<ActionOutcome> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ActionOutcome> Run(PluginInput input, System.Text.Json.Nodes.JsonObject parameters, CancellationToken stop = default)
        {
            Started.TrySetResult();
            return Result.Task;
        }
    }

    [Fact]
    public Task PasteUsesTheSequenceOfItsOwnWrite() => OnSta(async () =>
    {
        uint? pasted = null;
        using var sample = new Sample(clips: false, rules: false, paste: sequence =>
        {
            pasted = sequence;
            return Task.FromResult(true);
        });
        sample.Model.Settings.Update(settings => settings with { PasteByDefault = true });
        var clip = sample.Add("first selected clip", "example.exe");
        var previous = sample.Clipboard.Sequence;
        sample.Clipboard.Changed += SecondWrite;

        await sample.Model.Pick(clip, ItemModifiers.None);

        Assert.Equal(previous + 1, pasted);
        Assert.Equal(previous + 2, sample.Clipboard.Sequence);

        void SecondWrite()
        {
            sample.Clipboard.Changed -= SecondWrite;
            sample.Clipboard.Write([ClipContent.OfText("another own write")], OwnWrite.ActionResult, keepLocal: false)
                .GetAwaiter().GetResult();
        }
    });

    [Fact]
    public Task DeletingAQueuedClipOrClearingHistoryEndsThePasteStack() => OnSta(async () =>
    {
        using var sample = new Sample(clips: false, rules: false);
        var first = sample.Add("first", "example.exe");
        var second = sample.Add("second", "example.exe");
        await sample.Model.StartStack([first, second], ItemModifiers.None);
        Assert.NotNull(sample.Model.Stack);
        Assert.True(sample.Model.History.Delete(second.Id));
        Assert.Null(sample.Model.Stack);

        await sample.Model.StartStack([first], ItemModifiers.None);
        Assert.NotNull(sample.Model.Stack);
        await sample.Model.Clear(all: true);
        Assert.Null(sample.Model.Stack);
        Assert.Empty(sample.Model.History.Items);
    });

    [Fact]
    public Task CopyTextWritesAsAnActionResultAndSessionEndingClearsIt() => OnSta(async () =>
    {
        using var sample = new Sample(clips: false, rules: false);
        sample.Model.Settings.Update(s => s with { ClearOnQuit = true, ClearSystemClipboard = true });
        Assert.True(await sample.Model.CopyText("invented text"));
        Assert.Equal(OwnWrite.ActionResult, sample.Model.Intake.Current.Own);

        sample.Model.EndSession();

        Assert.Empty(sample.Clipboard.Contents);
        Assert.Empty(sample.Model.History.Items);
    });

    [Fact]
    public Task ActionMatchesFollowChangesToTheSourceAndContents() => OnSta(async () =>
    {
        using var sample = new Sample(clips: false);
        var model = sample.Model;
        var clip = sample.Add("ABC-123", "notepad.exe");
        var original = model.Actions(clip);
        Assert.Same(original, model.Actions(clip));
        Assert.DoesNotContain(await original, action => action.Config.Provider == "builtin.ntfy");

        clip.SourceApp = "msedge.exe";
        Assert.Contains(await model.Actions(clip), action => action.Config.Provider == "builtin.ntfy");

        Assert.True(model.History.UpdateClip(clip.Id, clip.Title, null, null, null, "different text"));
        Assert.DoesNotContain(await model.Actions(clip), action => action.Config.Provider == "builtin.ntfy");
    });

    private static Task OnSta(Func<Task> test)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await test(); completion.SetResult(); }
                catch (Exception error) { completion.SetException(error); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Send); }
            }));
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
