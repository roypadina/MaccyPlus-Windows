using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Windows.Threading;

namespace MaccyPlus.App.Platform;

internal sealed class ClipboardListener : NativeWindow, IDisposable
{
    private const int ClipboardUpdate = 0x031D;
    private readonly DispatcherTimer timer;
    private readonly Action updated;

    public ClipboardListener(Action updated, Action changed)
    {
        this.updated = updated;
        timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) => { timer.Stop(); changed(); };
        CreateHandle(new CreateParams { Parent = new nint(-3) });
        if (AddClipboardFormatListener(Handle)) return;
        var error = new Win32Exception();
        DestroyHandle();
        throw error;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == ClipboardUpdate)
        {
            updated();
            ScheduleChanged();
        }
        base.WndProc(ref m);
    }

    public void ScheduleChanged() => timer.Start();

    public void Dispose()
    {
        timer.Stop();
        RemoveClipboardFormatListener(Handle);
        DestroyHandle();
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AddClipboardFormatListener(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveClipboardFormatListener(nint window);
}
