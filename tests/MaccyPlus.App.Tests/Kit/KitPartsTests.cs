using System.Windows;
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
    public void ModelSnapshotReportsOnlyBucketsAndDoesNotReadWindowsStartupInPreview() => Ui.Run(() =>
    {
        using var sample = new Sample(clips: false);

        var settings = UsageFacts.Settings(sample.Model);

        Assert.Equal("3-5", settings["rules"]);
        Assert.Equal("0", settings["pluginSources"]);
        Assert.Equal("0", settings["pluginsOff"]);
        Assert.Equal("false", settings["launchAtLogin"]);
        Assert.Equal("default", settings["popupShortcut"]);
        Assert.DoesNotContain(settings.Values, value => value.Contains("sam-notes", StringComparison.Ordinal));
    });

    [Fact]
    public void TourHasSevenPagesAndTrayOffersTheReleasedNews() => Ui.Run(() =>
    {
        using var sample = new Sample(clips: false);
        Assert.Equal(new[] { "history", "actions", "rules", "shortcuts", "plugins", "agents", "menu" },
            GuidePages.Tour(sample.Model).Select(page => page.Id));
        Assert.All(GuidePages.Tour(sample.Model), page => Assert.False(string.IsNullOrWhiteSpace(page.Picture)));
        var adoption = Assert.Single(GuidePages.News, page => page.Id == "guide");
        Assert.Equal("history", adoption.ShowInGuide);
        var updates = Assert.Single(GuidePages.News, page => page.Id == "update-notices");
        Assert.Equal("2.15.0", updates.Introduced);
        Assert.Contains("Drag the pop-up to move it. Use Later for a reminder.", updates.Text);
        Assert.Empty(GuideRules.Check(GuidePages.Tour(sample.Model), GuidePages.News));
        Assert.Contains("## [2.14.1]", KitParts.Changelog);
        var news = Assert.Single(sample.Model.TrayMenu(), entry => entry?.Title == "What's New in MaccyPlus");
        Assert.NotNull(news?.Run);
    });

    [Fact]
    public void GuideAndWelcomeNameTheUsersOwnKeys() => Ui.Run(() =>
    {
        using var sample = new Sample(clips: false);
        var tour = GuidePages.Tour(sample.Model);
        Assert.Equal("Press Win+Alt+C or click the tray icon, then type to search. Enter copies the item, Alt+Enter pastes it, and Alt+P pins it to the top.", tour[0].Text);

        sample.Model.Settings.Update(s => s with { PopupShortcut = "Ctrl+`", PinShortcut = "Ctrl+Shift+P", PasteByDefault = true });
        Assert.Equal("Press Ctrl+` or click the tray icon, then type to search. Enter pastes the item, Alt+Enter copies it, and Ctrl+Shift+P pins it to the top.", tour[0].Text);
        Assert.Contains(Welcome.OpenText(sample.Model), Ui.Words(Welcome.Body(sample.Model, () => { })));
        Assert.Contains("or press Ctrl+` to open", Welcome.OpenText(sample.Model));

        sample.Model.Settings.Update(s => s with { PopupShortcut = null, PinShortcut = null, PasteByDefault = false });
        Assert.Equal("Click the tray icon, then type to search. Enter copies the item, and Alt+Enter pastes it.", tour[0].Text);
        Assert.StartsWith("Click its icon to open", Welcome.OpenText(sample.Model));
    });

    [Fact]
    public void AnOpenGuideFollowsAChangedShortcut() => Ui.Run(() =>
    {
        using var sample = new Sample(clips: false);
        sample.Model.Kit.Guide.ShowTour();
        Ui.Pump();
        var window = Assert.Single(Application.Current.Windows.OfType<Window>(), w => w.Title == "MaccyPlus Guide");
        Assert.Contains(Ui.Words(window), text => text.StartsWith("Press Win+Alt+C or", StringComparison.Ordinal));

        sample.Model.Settings.Update(s => s with { PopupShortcut = "Ctrl+`" });
        Ui.Pump();
        Assert.Contains(Ui.Words(window), text => text.StartsWith("Press Ctrl+` or", StringComparison.Ordinal));
        Assert.DoesNotContain(Ui.Words(window), text => text.Contains("Win+Alt+C", StringComparison.Ordinal));
    });

    [Fact]
    public void ReceiptKeepsThePitchAndTheClosingLine()
    {
        var receipt = KitParts.Receipt(128, 34, Now);
        Assert.Equal("MaccyPlus is free, open source\nand made by one person.\nTip the human behind the clipboard?", receipt.Pitch);
        Assert.EndsWith("at most 3× a year.", receipt.QuietNote);
    }
}
