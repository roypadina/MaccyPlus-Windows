using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;

namespace MaccyPlus.Core;

// Hash the decoded raster so lossless PNG compression, filtering and metadata do not affect loop detection.
internal static class PngPixels
{
    private static ReadOnlySpan<byte> Signature => [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly (int X, int Y, int Dx, int Dy)[] Adam7 =
        [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)];

    internal const int MaxPixels = 100_000_000;
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);

    public static (int Width, int Height)? Size(ReadOnlySpan<byte> png)
    {
        if (png.Length < 33 || !png[..8].SequenceEqual(Signature) ||
            BinaryPrimitives.ReadInt32BigEndian(png[8..]) != 13 || !png.Slice(12, 4).SequenceEqual("IHDR"u8)) return null;
        var width = BinaryPrimitives.ReadInt32BigEndian(png[16..]);
        var height = BinaryPrimitives.ReadInt32BigEndian(png[20..]);
        return width > 0 && height > 0 && (long)width * height <= MaxPixels ? (width, height) : null;
    }

    public static string? Digest(byte[] png, CancellationToken stop)
    {
        if (Size(png) is not { } size) return null;
        var (width, height) = size;
        var started = Stopwatch.GetTimestamp();
        var (depth, color, interlace) = ((int)png[24], png[25], png[28]);
        var channels = color switch { 0 or 3 => 1, 2 => 3, 4 => 2, 6 => 4, _ => 0 };
        if (channels == 0 || depth is not (1 or 2 or 4 or 8 or 16) || depth < 8 && color is not (0 or 3) ||
            depth == 16 && color == 3 || png[26] != 0 || png[27] != 0 || interlace > 1) return null;

        var paletteOffset = 0;
        var paletteLength = 0;
        var transparencyOffset = 0;
        var transparencyLength = 0;
        var firstIdat = -1;
        var ended = false;
        try
        {
            for (var offset = 33; offset <= png.Length - 12;)
            {
                CheckTime();
                var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset));
                if (length < 0 || length > png.Length - offset - 12) return null;
                var type = png.AsSpan(offset + 4, 4);
                if (type.SequenceEqual("IDAT"u8) && firstIdat < 0) firstIdat = offset;
                else if (type.SequenceEqual("PLTE"u8)) (paletteOffset, paletteLength) = (offset + 8, length);
                else if (type.SequenceEqual("tRNS"u8)) (transparencyOffset, transparencyLength) = (offset + 8, length);
                else if (type.SequenceEqual("IEND"u8)) { ended = length == 0; break; }
                offset += length + 12;
            }
            if (!ended || firstIdat < 0 || color == 3 && (paletteLength == 0 || paletteLength % 3 != 0)) return null;

            using var compressed = new ImageData(png, firstIdat, CheckTime);
            using var decoder = new ZLibStream(compressed, CompressionMode.Decompress);
            // Hash the seven disjoint Adam7 pixel sets in both encodings. Their ordering
            // is identical even when the decoder receives the scanlines in a different order.
            var hashes = Adam7.Select(_ => IncrementalHash.CreateHash(HashAlgorithmName.SHA256)).ToArray();
            try
            {
                var output = new byte[32 * 1024];
                if (interlace == 0)
                {
                    DecodeRows(decoder, width, height, channels, depth, (row, columns, y) =>
                    {
                        for (var pass = 0; pass < Adam7.Length; pass++)
                        {
                            var (x, start, dx, dy) = Adam7[pass];
                            if (y >= start && (y - start) % dy == 0)
                                HashRow(hashes[pass], row, x, dx, columns);
                        }
                    }, CheckTime);
                }
                else
                {
                    for (var pass = 0; pass < Adam7.Length; pass++)
                    {
                        var (x, y, dx, dy) = Adam7[pass];
                        if (x >= width || y >= height) continue;
                        var columns = (width - x + dx - 1) / dx;
                        var rows = (height - y + dy - 1) / dy;
                        var hash = hashes[pass];
                        DecodeRows(decoder, columns, rows, channels, depth,
                            (row, count, _) => HashRow(hash, row, 0, 1, count), CheckTime);
                    }
                }
                if (decoder.ReadByte() != -1) return null;
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                foreach (var hash in hashes) digest.AppendData(hash.GetHashAndReset());
                return Convert.ToHexString(digest.GetHashAndReset());

                void HashRow(IncrementalHash hash, ReadOnlySpan<byte> row, int x, int dx, int columns)
                {
                    var palette = png.AsSpan(paletteOffset, paletteLength);
                    var transparency = png.AsSpan(transparencyOffset, transparencyLength);
                    var used = 0;
                    for (; x < columns; x += dx)
                    {
                        var pixel = output.AsSpan(used, 8);
                        WritePixel(row, x * channels, pixel, depth, color, palette, transparency);
                        used += 8;
                        if (used != output.Length) continue;
                        CheckTime();
                        hash.AppendData(output);
                        used = 0;
                    }
                    if (used != 0) hash.AppendData(output.AsSpan(0, used));
                }
            }
            finally
            {
                foreach (var hash in hashes) hash.Dispose();
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or TimeoutException) { return null; }

        void CheckTime()
        {
            stop.ThrowIfCancellationRequested();
            if (Stopwatch.GetElapsedTime(started) >= Budget) throw new TimeoutException();
        }
    }

    private delegate void ScanlineChunk(ReadOnlySpan<byte> bytes, int pixels, int y);

    private static void DecodeRows(Stream decoder, int width, int height, int channels, int depth, ScanlineChunk inspect, Action checkTime)
    {
        // A chunk ends on a sample-byte boundary and on a multiple of every Adam7 step.
        const int chunkPixels = 4096;
        var bits = channels * depth;
        var length = (int)(((long)width * bits + 7) / 8);
        var bytesPerPixel = (bits + 7) / 8;
        var above = height == 1 ? [] : new byte[length];
        var buffer = new byte[Math.Min(length, chunkPixels * bits / 8)];
        Span<byte> left = stackalloc byte[8];
        Span<byte> upperLeft = stackalloc byte[8];
        for (var y = 0; y < height; y++)
        {
            var filter = decoder.ReadByte();
            if (filter is < 0 or > 4) throw new InvalidDataException();
            left.Clear();
            upperLeft.Clear();
            var slot = 0;
            var offset = 0;
            for (var x = 0; x < width; x += chunkPixels)
            {
                checkTime();
                var pixels = Math.Min(chunkPixels, width - x);
                var row = buffer.AsSpan(0, (pixels * bits + 7) / 8);
                var previous = above.Length == 0 ? Span<byte>.Empty : above.AsSpan(offset, row.Length);
                decoder.ReadExactly(row);
                if (filter == 0)
                {
                    if (!previous.IsEmpty) row.CopyTo(previous);
                }
                else
                {
                    for (var i = 0; i < row.Length; i++)
                    {
                        var top = previous.IsEmpty ? 0 : previous[i];
                        var estimate = filter switch
                        {
                            1 => left[slot], 2 => top, 3 => (left[slot] + top) / 2,
                            _ => Paeth(left[slot], top, upperLeft[slot]),
                        };
                        var value = (byte)(row[i] + estimate);
                        row[i] = left[slot] = value;
                        upperLeft[slot] = (byte)top;
                        if (!previous.IsEmpty) previous[i] = value;
                        slot++;
                        if (slot == bytesPerPixel) slot = 0;
                    }
                }
                inspect(row, pixels, y);
                offset += row.Length;
            }
        }
    }

    // Expose the consecutive IDAT payloads to the inflater without copying the compressed picture.
    private sealed class ImageData(byte[] png, int first, Action checkTime) : Stream
    {
        private int next = first;
        private int position, remaining;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            while (remaining == 0)
            {
                checkTime();
                if (next > png.Length - 12 || !png.AsSpan(next + 4, 4).SequenceEqual("IDAT"u8)) return 0;
                remaining = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(next));
                position = next + 8;
                next += remaining + 12;
            }
            var count = Math.Min(remaining, buffer.Length);
            png.AsSpan(position, count).CopyTo(buffer);
            position += count;
            remaining -= count;
            return count;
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
        if (alpha == 0) { output.Clear(); return; }
        BinaryPrimitives.WriteUInt16BigEndian(output, (ushort)(r * (65535 / max)));
        BinaryPrimitives.WriteUInt16BigEndian(output[2..], (ushort)(g * (65535 / max)));
        BinaryPrimitives.WriteUInt16BigEndian(output[4..], (ushort)(b * (65535 / max)));
        BinaryPrimitives.WriteUInt16BigEndian(output[6..], (ushort)(alpha * (65535 / max)));
    }
}
