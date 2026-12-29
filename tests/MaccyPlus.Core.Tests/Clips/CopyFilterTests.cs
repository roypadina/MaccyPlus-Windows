namespace MaccyPlus.Core.Tests;

public sealed class CopyFilterTests
{
    private static readonly ClipboardMarks Marks = new(1,
        new HashSet<string> { "cf_unicodetext", "HTML format", "Png", "CF_HDROP" },
        "example.exe", null, "writer.exe", false, false, null, false, OwnWrite.None);

    [Theory]
    [InlineData("demo&colon;secret", "demo:secret")]
    [InlineData("demo&period;secret", @"demo\.secret")]
    [InlineData("demo&lowbar;secret", "demo_secret")]
    [InlineData("demo&unresolved;secret", "unrelated")]
    [InlineData("demo&#58secret", "demo:secret")]
    public void HtmlReferencesCannotHidePrivacyMatches(string html, string pattern)
    {
        var content = new ClipContent(ClipFormat.Html, System.Text.Encoding.UTF8.GetBytes($"<div>{html}</div>"));
        Assert.Empty(CopyFilter.Contents([content], new() { IgnoreRegexp = [pattern] }).Contents);
    }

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
    [Theory]
    [InlineData(ClipFormat.Html)]
    [InlineData(ClipFormat.Rtf)]
    public void RichTextCannotHideAnIgnoreMatchBeyondThePreview(ClipFormat format)
    {
        var words = new string('a', 2 * 1024 * 1024) + "IGNORE-ME";
        var source = format == ClipFormat.Html ? "<p>" + words + "</p>" : "{\\rtf1 " + words + "}";
        var settings = new AppSettings { IgnoreRegexp = ["IGNORE-ME"] };
        var result = CopyFilter.Contents([new(format, System.Text.Encoding.UTF8.GetBytes(source))], settings);
        Assert.Equal(CopyIgnoreReason.Format, result.Reason);
        Assert.Empty(result.Contents);
    }

    [Fact]
    public void IncompleteClipboardHtmlFailsClosedEvenWithPlainTextPresent()
    {
        const string header = "Version:1.0\r\nStartFragment:{0:D10}\r\nEndFragment:{1:D10}\r\n";
        var start = string.Format(System.Globalization.CultureInfo.InvariantCulture, header, 0, 0).Length;
        var html = string.Format(System.Globalization.CultureInfo.InvariantCulture, header, start, start + 100) + "<p>sample</p>";
        var settings = new AppSettings { IgnoreRegexp = ["ignore-pattern"] };
        var result = CopyFilter.Contents([ClipContent.OfText("sample"), new(ClipFormat.Html, System.Text.Encoding.UTF8.GetBytes(html))], settings);

        Assert.Equal(CopyIgnoreReason.Format, result.Reason);
        Assert.Empty(result.Contents);
    }

}
