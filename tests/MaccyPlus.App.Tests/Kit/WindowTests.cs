using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using MaccyPlus.App;
using PadinaDesign;
using PadinaKit;
using Pictures;

namespace MaccyPlus.App.Tests;

public sealed class WindowTests
{
    [Theory]
    [InlineData(AboutWindow.Width, false, false)]
    [InlineData(320, true, true)]
    public void AboutCentersItsDividersAndKeepsTheCreditsReachable(double width, bool dark, bool contrast) => Ui.Run(() =>
    {
        PDLook.Use(dark, highContrast: contrast);
        try
        {
            using var sample = new Sample(clips: false);
            var body = AboutWindow.Body(sample.Model, () => { });
            body.Measure(new Size(width, double.PositiveInfinity));
            using var view = new HiddenView(body, width, Math.Ceiling(body.DesiredSize.Height));

            var icon = Assert.Single(Ui.Parts<Image>(body), image => image.Width == 96);
            var iconAt = icon.TranslatePoint(new Point(0, 0), body);
            Assert.InRange(iconAt.X + icon.ActualWidth / 2, width / 2 - 1, width / 2 + 1);
            Assert.InRange(iconAt.Y, 31, 33);
            var dividers = Ui.Parts<Border>(body).Where(border => border.Height == 1).ToArray();
            Assert.Equal(2, dividers.Length);
            Assert.All(dividers, line =>
            {
                Assert.InRange(line.TranslatePoint(new Point(0, 0), body).X, 23, 25);
                Assert.InRange(line.ActualWidth, width - 49, width - 47);
            });
            var credit = Assert.Single(Ui.Parts<TextBlock>(body), text => text.Text.StartsWith("MaccyPlus ©", StringComparison.Ordinal));
            Assert.InRange(body.ActualHeight - credit.TranslatePoint(new Point(0, credit.ActualHeight), body).Y, 23, 27);
            Assert.Equal(TextWrapping.Wrap, credit.TextWrapping);
            Assert.Contains(Ui.Parts<Hyperlink>(body), link => link.NavigateUri == new Uri("https://maccy.app"));
            Assert.Contains(Ui.Parts<Hyperlink>(body), link => link.NavigateUri == new Uri(KitParts.Repository + "/issues"));
            var filled = Assert.Single(Ui.Parts<PDButton>(body), button => button.Style == Application.Current.FindResource("PD.Filled"));
            Assert.Same(Ui.Find<PDButton>(body, "Support on Ko-fi ☕"), filled);
        }
        finally { PDLook.Use(dark: false); }
    });

    [Fact]
    public void EditorStartsQuietAndSavesWithoutChangingMetadata() => Ui.Run(() =>
    {
        using var sample = new Sample(clips: false);
        var clip = sample.Add("Example text", "notepad.exe", "sample-label", "An example note.");
        sample.Model.History.SetPin(clip.Id, "m");
        var body = ItemEditorWindow.Picture(sample.Model, clip);
        body.Measure(new Size(540, double.PositiveInfinity));
        using var view = new HiddenView(body, 540, Math.Ceiling(body.DesiredSize.Height));

        var title = Ui.Find<TextBox>(body, "Title");
        var content = Ui.Find<TextBox>(body, "Content");
        var done = Ui.Find<PDButton>(body, "Done");
        Assert.Equal(title.Text, title.SelectedText);
        Assert.DoesNotContain("Label", Ui.Words(body));
        Assert.DoesNotContain("Note", Ui.Words(body));
        Assert.Equal(new Thickness(8), content.Padding);
        Assert.Equal(VerticalAlignment.Top, content.VerticalContentAlignment);
        var contentHost = Assert.IsType<ScrollViewer>(content.Template.FindName("PART_ContentHost", content));
        Assert.Equal(0, contentHost.TranslatePoint(new Point(0, 0), content).Y, 0);
        var gap = done.TranslatePoint(new Point(0, 0), body).Y - content.TranslatePoint(new Point(0, content.ActualHeight), body).Y;
        Assert.InRange(gap, 15, 17);
        Assert.False(done.IsEnabled);
        Assert.Same(Application.Current.FindResource("PD.Quiet"), done.Style);

        title.Text = "Edited title";
        Assert.True(done.IsEnabled);
        Assert.Same(Application.Current.FindResource("PD.Filled"), done.Style);
        title.Text = clip.Title;
        Assert.False(done.IsEnabled);
        Assert.Same(Application.Current.FindResource("PD.Quiet"), done.Style);

        content.Text = "Edited text";
        Ui.Click(body, "Done");
        Assert.Equal("Edited text", MaccyPlus.Core.ClipText.PlainText(clip));
        Assert.Equal("sample-label", clip.Label);
        Assert.Equal("An example note.", clip.Note);
    });

    [Theory]
    [InlineData("Done")]
    [InlineData("Close")]
    public void FirstWelcomeHoldsUsageAndRemembersAnOptOut(string dismiss) => Ui.Run(() =>
    {
        using var sample = new Sample(clips: false, rules: false, feedbackEndpoint: new("https://relay.invalid/"));
        var kit = sample.Model.Kit;
        var now = DateTimeOffset.UtcNow;
        kit.Usage.Start(now);
        Assert.True(kit.Usage.AwaitingWelcome);
        var attempt = kit.Usage.SendIfDueAsync(now.AddDays(2), now);
        Assert.True(attempt.IsCompletedSuccessfully);
        Assert.False(attempt.Result);
        Assert.Null(KitStore.For(kit.App).Node("usage.state")?["Install"]);

        sample.Model.ShowWelcome();
        var window = Assert.Single(Application.Current.Windows.OfType<PDWindow>(), candidate => candidate.Title == "Welcome");
        try
        {
            Assert.True(kit.WelcomeShown);
            Assert.True(kit.Usage.AwaitingWelcome);
            var toggle = Assert.Single(Ui.Parts<PDToggle>(window), item =>
                Ui.Words(item).Contains("Share anonymous usage data"));
            var box = Assert.Single(Ui.Parts<CheckBox>(toggle));
            Assert.True(box.IsChecked);
            box.IsChecked = false;
            Assert.False(kit.Usage.Enabled);

            if (dismiss == "Done") Ui.Click(window, "Done");
            else window.Close();

            Assert.False(window.IsVisible);
            Assert.False(kit.Usage.AwaitingWelcome);
            var saved = KitStore.For(kit.App);
            Assert.True(saved.Flag("didShowWelcome"));
            Assert.False(new UsageData(kit.App, saved, KitParts.Build, () => kit.Updater.ForUsageData).Enabled);
        }
        finally
        {
            if (window.IsVisible) window.Close();
        }
    });

    [Fact]
    public void WelcomeKeepsTheUsageSwitchAndDoneInViewOnLowScreens() => Ui.Run(() =>
    {
        using var sample = new Sample(clips: false, rules: false, feedbackEndpoint: new("https://relay.invalid/"));
        // 1920x1080 without the taskbar at 100, 125, 150 and 175 %.
        foreach (var (screen, room) in new[] { ("100", new Rect(0, 0, 1920, 1032)), ("125", new Rect(0, 0, 1536, 816)),
                     ("150", new Rect(0, 0, 1280, 672)), ("175", new Rect(0, 0, 1097, 569)) })
        {
            PDScreen.MadeUp = room;
            try
            {
                sample.Model.ShowWelcome();
                var window = Assert.Single(Application.Current.Windows.OfType<PDWindow>(), candidate => candidate.Title == "Welcome");
                try
                {
                    for (var i = 0; i < 4; i++) window.UpdateLayout();
                    var outer = (ScrollViewer)window.Content;
                    Assert.True(outer.ScrollableHeight <= 0.5, $"{screen}: the whole window scrolls by {outer.ScrollableHeight}");
                    var toggle = Assert.Single(Ui.Parts<PDToggle>(window), item =>
                        Ui.Words(item).Contains("Share anonymous usage data"));
                    foreach (var part in new FrameworkElement[] { toggle, Ui.Find<PDButton>(window, "Done") })
                    {
                        var at = part.TransformToAncestor(outer).TransformBounds(new Rect(part.RenderSize));
                        Assert.True(at.Top >= 0 && at.Bottom <= outer.ActualHeight + 0.5, $"{screen}: {at} in {outer.ActualHeight}");
                    }
                }
                finally { window.Close(); }
            }
            finally { PDScreen.MadeUp = null; }
        }
    });

    [Fact]
    public void AStartThatCountsAsRanBeforeSendsNothingUntilWelcomeWasShown() => Ui.Run(() =>
    {
        using var sample = new Sample(clips: false, rules: false, feedbackEndpoint: new("https://relay.invalid/"));
        var kit = sample.Model.Kit;

        // After a silent install a start after an update passes ranBefore, with Welcome never shown.
        Assert.True(kit.Begin(new(MaccyPlus.Core.StartAction.Background, true), ranBefore: true).IsCompletedSuccessfully);

        Assert.True(kit.Usage.AwaitingWelcome);
    });

    [Fact]
    public void WelcomeUsesTheConfiguredShortcutAndWrapsTheSupportText() => Ui.Run(() =>
    {
        using var sample = new Sample(clips: false);
        sample.Model.Settings.Update(settings => settings with { PopupShortcut = "alt+win+c" });
        var body = Welcome.Body(sample.Model, () => { });
        const double width = 390;
        body.Measure(new Size(width, double.PositiveInfinity));
        using var view = new HiddenView(body, width, Math.Ceiling(body.DesiredSize.Height));

        Assert.Contains(Ui.Words(body), words => words.Contains("press Win+Alt+C", StringComparison.Ordinal));
        Assert.Contains("Actions work on what you copy.", Ui.Words(body));
        Assert.Contains(Ui.Words(body), words => words.Contains("taskbar's hidden icons", StringComparison.Ordinal));
        var pitch = Assert.Single(Ui.Parts<TextBlock>(body), text => text.Text.StartsWith("If MaccyPlus saves you time", StringComparison.Ordinal));
        Assert.Equal(TextWrapping.Wrap, pitch.TextWrapping);
        Assert.True(pitch.ActualHeight > pitch.FontSize * 2);
        Assert.Same(Application.Current.FindResource(PDColor.Window), Assert.IsType<Border>(body).Background);
    });
}
