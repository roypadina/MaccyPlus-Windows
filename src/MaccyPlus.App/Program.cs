using System.Diagnostics;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MaccyPlus.App.Platform;
using MaccyPlus.Core;
using PadinaDesign;
using PadinaKit;

namespace MaccyPlus.App;

internal static class Program
{
    private const string AppName = "MaccyPlus";
    private static DateTimeOffset lastErrorNotice = DateTimeOffset.MinValue;

    [STAThread]
    private static int Main(string[] args)
    {
        if (WindowsPluginHost.TryRun(args, out var exitCode)) return exitCode;
        try { return Run(StartOptions.Read(args)); }
        catch (Exception e) when (e is ArgumentException or CryptographicException or IOException or TimeoutException or UnauthorizedAccessException)
        {
            return 1;
        }
    }

    private static int Run(StartOptions options)
    {
        var ui = Dispatcher.CurrentDispatcher;
        var log = new FileLog(FileLog.DefaultDirectory);
        var notices = new Notices(log);
        var starts = new StartupQueue(log);
        var own = new TaskCompletionSource<SingleInstance>(TaskCreationOptions.RunContinuationsAsynchronously);
        var open = new StartOptions(StartAction.Open);
        var toastStart = options.Action == StartAction.Toast;
        if (toastStart)
        {
            var activated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            notices.Listen(() =>
            {
                if (!activated.TrySetResult()) ui.BeginInvoke(() => starts.Post(open));
            });
            try { activated.Task.WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult(); }
            catch (TimeoutException) { activated.TrySetResult(); }
            options = open;
        }

        // A cleanup probe must not ask the running app to do anything.
        var wire = StartMessage.Encode(options.Action == StartAction.Cleanup ? new(StartAction.Background, true) : options);
        using var instance = SingleInstance.Claim(AppName, wire, message =>
        {
            if (StartMessage.Decode(message) is not { } request) return;
            if (request.Action == StartAction.Quit) own.Task.GetAwaiter().GetResult().StopTaking();
            ui.BeginInvoke(() => starts.Post(request));
        });
        if (instance is null) return options.Action == StartAction.Cleanup ? 1 : 0;
        own.SetResult(instance);
        if (options.Action == StartAction.Quit) return 0;
        if (options.Action == StartAction.Cleanup) return Cleanup.Run(log);

        if (!toastStart) notices.Listen(() => ui.BeginInvoke(() => starts.Post(open)));
        return RunOwner(instance, options, starts, log, notices);
    }

    private static int RunOwner(SingleInstance instance, StartOptions options, StartupQueue starts, ILog log, Notices notices)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) =>
        {
            LogCrash(log, "Unexpected error", e.Exception);
            var now = DateTimeOffset.UtcNow;
            if (now - lastErrorNotice >= TimeSpan.FromMinutes(1))
            {
                lastErrorNotice = now;
                notices.Show("MaccyPlus hit an unexpected error. See its logs for details.");
            }
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => LogCrash(log, "Fatal error", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogCrash(log, "Unobserved task error", e.Exception);
            e.SetObserved();
        };

        AppModel? model = null;
        AppUpdates? updates = null;
        app.Startup += async (_, _) =>
        {
            try
            {
                using var icon = typeof(Program).Assembly.GetManifestResourceStream("MaccyPlus.ico")!;
                var picture = new IconBitmapDecoder(icon, BitmapCreateOptions.None, BitmapCacheOption.OnLoad)
                    .Frames.MaxBy(frame => frame.PixelWidth);
                PDLook.Start(app, AppName, new PDAccent(0x2F66A8, 0xA3CBF5), picture);
                var kit = KitApp.From(typeof(Program).Assembly, AppName, "maccyplus-windows",
                    "https://github.com/roypadina/MaccyPlus-Windows", FileLog.DataDirectory);
                model = new AppModel(app, kit, log);
                updates = new AppUpdates(app, kit, () => model.BusyWith, model.FinishWork, model.Quit);
                await model.Start(options, instance.StopTaking);
                if (model.IsEnding) return;
                await updates.Start(options);
                starts.Ready(HandleStart);
                if (options.Action == StartAction.InstallUpdate) await updates.Install();
            }
            catch (Exception e)
            {
                LogCrash(log, "Startup failed", e);
                app.Shutdown(1);
            }
        };
        app.SessionEnding += (_, _) => model?.EndSession();
        app.Exit += (_, _) =>
        {
            instance.StopTaking();
            updates?.Dispose();
            model?.Dispose();
        };
        return app.Run();

        async Task HandleStart(StartOptions request)
        {
            if (model is null || updates is null || model.IsEnding) return;
            if (request.Action == StartAction.Quit)
            {
                model.Quit();
                return;
            }
            await updates.ApplyOutcome(request);
            if (model.IsEnding) return;
            if (request.Action == StartAction.InstallUpdate) await updates.Install();
            else model.HandleStart(request);
        }
    }

    private static void LogCrash(ILog log, string context, Exception? exception)
    {
        if (exception is null) { log.Error(context); return; }
        var stack = new StackTrace(exception, fNeedFileInfo: false);
        log.Error($"{context} ({exception.GetType().FullName}){Environment.NewLine}{stack}");
    }
}
