using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using MaccyPlus.App.Platform;

namespace MaccyPlus.App.Tests;

public sealed class WindowsServicesTests
{
    [Fact]
    public async Task OcrRecognizesTextFromTheUnpackagedTestProcess()
    {
        uint length = 0;
        Assert.Equal(15700, GetCurrentPackageFullName(ref length, 0)); // APPMODEL_ERROR_NO_PACKAGE

        using var sample = new Bitmap(580, 130);
        using var graphics = Graphics.FromImage(sample);
        using var font = new Font("Segoe UI", 54, FontStyle.Bold, GraphicsUnit.Pixel);
        graphics.Clear(Color.White);
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        graphics.DrawString("SAMPLE 2468", font, Brushes.Black, 10, 20);
        using var png = new MemoryStream();
        sample.Save(png, ImageFormat.Png);
        var text = await ImageText.Recognize(png.ToArray());
        Assert.Contains("2468", text);
    }

    [Fact]
    public void DpapiRoundTripsInventedBytes()
    {
        var protector = new DpapiProtector();
        byte[] sample = [4, 12, 19, 24];
        var encrypted = protector.Protect(sample);
        Assert.NotEqual(sample, encrypted);
        Assert.Equal(sample, protector.Unprotect(encrypted));
    }

    [Theory]
    [InlineData("test ä 🎈\nWrite-Output Sample")]
    [InlineData("")]
    public async Task PowerShellReadsClipAsUtf8FromStdin(string sample)
    {
        var expected = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(sample));
        var script = "$text = [Console]::In.ReadToEnd(); " +
            "$bytes = [Text.Encoding]::UTF8.GetBytes($text); " +
            $"if ([Convert]::ToBase64String($bytes) -cne '{expected}') {{ exit 7 }}";
        await PowerShellCommand.Run(script, sample, CancellationToken.None);
    }

    [Fact]
    public async Task CommandTimesOutWhileWaiting()
    {
        const string wait = "[Threading.ManualResetEvent]::new($false).WaitOne()";
        var error = await Assert.ThrowsAsync<TimeoutException>(() =>
            PowerShellCommand.Run(wait, "", CancellationToken.None, TimeSpan.FromSeconds(1)));
        Assert.Equal("The PowerShell command took too long.", error.Message);
    }

    [Fact]
    public async Task CancellingTheCommandEndsItsChild()
    {
        var folder = Directory.CreateTempSubdirectory("maccyplus-job-");
        var pids = Path.Combine(folder.FullName, "pids.txt");
        var eventName = $@"Local\MaccyPlus-test-{Guid.NewGuid():N}";
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, eventName);
        using var stop = new CancellationTokenSource();
        const string wait = "[Threading.ManualResetEvent]::new($false).WaitOne()";
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(wait));
        var escapedPath = pids.Replace("'", "''", StringComparison.Ordinal);
        var script = $"""
            $child = Start-Process -FilePath (Join-Path $PSHOME 'powershell.exe') -NoNewWindow -PassThru -ArgumentList '-NoProfile','-NonInteractive','-EncodedCommand','{encoded}'
            [IO.File]::WriteAllText('{escapedPath}', "$PID,$($child.Id)")
            $ready = [Threading.EventWaitHandle]::OpenExisting('{eventName}')
            $ready.Set() | Out-Null
            {wait}
            """;
        var running = PowerShellCommand.Run(script, "", stop.Token);
        try
        {
            Assert.True(await Task.Run(() => ready.WaitOne(TimeSpan.FromSeconds(15))));
            var ids = File.ReadAllText(pids).Split(',').Select(int.Parse).ToArray();
            Assert.Equal(2, ids.Length);
            using var parent = Process.GetProcessById(ids[0]);
            using var child = Process.GetProcessById(ids[1]);
            Assert.False(parent.HasExited);
            Assert.False(child.HasExited);
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
            await Task.WhenAll(parent.WaitForExitAsync(), child.WaitForExitAsync()).WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            stop.Cancel();
            try { await running; }
            catch (OperationCanceledException) { }
            finally { folder.Delete(recursive: true); }
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int GetCurrentPackageFullName(ref uint length, nint name);
}
