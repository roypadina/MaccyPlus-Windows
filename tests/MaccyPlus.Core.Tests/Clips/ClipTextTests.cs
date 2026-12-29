using System.Text;

namespace MaccyPlus.Core.Tests;

public sealed class ClipTextTests
{
    [Theory]
    [InlineData("foo", "foo")]
    [InlineData("   foo bar   ", "···foo bar···")]
    [InlineData("\nfoo\nbar\n", "⏎foo⏎bar⏎")]
    [InlineData("\tfoo\tbar\t", "⇥foo⇥bar⇥")]
    [InlineData("a\r\nb", "a⏎b")]
    [InlineData("\uFFFCfoo\uFFFCbar\uFFFC", "foobar")]
    [InlineData("\uFFFC\u0301复制", "\u0301复制")]
    [InlineData("\uFFFD\u200b\uFEFFfoo", "\uFFFD\u200b\uFEFFfoo")]
    public void PortedTitles(string input, string title) => Assert.Equal(title, ClipText.Title([ClipContent.OfText(input)]));

    [Fact]
    public void CapsTitleByTextElementsAndUsesWindowsPaths()
    {
        var emoji = string.Concat(Enumerable.Repeat("🇨🇦", 1000));
        Assert.Equal(emoji, ClipText.Title([ClipContent.OfText(emoji + "x")]));
        Assert.Equal("foo", ClipText.Title([ClipContent.OfText("\n foo\t ")], false));
        var contents = new[] { ClipContent.OfText("ignored flavor"), ClipContent.OfFiles([@"C:\demo\one.txt", @"C:\demo\two.txt"]) };
        Assert.Equal("C:\\demo\\one.txt\nC:\\demo\\two.txt", ClipText.PlainText(contents));
        Assert.Equal(2, ClipText.Files(contents).Count);
        Assert.Equal("", ClipText.Title([new(ClipFormat.Image, [1]), .. contents]));
    }

    [Fact]
    public void RtfReadsGroupsCodePagesUnicodeFallbackAndDestinations()
    {
        var text = """{\rtf1\ansi\ansicpg1251{\fonttbl{\f0 hidden;}}\'cf\'f0\'e8\'e2\'e5\'f2\par {\uc2\u9786ab}\tab {\*\private hidden}\{end\}{\pict\bin3 }{x}}""";
        Assert.Equal("Привет\n☺\t{end}", ClipText.RtfToText(Encoding.ASCII.GetBytes(text)));
        Assert.Equal("😀!", ClipText.RtfToText("""{\rtf1\ansi\uc1\u-10179?\u-8704?!}"""u8));
        Assert.Equal("foo", ClipText.Title([ClipContent.OfText(""), new(ClipFormat.Rtf, """{\rtf1 foo}"""u8.ToArray())]));
        Assert.Equal("fallback title", ClipText.PlainText([new(ClipFormat.Rtf, [0, 1, 2])], "fallback title"));
    }

    [Fact]
    public void HtmlUsesFragmentByteOffsetsOrMarkersAndIgnoresRawText()
    {
        const string prefix = "<html>é outside<!--StartFragment-->";
        const string fragment = "<div>alpha &amp; beta</div><script>secret <tag></script><style>secret</style><p>line<br>next</p>";
        const string suffix = "<!--EndFragment-->outside</html>";
        const string header = "Version:1.0\r\nStartFragment:{0:D10}\r\nEndFragment:{1:D10}\r\n";
        var start = Encoding.UTF8.GetByteCount(string.Format(header, 0, 0) + prefix);
        var end = start + Encoding.UTF8.GetByteCount(fragment);
        var bytes = Encoding.UTF8.GetBytes(string.Format(header, start, end) + prefix + fragment + suffix);
        Assert.Equal("alpha & beta\nline\nnext", ClipText.HtmlToText(bytes));
        Assert.Equal("alpha & beta\nline\nnext", ClipText.HtmlToText(Encoding.UTF8.GetBytes(prefix + fragment + suffix)));
        Assert.Equal("foo", ClipText.HtmlToText("<a href='>'>foo</a>"u8));
        Assert.Equal("safe", ClipText.HtmlToText("<script>x</scriptMore>hidden</script>safe"u8));
    }

    [Fact]
    public void PreviewStopsAtTheByteLimit()
    {
        var input = new string('x', ClipText.PreviewByteLimit - 1) + "é outside";
        var preview = ClipText.Preview([ClipContent.OfText(input)]);
        Assert.True(preview.Truncated);
        Assert.Equal(ClipText.PreviewByteLimit - 1, preview.Text.Length);
    }

    [Theory]
    [InlineData(ClipFormat.Text)]
    [InlineData(ClipFormat.Html)]
    [InlineData(ClipFormat.Rtf)]
    public void PlainTextKeepsTheWholeValueIncludingMultibyteCharacters(ClipFormat format)
    {
        var words = new string('a', 2 * 1024 * 1024 - 1) + "é end";
        var source = format switch
        {
            ClipFormat.Html => "<p>" + words + "</p>",
            ClipFormat.Rtf => "{\\rtf1 " + words.Replace("é", "\\u233?", StringComparison.Ordinal) + "}",
            _ => words
        };
        Assert.True(words == ClipText.PlainText([new(format, Encoding.UTF8.GetBytes(source))]));
    }

}
