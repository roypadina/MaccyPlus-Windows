using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace MaccyPlus.App.Platform;

/// <summary>Enable while the paste stack is active. Notifications are posted after the shortcut is passed on.</summary>
public sealed class PasteWatch(Dispatcher? ui = null) : IDisposable
{
    private readonly Dispatcher dispatcher = ui ?? Dispatcher.CurrentDispatcher;
    private Hook? callback;
    private nint hook;
    private int generation;
    private bool vDown, insertDown, vPaste, insertPaste, disposed;

    public event Action? Pasted;

    public void SetActive(bool active)
    {
        dispatcher.VerifyAccess();
        ObjectDisposedException.ThrowIf(disposed, this);
        if (active == (hook != 0)) return;
        generation++;
        if (active)
        {
            callback ??= OnKeyboard;
            hook = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
            if (hook == 0) throw new Win32Exception();
        }
        else
        {
            if (!UnhookWindowsHookEx(hook)) throw new Win32Exception();
            hook = 0;
            vDown = insertDown = vPaste = insertPaste = false;
        }
    }

    private nint OnKeyboard(int code, nint message, nint data)
    {
        if (code == 0)
        {
            var key = Marshal.ReadInt32(data);
            var flags = Marshal.ReadInt32(data, 8);
            if ((flags & 0x10) == 0 && key is 0x56 or 0x2D) // LLKHF_INJECTED
            {
                ref var wasDown = ref (key == 0x56 ? ref vDown : ref insertDown);
                ref var isPaste = ref (key == 0x56 ? ref vPaste : ref insertPaste);
                var down = message is 0x0100 or 0x0104;
                if (down && !wasDown)
                    isPaste = !DesktopNative.Down(0x12) && !DesktopNative.Down(0x5B) && !DesktopNative.Down(0x5C) &&
                        (key == 0x56 ? DesktopNative.Down(0x11) && !DesktopNative.Down(0x10) :
                            DesktopNative.Down(0x10) && !DesktopNative.Down(0x11));
                if (!down && isPaste)
                {
                    // Give the destination the key-down before the stack writes the next clip.
                    isPaste = false;
                    var current = generation;
                    dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                    {
                        if (generation == current && hook != 0) Pasted?.Invoke();
                    });
                }
                wasDown = down;
            }
        }
        return CallNextHookEx(0, code, message, data);
    }

    public void Dispose()
    {
        if (disposed) return;
        SetActive(false);
        disposed = true;
    }

    private delegate nint Hook(int code, nint message, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint SetWindowsHookEx(int type, Hook callback, nint module, uint thread);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
}
