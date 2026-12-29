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

    public void Dispose() => Directory.Delete(folder, true);
}

internal sealed class TestClock : TimeProvider
{
    private DateTimeOffset now = DateTimeOffset.UnixEpoch;
    public override DateTimeOffset GetUtcNow() => now;
    public void Advance() => now = now.AddSeconds(1);
}
