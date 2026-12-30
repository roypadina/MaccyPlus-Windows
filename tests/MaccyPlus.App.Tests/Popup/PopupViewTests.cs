using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MaccyPlus.App;
using MaccyPlus.App.Popup;
using MaccyPlus.Core;
using PadinaDesign;
using Pictures;

namespace MaccyPlus.App.Tests;

public sealed class PopupViewTests
{
    [Fact]
    public void TitleFitsAlongsideSearchAtTheMinimumPopupWidth() => Ui.Run(() =>
    {
        using var sample = new Sample(clips: false, rules: false);
        sample.Add("Example", "notepad.exe");
        sample.Add("Other", "notepad.exe");
        var popup = new PopupView(sample.Model, picture: true);
        popup.Begin(false, ItemModifiers.None);
        using var rendered = new HiddenView(popup, 200, 300);

        var title = Assert.Single(Ui.Parts<TextBlock>(popup), item => item.Text == "MaccyPlus");
        var font = PDFont.Meta with { Weight = FontWeights.Medium };
        var untrimmed = PD.Text(title.Text, font);
        untrimmed.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Assert.True(title.ActualWidth >= untrimmed.DesiredSize.Width);
        Assert.Null(System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(title));

        var search = Ui.Find<TextBox>(popup, "Search history");
        Assert.True(search.ActualWidth >= 55, $"search field {search.ActualWidth}");
        search.Text = "Example";
        Assert.Single(Ui.Find<ListBox>(popup, "Clipboard history").Items);
        popup.End();
    });

    [Fact]
    public void TheDamagedSettingsBannerAsksBeforeRepairing()
    {
        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false, rules: false);
            var model = sample.Model;
            var file = Path.Combine(model.DataFolder, "settings.json");
            File.WriteAllText(file, "{sample damage");
            Assert.False(model.Settings.Reload());
            var view = new PopupView(model, picture: true);
            view.Begin(false, ItemModifiers.None);
            using var rendered = new HiddenView(view, 550, 350);

            Ui.Click(view, "Repair Settings");
            Assert.True(model.Settings.Broken);
            var question = Ui.Find<Grid>(view, "Repair Settings?");
            Ui.Click(question, "Repair Settings");
            Assert.False(model.Settings.Broken);
            Assert.True(model.Settings.Current.IgnoreEvents);
            Assert.Equal("{sample damage", File.ReadAllText(file + ".invalid"));
            view.End();
        });
    }

    [Fact]
    public void RealizesOnlyVisibleRowsAndNamesSearchResultsForAccessibility()
    {
        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false);
            var model = sample.Model;
            model.Settings.Update(s => s with { Size = 999 });
            for (var i = 1; i < 999; i++)
                sample.Add($"Sample clip {i}", "notepad.exe");
            var pinned = sample.Add("https://example.com/docs", "msedge.exe", "project");
            model.History.SetPin(pinned.Id, "b");

            var view = new PopupView(model, picture: true);
            view.Begin(false, ItemModifiers.None);
            var root = new Border { Child = view, Width = 450, Height = 430 };
            using var host = new HwndSource(new HwndSourceParameters("Clipboard history test")
            {
                Width = 450, Height = 430, WindowStyle = unchecked((int)0x80000000), PositionX = -32000, PositionY = -32000,
            }) { RootVisual = root };
            Layout();

            var list = Descendants(root).OfType<ListBox>().Single();
            Assert.Equal("Clipboard history", AutomationProperties.GetName(list));
            Assert.Equal(999, list.Items.Count);
            Assert.InRange(Descendants(list).OfType<ListBoxItem>().Count(), 2, 25);
            Assert.Contains(Descendants(root).OfType<TextBox>(), box => AutomationProperties.GetName(box) == "Search history");

            view.PictureSearch("project");
            Layout();
            var row = Assert.Single(Descendants(list).OfType<ListBoxItem>());
            Assert.Contains("project", AutomationProperties.GetName(row));
            Assert.Contains("Pinned", AutomationProperties.GetName(row));
            Assert.Contains("2 actions", AutomationProperties.GetName(row));
            Assert.True(row.IsSelected);
            view.End();

            void Layout()
            {
                root.Measure(new Size(450, 430));
                root.Arrange(new Rect(0, 0, 450, 430));
                root.UpdateLayout();
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                root.UpdateLayout();
            }
        });
    }

    [Theory]
    [InlineData(2, 440, Visibility.Collapsed)]
    [InlineData(24, 423, Visibility.Visible)]
    public void HistoryLeavesRoomForTheBarOnlyWhenItScrolls(int count, double rowWidth, Visibility barVisibility)
    {
        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false, rules: false);
            for (var i = 0; i < count; i++) sample.Add($"Sample clip {i}", "notepad.exe");
            var view = new PopupView(sample.Model, picture: true);
            view.Begin(false, ItemModifiers.None);
            using var rendered = new HiddenView(view, 450, 430);

            var list = Ui.Find<ListBox>(view, "Clipboard history");
            var scroll = (ScrollViewer)list.Template.FindName("PART_ScrollViewer", list);
            var row = Ui.Parts<ListBoxItem>(list).First(item => item.IsSelected);
            var title = Assert.Single(Ui.Parts<PopupTitleText>(row));
            var shortcut = Ui.Parts<TextBlock>(row).Single(text => text.Text.StartsWith("Ctrl+", StringComparison.Ordinal));

            Assert.Equal(barVisibility, scroll.ComputedVerticalScrollBarVisibility);
            Assert.InRange(row.ActualWidth, rowWidth - 1, rowWidth + 1);
            Assert.InRange(title.TranslatePoint(new Point(), view).X, 14.5, 15.5);
            Assert.InRange(Right(shortcut, view), rowWidth - 8, rowWidth - 6);
            if (count > 9)
            {
                var emptyShortcut = Ui.Parts<ListBoxItem>(list)
                    .SelectMany(item => Ui.Parts<TextBlock>(item))
                    .First(text => text.Width == shortcut.Width && text.Text.Length == 0);
                Assert.Equal(Right(shortcut, view), Right(emptyShortcut, view), 1);
            }
            view.End();
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheWindowIsAsHighAsAShortHistory(bool footer)
    {
        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false, rules: false);
            sample.Model.Settings.Update(s => s with { ShowFooter = footer });
            for (var i = 0; i < 5; i++) sample.Add($"Sample clip {i}", "notepad.exe");
            var view = new PopupView(sample.Model, picture: true);
            view.Begin(false, ItemModifiers.None);
            using var rendered = new HiddenView(view, 450, view.DesiredHeight);

            var list = Ui.Find<ListBox>(view, "Clipboard history");
            var scroll = (ScrollViewer)list.Template.FindName("PART_ScrollViewer", list);
            Assert.True(scroll.ScrollableHeight == 0, $"The list misses {scroll.ScrollableHeight} of {scroll.ExtentHeight}.");
            Assert.InRange(scroll.ViewportHeight - scroll.ExtentHeight, 0, 6);
            view.End();
        });
    }

    [Fact]
    public void ProgramIconsMoveTheTitleAsOnTheMac()
    {
        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false, rules: false);
            sample.Model.Settings.Update(s => s with { ShowApplicationIcons = true });
            sample.Add("Sample clip", "notepad.exe");
            var view = new PopupView(sample.Model, picture: true);
            view.Begin(false, ItemModifiers.None);
            using var rendered = new HiddenView(view, 450, 430);
            Assert.InRange(Assert.Single(Ui.Parts<PopupTitleText>(view)).TranslatePoint(new Point(), view).X, 28.5, 29.5);
            view.End();
        });
    }

    [Fact]
    public void SearchKeepsTheFirstTitleMatchBoldBesideALongLabel()
    {
        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false, rules: false);
            sample.Add($"Start {new string('m', 50)} NEEDLE {new string('m', 50)} finish", "notepad.exe", new string('m', 60));
            var view = new PopupView(sample.Model, picture: true);
            view.Begin(false, ItemModifiers.None);
            view.PictureSearch("NEEDLE");
            using var rendered = new HiddenView(view, 300, 360);

            var list = Ui.Find<ListBox>(view, "Clipboard history");
            var title = Assert.Single(Ui.Parts<PopupTitleText>(list));
            Assert.Contains("…", title.Words.Text);
            Assert.Contains(title.Words.Inlines.OfType<Run>(), run => run.Text == "NEEDLE" && run.FontWeight == FontWeights.Bold);
            Assert.True(title.ActualWidth > 60);
            view.End();
        });
    }

    [Fact]
    public void FooterAndPreviewActionShortcutsLineUpAtTheRight()
    {
        Ui.Run(() =>
        {
            using var sample = new Sample();
            var view = new PopupView(sample.Model, picture: true);
            view.Begin(false, ItemModifiers.None);
            var clip = sample.Model.History.Items.Single(item => item.Title == "ABC-123");
            view.PictureSelection(clip.Id, showPreview: true);
            view.PreviewLayout(false, 400);
            using var rendered = new HiddenView(view, 850, 520);

            var footer = Ui.Find<GroupBox>(view, "History commands");
            var clear = Ui.Find<Button>(footer, "Clear");
            var quit = Ui.Find<Button>(footer, "Quit");
            var settings = Ui.Find<Button>(footer, "Settings…");
            var clearKey = Ui.Parts<TextBlock>(clear).Single(text => text.Text == "Ctrl+Alt+Backspace");
            var quitKey = Ui.Parts<TextBlock>(quit).Single(text => text.Text == "Ctrl+Q");
            Assert.InRange(settings.ActualWidth, 439, 441);
            Assert.Equal(Right(clearKey, view), Right(quitKey, view), 1);
            Assert.InRange(Right(quitKey, view), 435, 437);

            var preview = Ui.Find<ScrollViewer>(view, "Clip preview");
            var body = Assert.IsAssignableFrom<TextBlock>(preview.Content);
            Assert.InRange(body.TranslatePoint(new Point(), view).Y, 35, 37);
            var details = Ui.Find<ScrollViewer>(view, "Clip details and actions");
            var first = Ui.Parts<TextBlock>(details).Single(text => text.Text == "Ctrl+Alt+1");
            var second = Ui.Parts<TextBlock>(details).Single(text => text.Text == "Ctrl+Alt+2");
            Assert.Equal(Right(first, view), Right(second, view), 1);
            Assert.InRange(Right(first, view), 832, 834);
            Assert.Contains("Microsoft Edge", Ui.Words(details));
            view.End();
        });
    }

    [Fact]
    public void RtlTitleStartsAtTheLeftAndPreviewTextStaysClearOfTheBar()
    {
        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false, rules: false);
            const string hebrew = "שלום, כאן נמצאות הערות הפגישה לדוגמה.";
            var clip = sample.Add(string.Join(' ', Enumerable.Repeat(hebrew, 200)), "notepad.exe");
            var view = new PopupView(sample.Model, picture: true);
            view.Begin(false, ItemModifiers.None);
            view.PictureSelection(clip.Id, showPreview: true);
            view.PreviewLayout(false, 400);
            using var rendered = new HiddenView(view, 850, 480);

            var title = Assert.Single(Ui.Parts<PopupTitleText>(Ui.Find<ListBox>(view, "Clipboard history")));
            Assert.Equal(FlowDirection.RightToLeft, title.Words.FlowDirection);
            Assert.Equal(TextAlignment.Left, title.Words.TextAlignment);
            Assert.InRange(title.Words.TransformToVisual(view).TransformBounds(new Rect(title.Words.RenderSize)).Left, 14.5, 15.5);
            var preview = Ui.Find<ScrollViewer>(view, "Clip preview");
            var bar = (ScrollBar)preview.Template.FindName("PART_VerticalScrollBar", preview);
            var presenter = (ScrollContentPresenter)preview.Template.FindName("PART_ScrollContentPresenter", preview);
            Assert.Equal(Visibility.Visible, bar.Visibility);
            Assert.InRange(Right(presenter, view), bar.TranslatePoint(new Point(), view).X - 1, bar.TranslatePoint(new Point(), view).X);
            view.End();
        });
    }

    [Fact]
    public void ImagePreviewShowsTheDisabledScanButtonAndRoundsTheImage()
    {
        Ui.Run(() =>
        {
            using var sample = new Sample();
            var clip = sample.Model.History.Items.Single(item => item.Content(ClipFormat.Image) is not null);
            sample.Model.History.SetPin(clip.Id, "b");
            var view = new PopupView(sample.Model, picture: true);
            view.Begin(false, ItemModifiers.None);
            view.PictureSelection(clip.Id, showPreview: true);
            view.PreviewLayout(false, 400);
            using var rendered = new HiddenView(view, 850, 520);

            var scan = Ui.Find<Button>(view, "Copy text from image");
            var unpin = Ui.Find<Button>(view, "Unpin clip");
            Assert.False(scan.IsEnabled);
            Assert.True(unpin.IsEnabled);
            Assert.Equal(24, unpin.TranslatePoint(new Point(), view).X - scan.TranslatePoint(new Point(), view).X, 1);
            var image = Ui.Find<Image>(view, "Clipboard image");
            Assert.Equal(4, Assert.IsType<RectangleGeometry>(image.Clip).RadiusX);
            Assert.InRange(image.TranslatePoint(new Point(), view).Y, 35, 37);
            view.End();
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStatusBannerLeavesAHistoryRowAtTheMinimumSize(bool broken)
    {
        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false, rules: false);
            sample.Add("A sample note", "notepad.exe");
            var model = sample.Model;
            if (broken)
            {
                File.WriteAllText(Path.Combine(sample.Folder, "settings.json"), "broken");
                Assert.False(model.Settings.Reload());
            }
            else model.SetPaused(true);
            var view = new PopupView(model, picture: true);
            view.Begin(false, ItemModifiers.None);
            using var rendered = new HiddenView(view, 200, 144);

            var list = Ui.Find<ListBox>(view, "Clipboard history");
            Assert.InRange(list.ActualHeight, 24, 144);
            Assert.Contains(Ui.Words(view), text => text == model.NotRecording);
            view.End();
        });
    }

    [Fact]
    public void HighContrastOutlinesTheSearchFieldAndLabel()
    {
        Ui.Run(() =>
        {
            PDLook.Use(false, highContrast: true);
            try
            {
                using var sample = new Sample(clips: false, rules: false);
                sample.Add("A sample note", "notepad.exe", "project");
                var view = new PopupView(sample.Model, picture: true);
                view.Begin(false, ItemModifiers.None);
                using var rendered = new HiddenView(view, 450, 300);

                var search = Ui.Find<TextBox>(view, "Search history");
                var label = Ui.Parts<Border>(view).Single(part => part.Child is TextBlock { Text: "project" });
                Assert.Equal(new Thickness(1), search.BorderThickness);
                Assert.Equal(new Thickness(1), label.BorderThickness);
                view.End();
            }
            finally { PDLook.Use(false); }
        });
    }

    private static double Right(FrameworkElement element, Visual root) =>
        element.TransformToVisual(root).TransformBounds(new Rect(element.RenderSize)).Right;

    [Fact]
    public async Task PickWithMissingStoredBytesLeavesTheClipboardAlone()
    {
        using var sample = new Sample(clips: false, rules: false);
        sample.Clipboard.Copy("Keep this text.", excluded: true);
        var sequence = sample.Clipboard.Sequence;
        var missing = new Clip { Contents = [new ClipContent(ClipFormat.Text, "missing", 5, () => null)] };
        await sample.Model.Pick(missing, ItemModifiers.None);
        Assert.Equal(sequence, sample.Clipboard.Sequence);
        Assert.Equal("Keep this text.", ClipText.PlainText(sample.Clipboard.Contents));
        Assert.Contains(sample.Notices.Shown, text => text.Contains("stored data is damaged", StringComparison.Ordinal));
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }
}
