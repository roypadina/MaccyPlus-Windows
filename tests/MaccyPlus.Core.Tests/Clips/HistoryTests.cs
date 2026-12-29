namespace MaccyPlus.Core.Tests;

public sealed class HistoryTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory().FullName;
    private readonly TestLog log = new();
    private readonly TestProtector protector = new();
    private readonly TestClock clock = new();
    private ClipStore Store() => new(Path.Combine(folder, "history"), protector, log);
    private SettingsStore Settings() => new(folder, log);

    [Fact]
    public async Task BulkPinUnpinAndDeleteEachPersistWithOneNotification()
    {
        var store = Store();
        var settings = Settings();
        settings.Update(s => s with { Size = 3 });
        using var history = new History(store, settings, clock, log);
        var clips = Enumerable.Range(0, 3).Select(i =>
        {
            clock.Advance();
            return history.Add([ClipContent.OfText($"example {i}")]);
        }).ToArray();
        var ids = clips.Select(clip => clip.Id).ToArray();
        var events = 0;
        history.Changed += () => events++;

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.BeforeStep = _ =>
        {
            entered.TrySetResult();
            release.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        };
        var pinning = history.TogglePinsAsync(ids);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(pinning.IsCompleted);
            Assert.Equal(0, events);
            Assert.All(history.Items, item => Assert.False(item.IsPinned));
        }
        finally { release.TrySetResult(); }
        await pinning;

        Assert.Equal(1, events);
        Assert.Equal(ids, history.Items.Select(clip => clip.Id));
        Assert.All(Store().Load(), item => Assert.True(item.IsPinned));

        settings.Update(s => s with { Size = 2 });
        events = 0;
        await history.TogglePinsAsync(ids);
        Assert.Equal(1, events);
        Assert.Equal(ids.Skip(1).Reverse(), history.Items.Select(clip => clip.Id));
        Assert.All(Store().Load(), item => Assert.False(item.IsPinned));

        await history.DeleteAsync(ids);
        Assert.Equal(2, events);
        Assert.Empty(history.Items);
        Assert.Empty(Store().Load());
    }

    [Fact]
    public void ExistingSupersetWinsAndPreservesMacMetadata()
    {
        var store = Store();
        var settings = Settings();
        using var history = new History(store, settings, clock, log);
        var text = ClipContent.OfText("same");
        var first = history.Add([text, new(ClipFormat.Rtf, [1])], "example.exe", keepLocal: true);
        history.SetTitle(first.Id, "edited title");
        history.SetLabelAndNote(first.Id, "Example session", "invented note");
        history.SetPin(first.Id, "f");
        clock.Advance();
        var dup = history.Add([ClipContent.OfText("same")], "another.exe");

        Assert.Same(first, dup);
        Assert.Equal("example.exe", dup.SourceApp);
        Assert.True(dup.KeepLocal);
        Assert.Equal(2, dup.Contents.Count);
        Assert.Equal(2, dup.Copies);
        Assert.True(dup.FirstCopiedAt < dup.LastCopiedAt);
        Assert.Equal("edited title", dup.Title);
        Assert.Equal("Example session", dup.Label);
        Assert.Equal("invented note", dup.Note);
        Assert.Equal("f", dup.Pin);
        Assert.Equal(first.Id, Assert.Single(Store().Load()).Id);

        clock.Advance();
        history.Add([text, new(ClipFormat.Rtf, [2])]);
        Assert.Equal(2, history.Items.Count);
    }

    [Fact]
    public void LimitsOnlyUnpinnedAndOrdersByAllThreeModes()
    {
        var settings = Settings();
        settings.Update(s => s with { Size = 3 });
        using var history = new History(Store(), settings, clock, log);
        var one = history.Add([ClipContent.OfText("one")]);
        clock.Advance();
        var two = history.Add([ClipContent.OfText("two")]);
        clock.Advance();
        var three = history.Add([ClipContent.OfText("three")]);
        clock.Advance();
        history.Add([ClipContent.OfText("one")]);

        Assert.Equal([one, three, two], history.Items);
        settings.Update(s => s with { SortBy = SortBy.FirstCopiedAt });
        Assert.Equal([three, two, one], history.Items);
        settings.Update(s => s with { SortBy = SortBy.NumberOfCopies });
        Assert.Same(one, history.Items[0]);
        history.SetPin(one.Id, "b");
        history.SetPin(two.Id, "d");
        Assert.True(history.MovePin(two.Id, 0));
        settings.Update(s => s with { PinTo = PinTo.Bottom, Size = 1 });
        Assert.Equal([three, two, one], history.Items);
        Assert.Same(one, history.Latest);

        clock.Advance();
        var four = history.Add([ClipContent.OfText("four")]);
        Assert.Equal([four, two, one], history.Items);
        Assert.Equal([four.Id, two.Id, one.Id], new History(Store(), settings, clock, log).Items.Select(c => c.Id));
        history.Clear();
        Assert.Equal([two, one], history.Items);
        history.ClearAll();
        Assert.Empty(history.Items);
        Assert.Empty(Store().Load());
    }

    [Fact]
    public void PinExhaustionLabelRulesAndLateImageText()
    {
        var settings = Settings();
        settings.Update(s => s with { DeleteShortcut = "Alt+B", TogglePreviewShortcut = "Ctrl+K" });
        using var history = new History(Store(), settings, clock, log);
        var keys = history.AvailablePins;
        Assert.DoesNotContain("a", keys);
        Assert.DoesNotContain("p", keys);
        Assert.DoesNotContain("b", keys);
        Assert.DoesNotContain("k", keys);
        foreach (var key in keys) Assert.True(history.TogglePin(history.Add([ClipContent.OfText(key)]).Id));
        var image = history.Add([new(ClipFormat.Image, [1])]);
        Assert.True(history.TogglePin(image.Id));
        Assert.Equal("", image.Pin);
        Assert.False(history.SetLabelAndNote(image.Id, "line\u2028break", null));
        Assert.False(history.SetLabelAndNote(image.Id, new string('x', 61), null));
        Assert.True(history.SetImageText(image.Id, "recognized"));
        Assert.False(history.SetImageText(image.Id, "late"));
        Assert.Equal("recognized", image.Title);
        history.Delete(image.Id);
        Assert.False(history.SetImageText(image.Id, "too late"));
    }

    [Fact]
    public void WriteFailureIsReportedOnceAndKeepsHistoryUsable()
    {
        var store = Store();
        using var history = new History(store, Settings(), clock, log);
        store.BeforeStep = _ => throw new UnauthorizedAccessException();
        var notices = 0;
        store.WriteFailed += () => notices++;
        var one = history.Add([ClipContent.OfText("one")]);
        var two = history.Add([ClipContent.OfText("two")]);
        Assert.Equal([two, one], history.Items);
        Assert.Equal(1, notices);
        Assert.Empty(Store().Load());
    }

    [Fact]
    public void FailedReplacementCannotEvictACommittedClip()
    {
        var store = Store();
        var settings = Settings();
        settings.Update(s => s with { Size = 1 });
        using var history = new History(store, settings, clock, log);
        var committed = history.Add([ClipContent.OfText("committed")]);
        store.BeforeStep = step => { if (step == "clip") throw new IOException(); };
        clock.Advance();
        history.Add([ClipContent.OfText("temporary")]);
        settings.Update(s => s with { ShowSearch = false });

        Assert.Contains(committed, history.Items);
        Assert.Equal(committed.Id, Assert.Single(Store().Load()).Id);

        store.BeforeStep = null;
        var replacement = history.Add([ClipContent.OfText("replacement")]);
        Assert.Equal(replacement.Id, Assert.Single(Store().Load()).Id);
        Assert.DoesNotContain(committed, history.Items);
    }

    [Fact]
    public void FailedDeleteKeepsTheClipAndOnlyNotifiesOnce()
    {
        var store = Store();
        using var history = new History(store, Settings(), clock, log);
        var a = history.Add([ClipContent.OfText("protected")]);
        var b = history.Add([ClipContent.OfText("removable")]);
        var file = Assert.Single(Directory.GetFiles(Path.Combine(folder, "history"), $"{a.Id:N}.clip"));
        File.Move(file, file + ".held");
        Directory.CreateDirectory(file);
        var notices = 0;
        store.DeleteFailed += () => notices++;

        Assert.False(history.Delete([a.Id, b.Id]));
        Assert.Same(a, Assert.Single(history.Items));
        Assert.False(history.Delete(a.Id));
        Assert.Equal(1, notices);

        Directory.Delete(file);
        File.Move(file + ".held", file);
        Assert.True(history.Delete(a.Id));
        Assert.Empty(Store().Load());
    }

    [Fact]
    public void ClipUpdateCommitsOneChangeAndReplacesOnlyEditableFields()
    {
        var store = Store();
        using var history = new History(store, Settings(), clock, log);
        var first = history.Add([ClipContent.OfText("older pin")]);
        history.SetPin(first.Id, "b");
        var clip = history.Add([ClipContent.OfText("original"), new(ClipFormat.Rtf, [1]), new(ClipFormat.Html, [2])],
            "example.exe", @"C:\demo\example.exe", keepLocal: true);
        history.SetPin(clip.Id, "c");
        clock.Advance();
        history.Add([ClipContent.OfText("original")]);
        var identity = (clip.Id, clip.SourceApp, clip.SourcePath, clip.FirstCopiedAt, clip.LastCopiedAt, clip.Copies, clip.PinOrder, clip.KeepLocal);
        var events = 0;
        history.Changed += () => events++;

        Assert.True(history.UpdateClip(clip.Id, "Alias", " Label ", " Note ", "d", "new\ncontent"));
        Assert.Equal(1, events);
        Assert.Equal(identity, (clip.Id, clip.SourceApp, clip.SourcePath, clip.FirstCopiedAt, clip.LastCopiedAt, clip.Copies, clip.PinOrder, clip.KeepLocal));
        var restored = Store().Load().Single(c => c.Id == clip.Id);
        Assert.Equal(("Alias", "Label", "Note", "d"), (restored.Title, restored.Label, restored.Note, restored.Pin));
        Assert.Equal(ClipFormat.Text, Assert.Single(restored.Contents).Format);
        Assert.Equal("new\ncontent", ClipText.PlainText(restored));

        store.BeforeStep = step => { if (step == "clip") throw new IOException(); };
        Assert.False(history.UpdateClip(clip.Id, "Unsaved", null, null, "e", "unsaved"));
        Assert.Equal("Alias", clip.Title);
        Assert.Equal("new\ncontent", ClipText.PlainText(clip));
        Assert.Equal(1, events);
    }

    public void Dispose() => Directory.Delete(folder, true);
}

internal sealed class TestClock : TimeProvider
{
    private DateTimeOffset now = DateTimeOffset.UnixEpoch;
    public override DateTimeOffset GetUtcNow() => now;
    public void Advance() => now = now.AddSeconds(1);
}
