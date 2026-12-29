using System.Buffers.Binary;
using System.Text;

namespace MaccyPlus.App.Platform;

internal static class ClipboardFiles
{
    private const int Header = 20;
    static ClipboardFiles() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static byte[] Encode(string[] paths)
    {
        if (paths.Length == 0 || paths.Any(path => string.IsNullOrEmpty(path) || path.Contains('\0') || !Path.IsPathFullyQualified(path)))
            throw new InvalidDataException("Invalid file drop list.");
        var length = Header + 2L + paths.Sum(path => 2L * (path.Length + 1));
        if (length > ClipboardPort.MaxBytes) throw new InvalidDataException("Clipboard format is too large.");
        var data = new byte[(int)length];
        BinaryPrimitives.WriteInt32LittleEndian(data, Header);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(16), 1);
        var offset = Header;
        foreach (var path in paths)
            offset += Encoding.Unicode.GetBytes(path, data.AsSpan(offset)) + 2;
        return data;
    }

    public static string[]? Decode(byte[] data)
    {
        if (data.Length < Header) return null;
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (offset < Header || offset >= data.Length) return null;
        var wide = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(16)) != 0;
        var stride = wide ? 2 : 1;
        var encoding = wide ? Encoding.Unicode : Encoding.GetEncoding(0);
        List<string> paths = [];
        for (var start = (int)offset; start < data.Length - stride + 1;)
        {
            var end = start;
            while (end <= data.Length - stride && (data[end] != 0 || (wide && data[end + 1] != 0)))
                end += stride;
            if (end > data.Length - stride) return null;
            if (start == end) return paths.Count == 0 ? null : [.. paths];
            var path = encoding.GetString(data, start, end - start);
            if (!Path.IsPathFullyQualified(path)) return null;
            paths.Add(path);
            start = end + stride;
        }
        return null;
    }
}
