using System.Windows.Threading;
using MaccyPlus.App.Platform;
using MaccyPlus.Core;

namespace MaccyPlus.App;

/// <summary>What the app needs from Windows. Pictures and tests bring stand-ins: they never touch the real clipboard.</summary>
internal sealed record AppServices(string DataFolder, IClipboardPort Clipboard, Func<uint, bool> IsOwnWrite, IShell Shell,
    INotices Notices, IProtector Protector, ILog Log)
{
    /// <summary>null: JavaScript plugins cannot run.</summary>
    public PluginLaunch? Plugins { get; init; }
    public Func<PasteTarget> RememberTarget { get; init; } = () => default;
    /// <summary>Pastes the write with this sequence number into the window that was in front.</summary>
    public Func<PasteTarget, uint, Task<bool>> Paste { get; init; } = (_, _) => Task.FromResult(false);
    public Func<byte[], Task<string?>> ReadPicture { get; init; } = _ => Task.FromResult<string?>(null);
    public TimeProvider Time { get; init; } = TimeProvider.System;
    /// <summary>No tray icon, no shortcuts, no pipe, no updates.</summary>
    public bool Preview { get; init; }

    public static AppServices Windows(ILog log, Notices notices)
    {
        var folder = FileLog.DataDirectory;
        var clipboard = new ClipboardPort(Dispatcher.CurrentDispatcher);
        var paster = new Paster(clipboard, notices);
        return new(folder, clipboard, clipboard.IsOwnSequence, new ShellActions(), notices, new DpapiProtector(), log)
        {
            Plugins = WindowsPluginHost.Launcher(folder),
            RememberTarget = paster.Remember,
            Paste = (target, sequence) => paster.Paste(target, sequence),
            ReadPicture = ImageText.Recognize,
        };
    }
}
