using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using MaccyPlus.App.Platform;
using MaccyPlus.Core;

namespace MaccyPlus.App.Tests;

public sealed class ClipboardPortTests
{
    [Fact]
    public async Task OwnWriteKeepsTheCloudMarkAndDeliversChangeOnTheUiThread()
    {
        // The real clipboard belongs to this disposable CI session.
        if (Environment.GetEnvironmentVariable("MACCYPLUS_TEST_CLIPBOARD") != "1") return;

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var ui = Dispatcher.CurrentDispatcher;
            ui.BeginInvoke(new Action(async () =>
            {
                try
                {
                    using var port = new ClipboardPort(ui);
                    try
                    {
                        var changed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        port.Changed += () => changed.TrySetResult(ui.CheckAccess());
                        var clipId = Guid.NewGuid();
                        var sequence = Assert.IsType<uint>(await port.WritePicked(
                            [ClipContent.OfText("Invented clipboard clip")], clipId, keepLocal: true));
                        Assert.Equal(sequence, port.Sequence);
                        Assert.True(port.IsOwnSequence(sequence));
                        Assert.True(await changed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
                        var marks = Assert.IsType<ClipboardMarks>(await port.Marks());
                        Assert.Equal(OwnWrite.Picked, marks.Own);
                        Assert.Equal(clipId, marks.PickedClipId);
                        Assert.False(marks.CanUploadToCloud);
                        Assert.Null(await port.Write([ClipContent.OfText("This write should be refused")], OwnWrite.ActionResult,
                            keepLocal: false, onlyIf: unchecked(sequence - 1)));
                        var values = await port.Read(marks, new HashSet<ClipFormat> { ClipFormat.Text });
                        Assert.Equal("Invented clipboard clip", System.Text.Encoding.UTF8.GetString(Assert.Single(values!).Data()!));

                        AddFormatAsAnotherProgram();
                        Assert.NotEqual(sequence, port.Sequence);
                        marks = Assert.IsType<ClipboardMarks>(await port.Marks());
                        Assert.Equal(OwnWrite.Picked, marks.Own);

                        System.Windows.Clipboard.SetText("Invented copy from another program");
                        marks = Assert.IsType<ClipboardMarks>(await port.Marks());
                        Assert.Equal(OwnWrite.None, marks.Own);
                    }
                    finally { await port.Clear(); }
                    completion.SetResult();
                }
                catch (Exception e) { completion.SetException(e); }
                finally { ui.BeginInvokeShutdown(DispatcherPriority.Send); }
            }));
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }

    private static void AddFormatAsAnotherProgram()
    {
        using var window = new HwndSource(new HwndSourceParameters("Other program") { WindowStyle = 0 });
        Assert.True(OpenClipboard(window.Handle));
        try { Assert.NotEqual(0, SetClipboardData(RegisterClipboardFormat("Invented extra format"), GlobalAlloc(0x0042, 4))); }
        finally { CloseClipboard(); }
    }

    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint window);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format, nint memory);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint bytes);
}
