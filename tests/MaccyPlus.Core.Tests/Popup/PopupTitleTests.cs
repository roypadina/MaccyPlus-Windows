using MaccyPlus.Core;

namespace MaccyPlus.Core.Tests;

public sealed class PopupTitleTests
{
    [Fact]
    public void KeepsBothEndsOfAnOverlongTitle()
    {
        Assert.Equal("abcdefgh…STUVWXYZ", Fit("abcdefghIJKLMNOPQRSTUVWXYZ", 17));
    }

    [Fact]
    public void KeepsTheFirstMatchWhenItWouldBeInTheCut()
    {
        const string title = "start with some words and NEEDLE somewhere far from either end";
        var match = new ClipMatchRange(SearchField.Title, title.IndexOf("NEEDLE", StringComparison.Ordinal), 6);

        Assert.Equal("start…NEEDLE… end", Fit(title, 17, match));
        Assert.Equal("NEED…", Fit(title, 5, match));
    }

    [Fact]
    public void CutsOnlyBetweenGraphemes()
    {
        Assert.Equal("á…👩‍🔬", Fit("ábcd👩‍🔬", 8));
    }

    private static string Fit(string text, int width, ClipMatchRange? match = null)
    {
        string Display(IEnumerable<Range?> parts) => string.Concat(parts.Select(part => part is { } range ? text[range] : "…"));
        return Display(PopupTitle.Fit(text, match, parts => Display(parts).Length <= width));
    }
}
