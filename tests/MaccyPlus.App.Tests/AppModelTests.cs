using System.Windows.Threading;
using MaccyPlus.Core;
using Pictures;

namespace MaccyPlus.App.Tests;

public sealed class AppModelTests
{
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
