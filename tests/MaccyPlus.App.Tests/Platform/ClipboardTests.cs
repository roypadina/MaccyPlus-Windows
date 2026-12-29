using System.Buffers.Binary;
using MaccyPlus.App.Platform;
using MaccyPlus.Core;

namespace MaccyPlus.App.Tests;

public sealed class ClipboardTests
{
    [Theory]
    [InlineData(true, false, null)]
    [InlineData(false, true, null)]
    [InlineData(false, false, false)]
    public void PrivateMarksPreventAnyValueRequest(bool exclude, bool viewerIgnore, bool? history)
    {
        var marks = new ClipboardMarks(5, new HashSet<string>(), null, null, null, exclude, viewerIgnore, history, null, OwnWrite.None);
        var reads = 0;
        var values = ClipboardPort.ReadChecked<IReadOnlyList<ClipContent>>(marks, () => 5, () => marks, () => { reads++; return []; });
        Assert.Null(values);
        Assert.Equal(0, reads);
    }

    [Fact]
    public void RereadMarksBeforeAskingForValues()
    {
        var marks = new ClipboardMarks(5, new HashSet<string> { "CF_UNICODETEXT" }, null, null, null, false, false, true, null, OwnWrite.None);
        var values = ClipboardPort.ReadChecked<IReadOnlyList<ClipContent>>(marks, () => 5, () => marks with { CanUploadToCloud = false },
            () => throw new InvalidOperationException());
        Assert.Null(values);
    }

    [Fact]
    public void DelayedRenderIsRetriedUnderTheSameOpen()
    {
        var sequence = 5u;
        var marks = new ClipboardMarks(sequence, new HashSet<string> { "CF_UNICODETEXT" }, null, null, null, false, false, null, null, OwnWrite.None);
        var reads = 0;
        var values = ClipboardPort.ReadChecked<IReadOnlyList<ClipContent>>(marks, () => sequence, () => marks with { Sequence = sequence }, () =>
        {
            if (reads++ == 0) sequence++;
            return [ClipContent.OfText("sample")];
        });
        Assert.Single(values!);
        Assert.Equal(2, reads);
    }

    [Fact]
    public void DibV5PreservesAlphaAndClassicDibIsOpaque()
    {
        byte[] bgra = [10, 40, 200, 128, 0, 0, 0, 0];
        var (v5, dib) = ClipboardImage.EncodeDibs(2, 1, bgra);
        Assert.Equal(bgra, ClipboardImage.DecodeDib(v5)!.Value.Pixels);
        Assert.Equal(new byte[] { 10, 40, 200, 255, 0, 0, 0, 255 }, ClipboardImage.DecodeDib(dib)!.Value.Pixels);
    }

    [Fact]
    public void RejectsDibWithOversizedDimensionsOrTruncatedPixels()
    {
        var (v5, _) = ClipboardImage.EncodeDibs(1, 1, [0, 0, 0, 255]);
        Assert.Null(ClipboardImage.DecodeDib(v5[..^1]));
        BinaryPrimitives.WriteInt32LittleEndian(v5.AsSpan(4), int.MaxValue);
        Assert.Null(ClipboardImage.DecodeDib(v5));
    }

    [Fact]
    public void DropFilesRequireACompleteList()
    {
        string[] paths = [@"C:\Example\one.txt", @"C:\Example\二.txt"];
        var bytes = ClipboardFiles.Encode(paths);
        Assert.Equal(paths, ClipboardFiles.Decode(bytes));
        Assert.Null(ClipboardFiles.Decode(bytes[..^2]));
    }
}
