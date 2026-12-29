namespace MaccyPlus.Core.Tests;

public sealed class ClipSearchTests
{
    private static readonly Clip[] Clips = new[] { "foo bar baz", "foo bar zaz", "xxx yyy zzz" }
        .Select(title => new Clip { Contents = [], Title = title }).ToArray();

    [Theory]
    [InlineData(SearchMode.Exact, "", "0,1,2", "||")]
    [InlineData(SearchMode.Exact, "z", "0,1,2", "10:1|8:1|8:1")]
    [InlineData(SearchMode.Exact, "foo", "0,1", "0:3|0:3")]
    [InlineData(SearchMode.Exact, "za", "1", "8:2")]
    [InlineData(SearchMode.Exact, "yyy", "2", "4:3")]
    [InlineData(SearchMode.Exact, "fbb", "", "")]
    [InlineData(SearchMode.Exact, "m", "", "")]
    [InlineData(SearchMode.Regexp, "", "0,1,2", "||")]
    [InlineData(SearchMode.Regexp, "z+", "0,1,2", "10:1|8:1|8:3")]
    [InlineData(SearchMode.Regexp, "z*", "0,1,2", "0:0|0:0|0:0")]
    [InlineData(SearchMode.Regexp, "^foo", "0,1", "0:3|0:3")]
    [InlineData(SearchMode.Regexp, " za", "1", "7:3")]
    [InlineData(SearchMode.Regexp, "[y]+", "2", "4:3")]
    [InlineData(SearchMode.Regexp, "fbb", "", "")]
    [InlineData(SearchMode.Regexp, "m", "", "")]
    [InlineData(SearchMode.Fuzzy, "", "0,1,2", "||")]
    [InlineData(SearchMode.Fuzzy, "z", "1,2,0", "8:1,10:1|8:3|10:1")]
    [InlineData(SearchMode.Fuzzy, "foo", "0,1", "0:3|0:3")]
    [InlineData(SearchMode.Fuzzy, "za", "1,0,2", "5:1,8:2|5:1,9:2|8:3")]
    [InlineData(SearchMode.Fuzzy, "yyy", "2", "4:3")]
    [InlineData(SearchMode.Fuzzy, "fbb", "0,1", "0:1,4:1,8:1|0:1,4:1")]
    [InlineData(SearchMode.Fuzzy, "m", "", "")]
    [InlineData(SearchMode.Mixed, "za", "1", "8:2")]
    [InlineData(SearchMode.Mixed, "z+", "0,1,2", "10:1|8:1|8:3")]
    [InlineData(SearchMode.Mixed, "fbb", "0,1", "0:1,4:1,8:1|0:1,4:1")]
    public void PortsMacRanges(SearchMode mode, string query, string items, string ranges)
    {
        var results = ClipSearch.Search(query, Clips, mode);
        Assert.Equal(items, string.Join(',', results.Select(result => Array.IndexOf(Clips, result.Clip))));
        Assert.Equal(ranges, string.Join('|', results.Select(result =>
            string.Join(',', result.Ranges.Select(range => $"{range.Start}:{range.Length}")))));
    }

    [Theory]
    [InlineData("z", new[] { .08, .08, .10 })]
    [InlineData("foo", new[] { 0.0, 0.0 })]
    [InlineData("za", new[] { .08, .54, .58 })]
    [InlineData("yyy", new[] { .04 })]
    [InlineData("fbb", new[] { 2.0 / 3, 2.0 / 3 })]
    public void PortsMacScores(string query, double[] scores)
    {
        var results = ClipSearch.Search(query, Clips, SearchMode.Fuzzy);
        Assert.Equal(scores.Length, results.Count);
        for (var i = 0; i < scores.Length; i++) Assert.Equal(scores[i], results[i].Score!.Value, 8);
    }

    [Fact]
    public void SearchesLabelsAndNotesAndHandlesInvalidRegex()
    {
        var clip = new Clip { Contents = [], Title = "Invented", Label = "Example", Note = "An example note" };
        Assert.Equal([new(SearchField.Label, 0, 7), new(SearchField.Note, 3, 7)],
            Assert.Single(ClipSearch.Search("EXAMPLE", [clip], SearchMode.Exact)).Ranges);
        Assert.Equal(SearchField.Note,
            Assert.Single(Assert.Single(ClipSearch.Search("note$", [clip], SearchMode.Regexp)).Ranges).Field);
        Assert.NotEmpty(ClipSearch.Search("exmple", [clip], SearchMode.Fuzzy));
        Assert.Empty(ClipSearch.Search("[", [clip], SearchMode.Regexp));
    }
}
