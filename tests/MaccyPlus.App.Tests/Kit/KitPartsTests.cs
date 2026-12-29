using MaccyPlus.App;
using PadinaKit;
using Pictures;

namespace MaccyPlus.App.Tests;

public sealed class KitPartsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(60, 500, 7, ContactCard.None)]
    [InlineData(61, 0, 6, ContactCard.None)]
    [InlineData(61, 0, 7, ContactCard.Support)]
    public void SupportNeedsMoreThanSixtyPicksAndSevenDays(int picks, int actions, int days, ContactCard expected)
    {
        var feedback = new FeedbackPromptState();
        feedback.Record(FeedbackAnswer.Never, Now);
        Assert.Equal(expected, KitParts.Moment(Now, Now.AddDays(-days), "2.14.0", picks, actions)
            .Choose(feedback, new SupportPromptState()));
    }

    [Fact]
    public void FeedbackUsesIncludeSuccessfulActionsAndKeepSupportAwayForTwoWeeks()
    {
        var feedback = new FeedbackPromptState();
        var support = new SupportPromptState();
        var installed = Now.AddDays(-30);

        Assert.Equal(ContactCard.Feedback, KitParts.Moment(Now, installed, "2.14.0", 1, 9).Choose(feedback, support));
        feedback.RecordShown(Now);
        Assert.Equal(ContactCard.None, KitParts.Moment(Now.AddDays(13), installed, "2.14.0", 61, 0).Choose(feedback, support));
        Assert.Equal(ContactCard.Support, KitParts.Moment(Now.AddDays(14), installed, "2.14.0", 61, 0).Choose(feedback, support));
    }

    [Fact]
    public void ModelSnapshotReportsOnlyBucketsAndDoesNotReadWindowsStartupInPreview()
    {
        using var sample = new Sample(clips: false);

        var settings = UsageFacts.Settings(sample.Model);

        Assert.Equal("3-5", settings["rules"]);
        Assert.Equal("0", settings["pluginSources"]);
        Assert.Equal("0", settings["pluginsOff"]);
        Assert.Equal("false", settings["launchAtLogin"]);
        Assert.Equal("default", settings["popupShortcut"]);
        Assert.DoesNotContain(settings.Values, value => value.Contains("sam-notes", StringComparison.Ordinal));
    }

    [Fact]
    public void TourHasSevenPagesAndTrayOffersTheReleasedNews() => Ui.Run(() =>
    {
        using var sample = new Sample(clips: false);
        Assert.Equal(new[] { "history", "actions", "rules", "shortcuts", "plugins", "agents", "menu" },
            GuidePages.Tour.Select(page => page.Id));
        Assert.All(GuidePages.Tour, page => Assert.False(string.IsNullOrWhiteSpace(page.Picture)));
        var page = Assert.Single(GuidePages.News);
        Assert.Equal("history", page.ShowInGuide);
        var news = Assert.Single(sample.Model.TrayMenu(), entry => entry?.Title == "What's New in MaccyPlus");
        Assert.NotNull(news?.Run);
    });

    [Fact]
    public void ReceiptKeepsThePitchAndTheClosingLine()
    {
        var receipt = KitParts.Receipt(128, 34, Now);
        Assert.Equal("MaccyPlus is free, open source\nand made by one person.\nTip the human behind the clipboard?", receipt.Pitch);
        Assert.EndsWith("at most 3× a year.", receipt.QuietNote);
    }
}
