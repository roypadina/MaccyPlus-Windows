namespace MaccyPlus.Core.Tests;

public sealed class CopyFilterTests
{
    private static readonly ClipboardMarks Marks = new(1,
        new HashSet<string> { "cf_unicodetext", "HTML format", "Png", "CF_HDROP" },
        "example.exe", null, "writer.exe", false, false, null, false, OwnWrite.None);

    [Fact]
    public void AppRulesCheckTheForegroundAndOwnerAndSkipOwnWrites()
    {
        var deny = new AppSettings { IgnoredApps = ["WRITER.EXE"] };
        Assert.Equal(CopyIgnoreReason.App, CopyFilter.Decide(Marks, deny).Reason);
        var allow = deny with { IgnoreAllAppsExceptListed = true, IgnoredApps = ["example.exe"] };
        Assert.Equal(CopyIgnoreReason.App, CopyFilter.Decide(Marks, allow).Reason);
        Assert.True(CopyFilter.Decide(Marks with { OwnerApp = null }, allow).Take);
        Assert.True(CopyFilter.Decide(Marks with { OwnerApp = "EXAMPLE.exe" }, allow).Take);
        Assert.True(CopyFilter.Decide(Marks with { Own = OwnWrite.ActionResult }, allow).Take);
        Assert.Equal(CopyIgnoreReason.App, CopyFilter.Decide(Marks with { SourceApp = null }, allow).Reason);
    }

    [Fact]
    public void DecidesFromCaseInsensitiveFormatsBeforeReading()
    {
        var settings = new AppSettings { SavedKinds = [SavedKind.Images, SavedKind.Files] };
        var decide = CopyFilter.Decide(Marks, settings);
        Assert.True(decide.Take);
        Assert.True(decide.Wanted.SetEquals([ClipFormat.Image, ClipFormat.Files]));
        Assert.Equal(CopyIgnoreReason.Format, CopyFilter.Decide(Marks, settings with { IgnoredFormats = ["png"] }).Reason);
        Assert.Equal(CopyIgnoreReason.NothingWanted, CopyFilter.Decide(Marks, settings with { SavedKinds = [] }).Reason);
    }

    [Fact]
    public void EmptyPlainTextNeedsRichTextAndBadPatternsAreSkipped()
    {
        var settings = new AppSettings { IgnoreRegexp = ["[", "demo secret"] };
        var empty = ClipContent.OfText(" \t\n");
        var html = new ClipContent(ClipFormat.Html, "<p>invented</p>"u8.ToArray());
        Assert.Equal(CopyIgnoreReason.NothingWanted, CopyFilter.Contents([empty], settings).Reason);
        Assert.Equal(2, CopyFilter.Contents([empty, html], settings).Contents.Count);
        Assert.Equal(CopyIgnoreReason.Format, CopyFilter.Contents([ClipContent.OfText("demo secret")], settings).Reason);
        Assert.Equal(CopyIgnoreReason.Format, CopyFilter.Contents(
            [new(ClipFormat.Rtf, """{\rtf1 demo secret}"""u8.ToArray())], settings).Reason);
    }

    [Fact]
    public void PathologicalRegexTimesOutAndIgnoresTheCopy()
    {
        var settings = new AppSettings { IgnoreRegexp = [@"\A(a+)+\z"] };
        var text = ClipContent.OfText(new string('a', 60_000) + "!");
        Assert.Equal(CopyIgnoreReason.Format, CopyFilter.Contents([text], settings).Reason);
    }
}
