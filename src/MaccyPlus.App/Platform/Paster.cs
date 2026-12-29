using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using MaccyPlus.Core;

namespace MaccyPlus.App.Platform;

public readonly record struct PasteTarget(nint Window, nint Control, uint Process, uint Thread, uint ControlThread = 0);

public sealed class Paster(ClipboardPort clipboard, INotices notices)
{
    private const string Copied = "The clip is on the clipboard. Paste it in the destination app.";
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(500);
    private static readonly int[] Modifiers = [0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C];

    public PasteTarget Remember()
    {
        var window = DesktopNative.GetForegroundWindow();
        var thread = DesktopNative.GetWindowThreadProcessId(window, out var process);
        var control = FocusedControl(thread);
        var controlThread = control == 0 ? 0 : DesktopNative.GetWindowThreadProcessId(control, out _);
        return new(window, control, process, thread, controlThread);
    }

    /// <summary>Call on the UI thread after the popup has closed, with the number of the clipboard write to paste.</summary>
    public async Task<bool> Paste(PasteTarget target, uint sequence, CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
        if (!StillExists(target) || !CanInject(target)) return Refuse(sequence);
        if (DesktopNative.GetForegroundWindow() != target.Window) SetForegroundWindow(target.Window);

        var clock = Stopwatch.StartNew();
        while (true)
        {
            var focus = PasteDecision.Focus(StillExists(target), DesktopNative.GetForegroundWindow() == target.Window,
                canInject: true, clock.Elapsed < Patience);
            if (focus == PasteStep.Refuse) return Refuse(sequence);
            if (focus == PasteStep.Send) break;
            await Task.Delay(15, stop);
        }

        RestoreControl(target);
        clock.Restart();
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            var held = Modifiers.Where(DesktopNative.Down).ToArray();
            var step = PasteDecision.Input(SafeForeground(target), clipboard.IsOwnSequence(sequence), held.Length > 0,
                clock.Elapsed < Patience);
            if (step == PasteStep.Refuse) return Refuse(sequence);
            if (step == PasteStep.Wait)
            {
                await Task.Delay(15, stop);
                continue;
            }
            List<Input> keys = [];
            if (step == PasteStep.ReleaseAndSend)
                foreach (var key in held) keys.Add(Key(key, up: true));
            keys.AddRange([Key(0xA2, up: false), Key(0x56, up: false), Key(0x56, up: true), Key(0xA2, up: true)]);
            if (!SafeForeground(target) || !clipboard.IsOwnSequence(sequence)) return Refuse(sequence);
            return SendInput((uint)keys.Count, [.. keys], Marshal.SizeOf<Input>()) == keys.Count || Refuse(sequence);
        }
    }

    private bool Refuse(uint sequence)
    {
        notices.Show(clipboard.IsOwnSequence(sequence) ? Copied : "The clipboard changed before MaccyPlus could paste.");
        return false;
    }

    private static bool StillExists(PasteTarget target) =>
        target.Window != 0 && target.Process != 0 && IsWindow(target.Window) && !IsIconic(target.Window) &&
        DesktopNative.GetWindowThreadProcessId(target.Window, out var process) == target.Thread && process == target.Process;

    private static bool SafeForeground(PasteTarget target) =>
        DesktopNative.GetForegroundWindow() == target.Window && StillExists(target) &&
        (target.Control == 0 || (target.Control == target.Window || IsChild(target.Window, target.Control)) &&
            DesktopNative.GetWindowThreadProcessId(target.Control, out _) == target.ControlThread &&
            FocusedControl(target.Thread) == target.Control);

    private static nint FocusedControl(uint thread)
    {
        if (thread == 0) return 0;
        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
        return GetGUIThreadInfo(thread, ref info) ? info.Focus : 0;
    }

    private static void RestoreControl(PasteTarget target)
    {
        if (target.Control == 0 || target.Control == target.Window || FocusedControl(target.Thread) == target.Control ||
            !IsChild(target.Window, target.Control) || IsHungAppWindow(target.Window))
            return;
        var thread = GetCurrentThreadId();
        var attached = thread != target.ControlThread;
        if (attached && !AttachThreadInput(thread, target.ControlThread, true)) return;
        try
        {
            if (DesktopNative.GetForegroundWindow() == target.Window && StillExists(target) &&
                DesktopNative.GetWindowThreadProcessId(target.Control, out _) == target.ControlThread)
                SetFocus(target.Control);
        }
        finally { if (attached) AttachThreadInput(thread, target.ControlThread, false); }
    }

    private static bool CanInject(PasteTarget target)
    {
        using var process = SourceApps.OpenProcess(0x1000, false, target.Process);
        using var self = SourceApps.OpenProcess(0x1000, false, (uint)Environment.ProcessId);
        var integrity = Integrity(self);
        var destination = Integrity(process);
        if (target.Control != 0)
        {
            DesktopNative.GetWindowThreadProcessId(target.Control, out var controlProcess);
            if (controlProcess == 0) return false;
            if (controlProcess != target.Process)
            {
                using var control = SourceApps.OpenProcess(0x1000, false, controlProcess);
                if (Integrity(control) is not { } childIntegrity || integrity is null || childIntegrity > integrity)
                    return false;
            }
        }
        return integrity is not null && destination is not null && destination <= integrity;
    }

    private static unsafe uint? Integrity(SafeProcessHandle process)
    {
        if (process.IsInvalid || !OpenProcessToken(process, 0x0008, out var token)) return null;
        using (token)
        {
            GetTokenInformation(token, 25, 0, 0, out var bytes); // TokenIntegrityLevel
            if (bytes is 0 or > 1024) return null;
            var data = stackalloc byte[(int)bytes];
            if (!GetTokenInformation(token, 25, (nint)data, bytes, out _)) return null;
            var sid = *(nint*)data;
            var count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
            return count == 0 ? null : (uint)Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)count - 1));
        }
    }

    private static Input Key(int key, bool up) => new()
    {
        Type = 1,
        Data = new() { Keyboard = new() { Key = (ushort)key,
            Flags = (up ? 2u : 0u) | (key is 0xA3 or 0xA5 or 0x5B or 0x5C ? 1u : 0u) } },
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public DesktopNative.Rect CaretRect;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public InputData Data; }
    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public KeyInput Keyboard;
        [FieldOffset(0)] public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyInput { public ushort Key, Scan; public uint Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput { public int X, Y; public uint MouseData, Flags, Time; public nuint Extra; }

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsChild(nint parent, nint child);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsHungAppWindow(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool AttachThreadInput(uint source, uint target, [MarshalAs(UnmanagedType.Bool)] bool attach);
    [DllImport("user32.dll")] private static extern nint SetFocus(nint window);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("advapi32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind, nint buffer, uint length, out uint needed);
    [DllImport("advapi32.dll")] private static extern nint GetSidSubAuthorityCount(nint sid);
    [DllImport("advapi32.dll")] private static extern nint GetSidSubAuthority(nint sid, uint number);
}
