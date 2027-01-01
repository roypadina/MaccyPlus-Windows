using System.Windows;
using System.Windows.Input;
using MaccyPlus.App;
using MaccyPlus.Core;
using PadinaDesign;
using PadinaKit;
using PadinaKit.Tests;
using Pictures;

namespace MaccyPlus.App.Tests;

public sealed class UpdateTests
{
    [Fact]
    public async Task HistoryReportsBusyAndTrayStillOpensTheOfferedUpdate()
    {
        await using var feed = new LocalFeed();
        var setup = feed.At(new Uri(KitParts.Repository).AbsolutePath + "/releases/download/v2.15.0/MaccyPlus-Setup.exe");
        feed.Publish(feed.Cast(feed.Item(version: "2.15.0", slug: KitParts.Slug, url: setup.AbsoluteUri)));

        Ui.Run(() =>
        {
            using var sample = new Sample(clips: false, rules: false, offeredUpdate: "2.15.0",
                updateFeed: feed.At("/appcast.xml"), updateKey: feed.Key);
            var model = sample.Model;
            var kit = model.Kit;
            Assert.True(kit.Begin(new(StartAction.Background, true), ranBefore: true).IsCompletedSuccessfully);
            kit.Updater.PopUp = UpdatePopUp.Never;

            Assert.Null(model.UpdateBusyWith);
            model.OpenPopup();
            var history = Assert.Single(Application.Current.Windows.OfType<Window>(), w => w.Title == "Clipboard history");
            Assert.True(history.IsVisible);
            Assert.Equal("the clipboard history is open", model.UpdateBusyWith);
            var source = PresentationSource.FromVisual(history)!;
            history.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Assert.False(history.IsVisible);
            Assert.Null(model.UpdateBusyWith);

            model.OpenPopup();
            Ui.ChooseMenu(model.TrayMenu(), "Install Update 2.15.0…");
            Assert.False(history.IsVisible);
            Ui.Until(() => Application.Current.Windows.OfType<PDWindow>().Any(w => w.Title == "MaccyPlus"),
                "the offered update window");
            var window = Assert.Single(Application.Current.Windows.OfType<PDWindow>(), w => w.Title == "MaccyPlus");
            Assert.Equal(UpdateStatus.Available, kit.Updater.State.Status);
            Assert.True(Ui.Find<PDButton>(window, "Install Update").IsEnabled);

            Ui.Click(window, "Skip This Version");
            Ui.Until(() => kit.Updater.OfferedVersion is null, "the skipped version to go");
            model.OpenPopup();
            Assert.Contains("Check for Updates…", Ui.Words(history));
            Assert.DoesNotContain("Install Update 2.15.0…", Ui.Words(history));
        });
    }
}
