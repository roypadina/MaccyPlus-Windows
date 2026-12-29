using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

namespace MaccyPlus.Core;

// Hash the decoded raster so lossless PNG compression, filtering and metadata do not affect loop detection.
internal static class PngPixels
{
    private static ReadOnlySpan<byte> Signature => [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly (int X, int Y, int Dx, int Dy)[] Adam7 =
        [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)];

    public static string? Digest(ReadOnlySpan<byte> png)
    {
        if (png.Length < 33 || !png[..8].SequenceEqual(Signature) ||
            BinaryPrimitives.ReadInt32BigEndian(png[8..]) != 13 || !png.Slice(12, 4).SequenceEqual("IHDR"u8)) return null;
        var width = BinaryPrimitives.ReadInt32BigEndian(png[16..]);
        var height = BinaryPrimitives.ReadInt32BigEndian(png[20..]);
        var (depth, color, interlace) = ((int)png[24], png[25], png[28]);
        var channels = color switch { 0 or 3 => 1, 2 => 3, 4 => 2, 6 => 4, _ => 0 };
        if (width < 1 || height < 1 || (long)width * height > 20_000_000 || channels == 0 ||
            depth is not (1 or 2 or 4 or 8 or 16) || depth < 8 && color is not (0 or 3) ||
            depth == 16 && color == 3 || png[26] != 0 || png[27] != 0 || interlace > 1) return null;

        using var compressed = new MemoryStream();
        ReadOnlySpan<byte> palette = [], transparency = [];
        bool ended = false;
        for (var offset = 33; offset <= png.Length - 12;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png[offset..]);
            if (length < 0 || length > png.Length - offset - 12) return null;
            var type = png.Slice(offset + 4, 4);
            var data = png.Slice(offset + 8, length);
            if (type.SequenceEqual("IDAT"u8)) compressed.Write(data);
            else if (type.SequenceEqual("PLTE"u8)) palette = data;
            else if (type.SequenceEqual("tRNS"u8)) transparency = data;
            else if (type.SequenceEqual("IEND"u8)) { ended = true; break; }
            offset += length + 12;
        }
        if (!ended || compressed.Length == 0 || color == 3 && (palette.Length == 0 || palette.Length % 3 != 0)) return null;
        compressed.Position = 0;

        try
        {
            using var decoder = new ZLibStream(compressed, CompressionMode.Decompress);
            var raster = new byte[8 + width * height * 8];
            BinaryPrimitives.WriteInt32BigEndian(raster, width);
            BinaryPrimitives.WriteInt32BigEndian(raster.AsSpan(4), height);
            foreach (var pass in interlace == 0 ? [(0, 0, 1, 1)] : Adam7)
                DecodePass(decoder, raster, width, height, pass, channels, depth, color, palette, transparency);
            if (decoder.ReadByte() != -1) return null;
            return Convert.ToHexString(SHA256.HashData(raster));
        }
        catch (Exception e) when (e is IOException or InvalidDataException) { return null; }
    }

    private static void DecodePass(Stream decoder, byte[] raster, int width, int height, (int X, int Y, int Dx, int Dy) pass,
        int channels, int depth, int color, ReadOnlySpan<byte> palette, ReadOnlySpan<byte> transparency)
    {
        if (pass.X >= width || pass.Y >= height) return;
        var columns = (width - pass.X + pass.Dx - 1) / pass.Dx;
        var length = (columns * channels * depth + 7) / 8;
        var bytesPerPixel = (channels * depth + 7) / 8;
        var previous = new byte[length];
        var row = new byte[length];
        for (var y = pass.Y; y < height; y += pass.Dy)
        {
            var filter = decoder.ReadByte();
            if (filter is < 0 or > 4) throw new InvalidDataException();
            decoder.ReadExactly(row);
            Unfilter(row, previous, filter, bytesPerPixel);
            for (var x = 0; x < columns; x++)
            {
                var pixel = raster.AsSpan(8 + (y * width + pass.X + x * pass.Dx) * 8, 8);
                WritePixel(row, x * channels, pixel, depth, color, palette, transparency);
            }
            (previous, row) = (row, previous);
        }
    }

    private static void Unfilter(byte[] row, byte[] above, int filter, int step)
    {
        if (filter == 0) return;
        for (var i = 0; i < row.Length; i++)
        {
            var left = i < step ? 0 : row[i - step];
            var upperLeft = i < step ? 0 : above[i - step];
            var estimate = filter switch
            {
                1 => left, 2 => above[i], 3 => (left + above[i]) / 2,
                _ => Paeth(left, above[i], upperLeft),
            };
            row[i] = (byte)(row[i] + estimate);
        }
    }

    private static int Paeth(int left, int above, int corner)
    {
        var l = Math.Abs(above - corner);
        var a = Math.Abs(left - corner);
        var c = Math.Abs(left + above - 2 * corner);
        return l <= a && l <= c ? left : a <= c ? above : corner;
    }

    private static int Sample(ReadOnlySpan<byte> row, int i, int depth) => depth switch
    {
        16 => BinaryPrimitives.ReadUInt16BigEndian(row[(2 * i)..]),
        8 => row[i],
        _ => (row[i * depth / 8] >> (8 - depth - i * depth % 8)) & ((1 << depth) - 1),
    };

    private static void WritePixel(ReadOnlySpan<byte> row, int first, Span<byte> output, int depth, int color,
        ReadOnlySpan<byte> palette, ReadOnlySpan<byte> transparency)
    {
        var r = Sample(row, first, depth);
        var g = r;
        var b = r;
        var max = (1 << depth) - 1;
        var alpha = max;
        switch (color)
        {
            case 0:
                if (transparency.Length >= 2 && r == BinaryPrimitives.ReadUInt16BigEndian(transparency)) alpha = 0;
                break;
            case 2 or 6:
                g = Sample(row, first + 1, depth);
                b = Sample(row, first + 2, depth);
                if (color == 6) alpha = Sample(row, first + 3, depth);
                else if (transparency.Length >= 6 && r == BinaryPrimitives.ReadUInt16BigEndian(transparency) &&
                         g == BinaryPrimitives.ReadUInt16BigEndian(transparency[2..]) &&
                         b == BinaryPrimitives.ReadUInt16BigEndian(transparency[4..])) alpha = 0;
                break;
            case 3:
                var index = r;
                if (index * 3 + 2 >= palette.Length) throw new InvalidDataException();
                alpha = index < transparency.Length ? transparency[index] : 255;
                (r, g, b, max) = (palette[index * 3], palette[index * 3 + 1], palette[index * 3 + 2], 255);
                break;
            case 4:
                alpha = Sample(row, first + 1, depth);
                break;
        }
        if (alpha == 0) return;
        BinaryPrimitives.WriteUInt16BigEndian(output, (ushort)(r * (65535 / max)));
        BinaryPrimitives.WriteUInt16BigEndian(output[2..], (ushort)(g * (65535 / max)));
        BinaryPrimitives.WriteUInt16BigEndian(output[4..], (ushort)(b * (65535 / max)));
        BinaryPrimitives.WriteUInt16BigEndian(output[6..], (ushort)(alpha * (65535 / max)));
    }
}
