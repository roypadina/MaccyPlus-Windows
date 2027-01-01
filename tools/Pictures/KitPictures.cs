using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using MaccyPlus.App;
using PadinaDesign;
using PadinaKit;

namespace Pictures;

/// <summary>Draws the live kit views with made-up data and inert commands.</summary>
internal static class KitPictures
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly DateTimeOffset Today = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);

    public static int Save(string folder, bool dark, IReadOnlySet<string> only, double scale)
    {
        using var sample = new Sample();
        var model = sample.Model;
        var app = model.Kit.App with { FeedbackEndpoint = new("https://feedback.example") };
        var failures = 0;
        var tour = GuidePages.Tour(model);
        for (var index = 0; index < tour.Count; index++)
        {
            var page = index;
            Draw($"guide-{index}-{tour[index].Id}", () => Guide(tour, page), 560, "MaccyPlus Guide", height: 592);
        }
        Draw("guide-0-history-own-keys", () =>
        {
            using var own = new Sample(clips: false);
            own.Model.Settings.Update(s => s with { PopupShortcut = "Ctrl+`", PinShortcut = "Ctrl+Shift+P" });
            return Guide([.. GuidePages.Tour(own.Model)], 0);
        }, 560, "MaccyPlus Guide", height: 592);
        var news = GuidePages.News.Single(page => page.Id == "guide");
        var updateNews = GuidePages.News.Single(page => page.Id == "update-notices");
        Draw("whats-new", () => Guide([news], 0, news: true), 560, "What's New in MaccyPlus", height: 592);
        Draw("whats-new-update-notices", () => Guide([updateNews], 0, news: true), 560, "What's New in MaccyPlus", height: 592);
        Draw("welcome", () =>
        {
            using var welcome = new Sample(clips: false, rules: false, feedbackEndpoint: new("https://relay.invalid/"));
            return Welcome.Body(welcome.Model, () => { });
        }, Welcome.Width, "Welcome");
        Draw("about", () => AboutWindow.Body(model, () => { }), AboutWindow.Width, "About MaccyPlus");
        Draw("update", () => View(typeof(UpdateWindow), "Content", model.Kit.Updater,
            new UpdateState(UpdateStatus.Available, "2.14.1", "Improved searching by label."), (Action)(() => { })), 560, "MaccyPlus");
        Draw("update-notice", UpdateNotice, 420);
        Draw("report-bug", () => Report(model, app, FeedbackKind.Bug), 540, "MaccyPlus Feedback");
        Draw("request-feature", () => Report(model, app, FeedbackKind.Feature), 540, "MaccyPlus Feedback");
        Draw("usage-report", () => View(typeof(UsageSettings), "Body", UsageReport(model), (Action)(() => { })),
            520, "Last Usage Report");
        Draw("card-feedback", () => View(typeof(ContactCards), "Feedback", app, (Action<FeedbackAnswer>)(_ => { }), 2), 390);
        Draw("card-support", () => View(typeof(ContactCards), "Support", app, KitParts.Receipt(128, 34, Today.AddDays(-30)),
            (Action<SupportAnswer>)(_ => { }), Today), 390);
        return failures;

        void Draw(string name, Func<FrameworkElement> view, double width, string? title = null, double height = 0)
        {
            if (only.Count > 0 && !only.Contains(name)) return;
            try
            {
                PDPicture.Save(view(), Path.Combine(folder, $"{name}-{(dark ? "dark" : "light")}.png"),
                    width, height, scale, title, rounded: true);
            }
            catch (Exception error)
            {
                failures++;
                Console.Error.WriteLine($"{name}: {error}");
            }
        }
    }

    private static FrameworkElement Guide(IReadOnlyList<GuidePage> pages, int index, bool news = false)
    {
        var assembly = typeof(GuidePage).Assembly;
        var label = assembly.GetType("PadinaKit.GuideLabel", throwOnError: true)!;
        var labels = Array.CreateInstance(label, pages.Count);
        for (var i = 0; i < pages.Count; i++)
            labels.SetValue(Activator.CreateInstance(label, Any, null,
                [news ? GuideSchedule.Badge(pages[i], "0").Text : null, null], null), i);
        var view = assembly.GetType("PadinaKit.GuideView", throwOnError: true)!;
        return (FrameworkElement)Activator.CreateInstance(view, Any, null,
            ["MaccyPlus", pages, labels, index, news, (Action)(() => { }), (Action<string>)(_ => { }), null], null)!;
    }

    private static FrameworkElement Report(AppModel model, KitApp app, FeedbackKind kind)
    {
        var report = new ReportWindow(app, KitParts.Build, () => UsageFacts.Diagnostics(model), supporterNote: KitParts.SupporterNote)
        {
            Draft = (kind, "", "", true)
        };
        return (FrameworkElement)typeof(ReportWindow).GetMethod("Form", Any)!.Invoke(report, [null, false])!;
    }

    private static string UsageReport(AppModel model)
    {
        var settings = new Dictionary<string, string>(UsageFacts.Settings(model))
        {
            ["installSource"] = "direct", ["updateChecks"] = "rightAway", ["autoInstall"] = "false", ["skippedVersion"] = "false",
        };
        return JsonSerializer.Serialize(new
        {
            app = KitParts.Slug, install = "1FB2FE86-B6B2-4D59-86D0-7C59911F61A2", day = "2026-12-30",
            version = model.Kit.App.Version, build = KitParts.Build.ToString(System.Globalization.CultureInfo.InvariantCulture),
            os = "11", arch = "x86_64", lang = "en", installAge = "8-30", settings,
            counts = new { launches = 2, picks = 12, ruleActions = 4 }, otherApps = Array.Empty<string>()
        }, new JsonSerializerOptions { WriteIndented = true });
    }

    private static FrameworkElement UpdateNotice()
    {
        var type = typeof(UpdateWindow).Assembly.GetType("PadinaKit.UpdateNotice", throwOnError: true)!;
        var content = Call<PDPopupContent>(type, "Content", "MaccyPlus", "2.15.0", 3, false,
            (Action)(() => { }), (Action)(() => { }), (Action<TimeSpan>)(_ => { }));
        return PDPopup.MakeContent(content);
    }

    // The kit's view factories are internal. Use the same views as the app without showing their windows.
    private static FrameworkElement View(Type type, string name, params object[] args) => Call<FrameworkElement>(type, name, args);

    private static T Call<T>(Type type, string name, params object[] args) =>
        (T)type.GetMethods(Any).Single(method => method.IsStatic && method.Name == name &&
            method.GetParameters().Length == args.Length).Invoke(null, args)!;
}
