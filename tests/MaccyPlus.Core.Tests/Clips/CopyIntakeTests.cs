namespace MaccyPlus.Core.Tests;

public sealed class CopyIntakeTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory().FullName;
    private readonly TestLog log = new();
    private readonly FakeClipboard clipboard = new();
    private (SettingsStore Settings, History History, CopyIntake Intake) Start()
    {
        var settings = new SettingsStore(folder, log);
        var history = new History(new ClipStore(Path.Combine(folder, "history"), new TestProtector(), log),
            settings, new TestClock(), log);
        return (settings, history, new CopyIntake(clipboard, history, settings, log));
    }

    [Theory]
    [InlineData("exclude")]
    [InlineData("viewer")]
    [InlineData("include")]
    public async Task PrivateMarksNeverReadEvenForTheAppsOwnWrites(string mark)
    {
        var (_, history, intake) = Start();
        using var h = history;
        using var i = intake;
        clipboard.Value = clipboard.Value with
        {
            ExcludeFromMonitors = mark == "exclude",
            ViewerIgnore = mark == "viewer",
            CanIncludeInHistory = mark == "include" ? false : null,
            Own = OwnWrite.ActionResult
        };
        Assert.Equal(CopyState.Ignored, (await intake.TakeIn()).State);
        Assert.Equal(CopyIgnoreReason.Private, intake.IgnoreReason);
        Assert.Equal(0, clipboard.Reads);
        Assert.Empty(history.Items);
    }

    [Fact]
    public async Task DoesNotReadBeforeTheFirstRequestAndConsumesOnlyOnePausedEvent()
    {
        var (settings, history, intake) = Start();
        using var h = history;
        using var i = intake;
        settings.Update(s => s with { IgnoreEvents = true, IgnoreOnlyNextEvent = true });
        Assert.Equal(0, clipboard.MarkReads);
        clipboard.Value = clipboard.Value with { ExcludeFromMonitors = true };
        Assert.Equal(CopyState.Ignored, (await intake.TakeIn()).State);
        Assert.True(settings.Current.IgnoreEvents);
        Assert.True(settings.Current.IgnoreOnlyNextEvent);
        Assert.Equal(CopyState.Ignored, (await intake.TakeIn()).State);
        Assert.Equal(0, clipboard.Reads);

        clipboard.Value = clipboard.Value with { Sequence = 2, ExcludeFromMonitors = false };
        Assert.Equal(CopyState.Ignored, (await intake.TakeIn()).State);
        Assert.False(settings.Current.IgnoreEvents);
        clipboard.Value = clipboard.Value with { Sequence = 3 };
        var taken = await intake.TakeIn();
        Assert.Equal(CopyState.Taken, taken.State);
        Assert.Single(history.Items);
    }

    [Fact]
    public async Task AnEmptyClipboardDoesNotUseUpSkipNext()
    {
        var (settings, history, intake) = Start();
        using var h = history;
        using var i = intake;
        settings.Update(s => s with { IgnoreEvents = true, IgnoreOnlyNextEvent = true });
        var formats = clipboard.Value.Formats;
        clipboard.Value = clipboard.Value with { Sequence = 2, Formats = new HashSet<string>() };
        await intake.TakeIn();
        Assert.True(settings.Current.IgnoreOnlyNextEvent);

        clipboard.Value = clipboard.Value with { Sequence = 3, Formats = formats };
        Assert.Equal(CopyState.Ignored, (await intake.TakeIn()).State);
        Assert.False(settings.Current.IgnoreEvents);
        Assert.Empty(history.Items);
    }

    [Fact]
    public async Task SkipNextIsConsumedOnlyOnceWhenTheClipboardChangesDuringResume()
    {
        var settings = new SettingsStore(folder, log);
        using var history = new History(new ClipStore(Path.Combine(folder, "history"), new TestProtector(), log),
            settings, new TestClock(), log);
        settings.Changed += () =>
        {
            if (!settings.Current.IgnoreEvents)
                clipboard.Value = clipboard.Value with { Sequence = 3 };
        };
        using var intake = new CopyIntake(clipboard, history, settings, log);
        settings.Update(s => s with { IgnoreEvents = true, IgnoreOnlyNextEvent = true });
        clipboard.Value = clipboard.Value with { Sequence = 2 };

        Assert.Equal(CopyState.Ignored, (await intake.TakeIn()).State);
        Assert.Equal(CopyState.Taken, (await intake.TakeIn()).State);
        Assert.Single(history.Items);
    }

    [Fact]
    public async Task IntakeSeesExternalPauseBeforeReadingMarks()
    {
        var (_, history, intake) = Start();
        using var h = history;
        using var i = intake;
        new SettingsBridge(folder, log).SetSetting("ignoreEvents", "true");
        clipboard.Value = clipboard.Value with { Sequence = 2 };

        Assert.Equal(CopyState.Ignored, (await intake.TakeIn()).State);
        Assert.Equal(0, clipboard.Reads);
    }

    [Fact]
    public async Task RenderingDuringPausedMarksDoesNotCreateAnotherCopy()
    {
        var (settings, history, intake) = Start();
        using var h = history;
        using var i = intake;
        settings.Update(s => s with { IgnoreEvents = true });
        clipboard.Value = clipboard.Value with { Sequence = 2 };
        clipboard.StableIdentity = 2;
        var pending = new TaskCompletionSource<ClipboardMarks?>(TaskCreationOptions.RunContinuationsAsynchronously);
        clipboard.PendingMarks = pending.Task;
        var reading = intake.TakeIn();

        settings.Update(s => s with { IgnoreEvents = false });
        clipboard.Value = clipboard.Value with { Sequence = 3 };
        clipboard.PendingMarks = null;
        pending.SetResult(clipboard.Value);

        Assert.Equal(CopyState.Ignored, (await reading).State);
        Assert.Equal(0, clipboard.Reads);
        Assert.Empty(history.Items);
    }

    [Fact]
    public async Task RenderingAfterClearDoesNotCreateAnotherCopy()
    {
        var (_, history, intake) = Start();
        using var h = history;
        using var i = intake;
        clipboard.Value = clipboard.Value with { Sequence = 2 };
        clipboard.StableIdentity = 2;
        var pending = new TaskCompletionSource<IReadOnlyList<ClipContent>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        clipboard.PendingRead = pending.Task;
        var reading = intake.TakeIn();

        history.ClearAll();
        clipboard.Value = clipboard.Value with { Sequence = 3 };
        clipboard.PendingRead = null;
        pending.SetResult(clipboard.Contents);

        await reading;
        Assert.Equal(CopyState.Nothing, (await intake.TakeIn()).State);
        Assert.Empty(history.Items);
    }

    [Fact]
    public async Task DeletingThePickedClipDuringIntakeDoesNotResurrectIt()
    {
        var (_, history, intake) = Start();
        using var h = history;
        using var i = intake;
        var clip = history.Add(clipboard.Contents);
        clipboard.Value = clipboard.Value with { Sequence = 2, Own = OwnWrite.Picked, PickedClipId = clip.Id };
        var pending = new TaskCompletionSource<IReadOnlyList<ClipContent>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        clipboard.PendingRead = pending.Task;
        var reading = intake.TakeIn();

        Assert.True(history.Delete(clip.Id));
        pending.SetResult(clipboard.Contents);

        Assert.Equal(CopyState.Nothing, (await reading).State);
        Assert.Empty(history.Items);
    }

    [Fact]
    public async Task SnapshotSurvivesDedupAndIsClearedOnDelete()
    {
        var (_, history, intake) = Start();
        using var h = history;
        using var i = intake;
        var existing = history.Add([ClipContent.OfText("invented"), new(ClipFormat.Rtf, [1])], "example.exe");
        clipboard.Value = clipboard.Value with { Sequence = 2, CanUploadToCloud = false, OwnerApp = "owner.exe", Own = OwnWrite.Picked };
        var published = new List<CurrentCopy>();
        intake.Taken += published.Add;

        var copy = await intake.TakeIn();
        Assert.Equal(existing.Id, copy.ClipId);
        Assert.Single(copy.Contents!);
        Assert.Equal(2, existing.Contents.Count);
        Assert.Equal("owner.exe", copy.OwnerApp);
        Assert.Equal(OwnWrite.Picked, copy.Own);
        Assert.True(copy.KeepLocal);
        Assert.True(existing.KeepLocal);
        Assert.Same(copy, await intake.TakeIn());
        Assert.Same(copy, Assert.Single(published));

        history.Delete(existing.Id);
        Assert.Equal(CopyState.Nothing, intake.Current.State);
        Assert.Null(intake.Current.Contents);
        Assert.Equal(CopyState.Nothing, (await intake.TakeIn()).State);
    }

    [Fact]
    public async Task RequestsQueueAndChangesDuringReadAreRetriedBeforeAccepting()
    {
        var (_, history, intake) = Start();
        using var h = history;
        using var i = intake;
        var firstRead = new TaskCompletionSource<IReadOnlyList<ClipContent>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        clipboard.PendingRead = firstRead.Task;
        var automatic = new List<CurrentCopy>();
        intake.Taken += automatic.Add;
        var one = intake.TakeIn();
        var two = intake.TakeIn();
        Assert.Equal(1, clipboard.Reads);
        clipboard.Value = clipboard.Value with { Sequence = 2 };
        clipboard.PendingRead = null;
        clipboard.Contents = [ClipContent.OfText("new version")];
        firstRead.SetResult([ClipContent.OfText("stale version")]);
        var result = await one;
        Assert.Same(result, await two);
        Assert.Equal(2u, result.Sequence);
        Assert.Equal(2, clipboard.Reads);
        Assert.Equal("new version", Assert.Single(history.Items).Title);
        Assert.Same(result, Assert.Single(automatic));
    }

    [Fact]
    public async Task GivesUpAfterThreeChangesAndRetriesAnUnreadableSequence()
    {
        var (_, history, intake) = Start();
        using var h = history;
        using var i = intake;
        clipboard.OnRead = () => clipboard.Value = clipboard.Value with { Sequence = clipboard.Sequence + 1 };
        Assert.Equal(CopyState.Unreadable, (await intake.TakeIn()).State);
        Assert.Equal(3, clipboard.Reads);
        Assert.Empty(history.Items);
        clipboard.OnRead = null;
        Assert.Equal(CopyState.Taken, (await intake.TakeIn()).State);
    }

    [Fact]
    public async Task BrokenSettingsPreventReadsUntilAGoodFileAppears()
    {
        File.WriteAllText(Path.Combine(folder, "settings.json"), "[broken");
        var (settings, history, intake) = Start();
        using var h = history;
        using var i = intake;
        Assert.True(settings.Broken);
        clipboard.Value = clipboard.Value with { Sequence = 2 };
        var publishes = 0;
        intake.Taken += _ => publishes++;
        Assert.Equal(CopyState.Ignored, (await intake.TakeIn()).State);
        Assert.Equal(0, clipboard.MarkReads);
        Assert.Equal(0, publishes);

        File.WriteAllText(Path.Combine(folder, "settings.json"), "{}");
        Assert.Equal(CopyState.Taken, (await intake.TakeIn()).State);
        Assert.False(settings.Broken);
        Assert.Equal(1, publishes);
    }

    [Fact]
    public async Task APreviouslyTakenCopyIsUnavailableToShortcutsWhileSettingsCannotBeRead()
    {
        var (_, history, intake) = Start();
        using var h = history;
        using var i = intake;
        clipboard.Value = clipboard.Value with { Sequence = 2 };
        Assert.Equal(CopyState.Taken, (await intake.TakeIn()).State);

        File.WriteAllText(Path.Combine(folder, "settings.json"), "[broken");

        Assert.Equal(CopyState.Ignored, (await intake.TakeIn()).State);
        Assert.Single(history.Items);
        Assert.Equal(1, clipboard.Reads);
    }

    [Fact]
    public async Task ClipboardChangeTakesInNewCopiesAndReplacesIgnoredCurrent()
    {
        var (_, history, intake) = Start();
        using var h = history;
        using var i = intake;
        var taken = new TaskCompletionSource<CurrentCopy>(TaskCreationOptions.RunContinuationsAsynchronously);
        intake.Taken += copy => taken.TrySetResult(copy);
        var states = new List<CopyState>();
        intake.Changed += () => states.Add(intake.Current.State);
        clipboard.Value = clipboard.Value with { Sequence = 2 };
        clipboard.SignalChanged();
        Assert.Equal(2u, (await taken.Task).Sequence);

        clipboard.Value = clipboard.Value with { Sequence = 3, ViewerIgnore = true };
        clipboard.SignalChanged();
        Assert.Equal(CopyState.Ignored, (await intake.TakeIn()).State);
        Assert.Null(intake.Current.Contents);
        Assert.Single(history.Items);
        Assert.Equal([CopyState.Taken, CopyState.Ignored], states);
    }

    [Fact]
    public async Task ResumingWhileMarksArePendingDoesNotAcceptThePausedSequence()
    {
        var (settings, history, intake) = Start();
        using var h = history;
        using var i = intake;
        settings.Update(s => s with { IgnoreEvents = true });
        clipboard.Value = clipboard.Value with { Sequence = 2 };
        var marks = new TaskCompletionSource<ClipboardMarks?>(TaskCreationOptions.RunContinuationsAsynchronously);
        clipboard.PendingMarks = marks.Task;
        var reading = intake.TakeIn();
        settings.Update(s => s with { IgnoreEvents = false });
        marks.SetResult(clipboard.Value);

        Assert.Equal(CopyState.Ignored, (await reading).State);
        Assert.Equal(CopyState.Ignored, (await intake.TakeIn()).State);
        Assert.Equal(0, clipboard.Reads);
        Assert.Empty(history.Items);
    }

    [Fact]
    public async Task FirstShortcutTakesStartupClipboardWithoutFiringTaken()
    {
        var (_, history, intake) = Start();
        using var h = history;
        using var i = intake;
        var automatic = new List<CurrentCopy>();
        intake.Taken += automatic.Add;

        Assert.Equal(CopyState.Taken, (await intake.TakeIn()).State);
        Assert.Single(history.Items);
        Assert.Empty(automatic);

        clipboard.Value = clipboard.Value with { Sequence = 2 };
        clipboard.SignalChanged();
        Assert.Equal(2u, Assert.Single(automatic).Sequence);
    }

    [Fact]
    public async Task ClearAllDiscardsAnInFlightReadAndConsumesItsSequence()
    {
        var (_, history, intake) = Start();
        using var h = history;
        using var i = intake;
        var automatic = new List<CurrentCopy>();
        intake.Taken += automatic.Add;
        clipboard.Value = clipboard.Value with { Sequence = 2 };
        var pending = new TaskCompletionSource<IReadOnlyList<ClipContent>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        clipboard.PendingRead = pending.Task;
        var reading = intake.TakeIn();

        history.ClearAll();
        pending.SetResult(clipboard.Contents);

        Assert.Equal(CopyState.Nothing, (await reading).State);
        Assert.Equal(CopyState.Nothing, (await intake.TakeIn()).State);
        Assert.Empty(history.Items);
        Assert.Empty(automatic);
        clipboard.Value = clipboard.Value with { Sequence = 3 };
        Assert.Equal(CopyState.Taken, (await intake.TakeIn()).State);
    }

    public void Dispose() => Directory.Delete(folder, true);

    private sealed class FakeClipboard : IClipboardPort
    {
        public ClipboardMarks Value { get; set; } = new(1, new HashSet<string> { "cf_unicodetext" }, "example.exe",
            null, null, false, false, null, null, OwnWrite.None);
        public uint Sequence => Value.Sequence;
        public uint? StableIdentity { get; set; }
        public uint CopyIdentity => StableIdentity ?? Sequence;
        public int MarkReads { get; private set; }
        public int Reads { get; private set; }
        public Action? OnRead { get; set; }
        public IReadOnlyList<ClipContent> Contents { get; set; } = [ClipContent.OfText("invented")];
        public Task<ClipboardMarks?>? PendingMarks { get; set; }
        public Task<IReadOnlyList<ClipContent>?>? PendingRead { get; set; }
        public event Action? Changed;
        public void SignalChanged() => Changed?.Invoke();
        public Task<ClipboardMarks?> Marks()
        {
            MarkReads++;
            return PendingMarks ?? Task.FromResult<ClipboardMarks?>(Value);
        }
        public Task<IReadOnlyList<ClipContent>?> Read(ClipboardMarks marks, IReadOnlySet<ClipFormat> wanted)
        {
            Reads++;
            Assert.Contains(ClipFormat.Text, wanted);
            OnRead?.Invoke();
            return PendingRead ?? Task.FromResult<IReadOnlyList<ClipContent>?>(Contents);
        }
        public Task<uint?> Write(IReadOnlyList<ClipContent> contents, OwnWrite own, bool keepLocal, uint? onlyIf = null,
            CancellationToken stop = default) =>
            throw new NotSupportedException();
        public Task Clear() => throw new NotSupportedException();
    }
}
