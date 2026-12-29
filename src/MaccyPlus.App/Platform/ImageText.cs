using System.Buffers.Binary;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace MaccyPlus.App.Platform;

public static class ImageText
{
    public static Task<string?> Recognize(byte[] png) => Task.Run(async () =>
    {
        try
        {
            if (png.Length > ClipboardPort.MaxBytes || !ClipboardImage.ValidPng(png)) return null;
            var engine = OcrEngine.TryCreateFromUserProfileLanguages();
            if (engine is null || OcrEngine.MaxImageDimension == 0) return null;
            var width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16));
            var height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20));
            var limit = (int)OcrEngine.MaxImageDimension;
            using var stream = new MemoryStream(png, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            if (width >= height && width > limit) image.DecodePixelWidth = limit;
            else if (height > limit) image.DecodePixelHeight = limit;
            image.EndInit();
            if (image.PixelWidth > limit || image.PixelHeight > limit) return null;
            var bitmap = new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0);
            var pixels = new byte[checked(bitmap.PixelWidth * bitmap.PixelHeight)];
            bitmap.CopyPixels(pixels, bitmap.PixelWidth, 0);
            using var writer = new DataWriter();
            writer.WriteBytes(pixels);
            var buffer = writer.DetachBuffer();
            using var software = SoftwareBitmap.CreateCopyFromBuffer(buffer, BitmapPixelFormat.Gray8, bitmap.PixelWidth, bitmap.PixelHeight);
            var result = await engine.RecognizeAsync(software);
            return string.IsNullOrWhiteSpace(result.Text) ? null : result.Text;
        }
        catch (Exception e) when (e is not (OutOfMemoryException or StackOverflowException))
        {
            return null;
        }
    });
}
