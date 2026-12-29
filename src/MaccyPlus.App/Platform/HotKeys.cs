using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace MaccyPlus.App.Platform;

public enum HotKeyStatus { Ok, Taken, Clash }
public sealed record HotKeyRequest(string Id, uint Modifiers, uint Key, Action Pressed);
public sealed record HotKeyResult(string Id, HotKeyStatus Status, bool TypesLetter);

public sealed class HotKeys : IDisposable
{
    private readonly Window window = new();

    /// <summary>The first request for a combination owns it. A later request with the same combination clashes.</summary>
    public IReadOnlyList<HotKeyResult> Register(IEnumerable<HotKeyRequest> requests)
    {
        var desired = requests.ToArray();
        window.Clear();
        HashSet<(uint Modifiers, uint Key)> seen = [];
        List<HotKeyResult> result = [];
        foreach (var request in desired)
        {
            var modifiers = request.Modifiers & 0xf;
            var combo = (modifiers, request.Key);
            var status = !seen.Add(combo) ? HotKeyStatus.Clash :
                window.Add(modifiers, request.Key, request.Pressed) ? HotKeyStatus.Ok : HotKeyStatus.Taken;
            result.Add(new(request.Id, status, TypesLetter(modifiers, request.Key)));
        }
        return result;
    }

    public void Dispose() => window.Dispose();

    public static bool TypesLetter(uint modifiers, uint key)
    {
        if ((modifiers & 0xb) != 3 || key >= 256) return false; // Ctrl+Alt can be AltGr.
        var thread = DesktopNative.GetWindowThreadProcessId(DesktopNative.GetForegroundWindow(), out _);
        var layout = GetKeyboardLayout(thread);
        var state = new byte[256];
        state[0x11] = state[0x12] = state[0xA2] = state[0xA5] = 0x80;
        if ((modifiers & 4) != 0) state[0x10] = state[0xA0] = 0x80;
        state[key] = 0x80;
        var output = new StringBuilder(16);
        return ToUnicodeEx(key, MapVirtualKeyEx(key, 0, layout), state, output, output.Capacity, 4, layout) > 0 &&
            output.ToString().Any(char.IsLetter);
    }

    private sealed class Window : NativeWindow, IDisposable
    {
        private readonly Dictionary<int, Action> active = [];
        private int next;

        public Window() => CreateHandle(new CreateParams { Parent = new nint(-3) });

        public bool Add(uint modifiers, uint key, Action pressed)
        {
            if (Handle == 0) throw new ObjectDisposedException(nameof(HotKeys));
            if (next == 0xbfff) return false;
            var id = ++next;
            if (!RegisterHotKey(Handle, id, modifiers | 0x4000, key)) return false;
            active.Add(id, pressed);
            return true;
        }

        public void Clear()
        {
            foreach (var id in active.Keys) UnregisterHotKey(Handle, id);
            active.Clear();
            // Recreate the message window before reusing identifiers that may still be queued.
            if (next >= 0x8000 && Handle != 0)
            {
                DestroyHandle();
                CreateHandle(new CreateParams { Parent = new nint(-3) });
                next = 0;
            }
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0312 && active.TryGetValue((int)message.WParam, out var pressed)) pressed();
            base.WndProc(ref message);
        }

        public void Dispose()
        {
            if (Handle == 0) return;
            Clear();
            DestroyHandle();
        }
    }

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnregisterHotKey(nint window, int id);
    [DllImport("user32.dll")] private static extern nint GetKeyboardLayout(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint MapVirtualKeyEx(uint code, uint type, nint layout);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int ToUnicodeEx(uint key, uint scan, byte[] state,
        StringBuilder output, int length, uint flags, nint layout);
}
