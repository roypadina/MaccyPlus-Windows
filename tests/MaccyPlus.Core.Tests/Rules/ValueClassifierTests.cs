namespace MaccyPlus.Core.Tests;

public class ValueClassifierTests
{
    [Theory]
    [InlineData("https://example.com/a?b=c", ValueKind.Url, true)]
    [InlineData("ftp://example.com", ValueKind.Url, true)]
    [InlineData("http://localhost:8080", ValueKind.Url, true)]
    [InlineData("www.example.test/path", ValueKind.Url, true)]
    [InlineData("example.co.uk", ValueKind.Url, true)]
    [InlineData("example.com:8080/path", ValueKind.Url, true)]
    [InlineData("sam@example.com", ValueKind.Url, false)]
    [InlineData("sam@example.com", ValueKind.Email, true)]
    [InlineData("see example.com", ValueKind.Url, false)]
    [InlineData("report.pdf", ValueKind.Url, false)]
    [InlineData("https://example.com/with spaces", ValueKind.Url, false)]
    [InlineData("+1 (212) 555-0100", ValueKind.Phone, true)]
    [InlineData("212-555-0100", ValueKind.Phone, true)]
    [InlineData("555 0100", ValueKind.Phone, true)]
    [InlineData("2026-12-30", ValueKind.Phone, false)]
    [InlineData("30.12.2026", ValueKind.Phone, false)]
    [InlineData("12/30/2026", ValueKind.Phone, false)]
    [InlineData("2125550100", ValueKind.Phone, false)]
    [InlineData("call +12125550100", ValueKind.Phone, false)]
    [InlineData("12-34", ValueKind.Phone, false)]
    [InlineData("C:\\Users\\sam", ValueKind.FilePath, true)]
    [InlineData("C:/Users/sam", ValueKind.FilePath, true)]
    [InlineData(@"\\server\share", ValueKind.FilePath, true)]
    [InlineData(@"~\report.txt", ValueKind.FilePath, true)]
    [InlineData("~/report.txt", ValueKind.FilePath, true)]
    [InlineData(@"%NAME%\report.txt", ValueKind.FilePath, true)]
    [InlineData("file:///C:/report.txt", ValueKind.FilePath, true)]
    [InlineData("C:report.txt", ValueKind.FilePath, false)]
    [InlineData("#aabbcc", ValueKind.ColorHex, true)]
    public void ClassifiesWholeValues(string text, ValueKind kind, bool expected) =>
        Assert.Equal(expected, ValueClassifier.Kinds(text).Contains(kind));

    [Fact]
    public void TextIsIndependentOfClipboardFormats()
    {
        Assert.Equal(new[] { ValueKind.Image }, ValueClassifier.Kinds("", hasImage: true));
        Assert.Contains(ValueKind.Text, ValueClassifier.Kinds("example.com", hasImage: true));
        Assert.Contains(ValueKind.FilePath, ValueClassifier.Kinds("", [@"C:\report.txt"]));
    }
}
