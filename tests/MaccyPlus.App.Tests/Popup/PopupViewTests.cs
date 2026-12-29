using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MaccyPlus.App;
using MaccyPlus.App.Popup;
using MaccyPlus.Core;
using Pictures;

namespace MaccyPlus.App.Tests;

public sealed class PopupViewTests
{
    [Fact]
    public void RealizesOnlyVisibleRowsAndNamesSearchResultsForAccessibility()
    {
        InSta(() =>
        {
            Theme.Start(new Application(), dark: false);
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

    private static void InSta(Action run)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { run(); }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
