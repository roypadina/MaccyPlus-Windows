using System.Buffers.Binary;
using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MaccyPlus.App.Platform;

internal static class ClipboardImage
{
    private const int MaxPixels = 100_000_000;
    private const uint Red = 0x00ff0000, Green = 0x0000ff00, Blue = 0x000000ff, Alpha = 0xff000000;
    private const uint Bitfields = 3, AlphaBitfields = 6;

    internal readonly record struct Raster(int Width, int Height, byte[] Pixels);

    public static bool ValidPng(byte[] png) => png.Length >= 33 &&
        png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) &&
        BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(8)) == 13 &&
        png.AsSpan(12, 4).SequenceEqual("IHDR"u8) &&
        ValidSize(BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));

    public static int PngLength(byte[] png)
    {
        if (!ValidPng(png)) return 0;
        var imageData = false;
        for (var offset = 8; offset <= png.Length - 12;)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset));
            var end = offset + 12L + length;
            if (end > png.Length) return 0;
            var kind = png.AsSpan(offset + 4, 4);
            if (kind.SequenceEqual("IDAT"u8)) imageData = true;
            if (kind.SequenceEqual("IEND"u8)) return imageData && length == 0 ? (int)end : 0;
            offset = (int)end;
        }
        return 0;
    }

    public static Raster ReadPng(byte[] png)
    {
        if (PngLength(png) == 0) throw new InvalidDataException("Invalid clipboard picture.");
        using var stream = new MemoryStream(png, writable: false);
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        if (!ValidSize(frame.PixelWidth, frame.PixelHeight))
            throw new InvalidDataException("Invalid clipboard picture.");
        return Pixels(frame);
    }

    public static byte[]? ToPng(Raster raster)
    {
        var source = BitmapSource.Create(raster.Width, raster.Height, 96, 96, PixelFormats.Bgra32, null, raster.Pixels, raster.Width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.Length <= ClipboardPort.MaxBytes ? stream.ToArray() : null;
    }

    public static (byte[] V5, byte[] Classic) EncodeDibs(int width, int height, byte[] pixels)
    {
        const int v5Header = 124, classicHeader = 40;
        var stride = (width * 3 + 3) & ~3;
        if (!ValidSize(width, height) || (long)width * height * 4 + v5Header > ClipboardPort.MaxBytes ||
            (long)stride * height + classicHeader > ClipboardPort.MaxBytes)
            throw new InvalidDataException("Clipboard picture is too large.");

        var v5 = new byte[v5Header + pixels.Length];
        Header(v5, v5Header, width, -height, 32, Bitfields);
        Put(v5, 40, Red);
        Put(v5, 44, Green);
        Put(v5, 48, Blue);
        Put(v5, 52, Alpha);
        Put(v5, 56, 0x73524742); // LCS_sRGB
        Put(v5, 108, 4); // LCS_GM_IMAGES
        pixels.CopyTo(v5, v5Header);

        var classic = new byte[classicHeader + stride * height];
        Header(classic, classicHeader, width, height, 24, 0);
        for (var y = 0; y < height; y++)
        {
            var from = y * width * 4;
            var to = classicHeader + (height - 1 - y) * stride;
            for (var x = 0; x < width; x++, from += 4, to += 3)
                pixels.AsSpan(from, 3).CopyTo(classic.AsSpan(to));
        }
        return (v5, classic);
    }

    public static Raster? DecodeDib(byte[] bytes)
    {
        if (bytes.Length < 12) return null;
        var header = Read(bytes, 0);
        if (header == 12)
        {
            var coreWidth = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4));
            var coreHeight = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(6));
            var coreDepth = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(10));
            if (coreDepth is not (1 or 4 or 8 or 24) || !ValidSize(coreWidth, coreHeight)) return null;
            var coreOffset = 12 + (coreDepth <= 8 ? 3 * (1 << coreDepth) : 0);
            return DecodeLegacyBmp(bytes, coreOffset);
        }
        if (bytes.Length < 40) return null;
        if (header is not (40 or 52 or 56 or 108 or 124) || header > bytes.Length) return null;
        var width = (int)Read(bytes, 4);
        var signedHeight = (int)Read(bytes, 8);
        if (signedHeight == int.MinValue) return null;
        var height = Math.Abs(signedHeight);
        var bpp = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(14));
        var compression = Read(bytes, 16);
        if (!ValidSize(width, height) || BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(12)) != 1) return null;
        if (compression is 1 or 2) // RLE8 or RLE4
        {
            if (signedHeight < 0 || bpp != (compression == 1 ? 8 : 4)) return null;
            var entries = Read(bytes, 32);
            var maximum = 1u << bpp;
            if (entries > maximum) return null;
            return DecodeLegacyBmp(bytes, (int)header + 4 * (int)(entries == 0 ? maximum : entries));
        }
        if (compression == 5) // BI_PNG
        {
            var size = Read(bytes, 20);
            if (size == 0 || (long)header + size > bytes.Length) return null;
            try { return ReadPng(bytes[(int)header..(int)(header + size)]); }
            catch (Exception e) when (e is InvalidDataException or FileFormatException or NotSupportedException) { return null; }
        }
        if (bpp is not (1 or 4 or 8 or 16 or 24 or 32) || compression is not (0 or Bitfields or AlphaBitfields) ||
            (compression != 0 && bpp is not (16 or 32)))
            return null;

        uint red = bpp == 16 ? 0x7c00u : Red, green = bpp == 16 ? 0x03e0u : Green;
        uint blue = bpp == 16 ? 0x001fu : Blue, alpha = 0;
        var palette = (int)header;
        if (compression != 0)
        {
            var maskEnd = compression == AlphaBitfields ? 56 : 52;
            if (bytes.Length < maskEnd || (header != 40 && header < maskEnd)) return null;
            red = Read(bytes, 40); green = Read(bytes, 44); blue = Read(bytes, 48);
            if (header >= 56 || compression == AlphaBitfields) alpha = Read(bytes, 52);
            if (header == 40) palette = maskEnd;
        }
        else if (bpp == 32 && header >= 56 && Read(bytes, 52) == Alpha)
        {
            alpha = Alpha;
        }

        if (bpp is 16 or 32 && (red == 0 || green == 0 || blue == 0 ||
            (red & green) != 0 || (red & blue) != 0 || (green & blue) != 0 ||
            ((red | green | blue) & alpha) != 0 || (bpp == 16 && (red | green | blue | alpha) > ushort.MaxValue)))
            return null;

        var colors = Read(bytes, 32);
        if (bpp <= 8)
        {
            var maxColors = 1u << bpp;
            if (colors == 0) colors = maxColors;
            if (colors > maxColors) return null;
        }
        var offset = palette + (long)colors * 4;
        var stride = ((long)width * bpp + 31) / 32 * 4;
        var imageBytes = stride * height;
        if (header == 124 && Read(bytes, 116) != 0)
        {
            // In a packed DIB the color profile follows the pixels.
            var profile = Read(bytes, 112);
            if (profile < offset + imageBytes || (long)profile + Read(bytes, 116) > bytes.Length) return null;
        }
        if (offset + imageBytes > bytes.Length) return null;

        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var from = (int)(offset + (signedHeight < 0 ? y : height - 1 - y) * stride);
            var to = y * width * 4;
            for (var x = 0; x < width; x++, to += 4)
            {
                if (bpp <= 8)
                {
                    var index = (bytes[from + x * bpp / 8] >> (8 - bpp - x * bpp % 8)) & ((1 << bpp) - 1);
                    if (index >= colors) return null;
                    bytes.AsSpan(palette + index * 4, 3).CopyTo(pixels.AsSpan(to));
                }
                else if (bpp == 24)
                {
                    bytes.AsSpan(from + x * 3, 3).CopyTo(pixels.AsSpan(to));
                }
                else
                {
                    var value = bpp == 32 ? Read(bytes, from + x * 4) :
                        BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(from + x * 2));
                    pixels[to] = Channel(value, blue);
                    pixels[to + 1] = Channel(value, green);
                    pixels[to + 2] = Channel(value, red);
                    if (alpha != 0)
                    {
                        pixels[to + 3] = Channel(value, alpha);
                        continue;
                    }
                }
                pixels[to + 3] = 255;
            }
        }
        return new(width, height, pixels);
    }

    private static Raster? DecodeLegacyBmp(byte[] dib, int offset)
    {
        const int fileHeader = 14;
        if (offset >= dib.Length) return null;
        var bmp = new byte[fileHeader + dib.Length];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        Put(bmp, 2, (uint)bmp.Length);
        Put(bmp, 10, (uint)(fileHeader + offset));
        dib.CopyTo(bmp, fileHeader);
        try
        {
            using var stream = new MemoryStream(bmp, writable: false);
            var decoder = new BmpBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            return ValidSize(frame.PixelWidth, frame.PixelHeight) ? Pixels(frame) : null;
        }
        catch (Exception e) when (e is FileFormatException or IOException or NotSupportedException or ArgumentException) { return null; }
    }

    private static Raster Pixels(BitmapSource source)
    {
        var bitmap = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[checked(bitmap.PixelWidth * bitmap.PixelHeight * 4)];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        return new(bitmap.PixelWidth, bitmap.PixelHeight, pixels);
    }

    private static byte Channel(uint value, uint mask)
    {
        var shift = BitOperations.TrailingZeroCount(mask);
        var max = mask >> shift;
        return (byte)(((ulong)((value & mask) >> shift) * 255 + max / 2) / max);
    }

    private static bool ValidSize(int width, int height) => width > 0 && height > 0 && (long)width * height <= MaxPixels;
    private static uint Read(byte[] data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
    private static void Put(byte[] data, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);

    private static void Header(byte[] bytes, int size, int width, int height, ushort bpp, uint compression)
    {
        Put(bytes, 0, (uint)size);
        Put(bytes, 4, (uint)width);
        Put(bytes, 8, (uint)height);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(14), bpp);
        Put(bytes, 16, compression);
        Put(bytes, 20, (uint)(bytes.Length - size));
    }
}
