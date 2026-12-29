using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MaccyPlus.Core;

internal static class PluginFiles
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static string DecodeScript(byte[] bytes)
    {
        try
        {
            return Utf8.GetString(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)
                ? bytes.AsSpan(Encoding.UTF8.Preamble.Length) : bytes);
        }
        catch (DecoderFallbackException) { throw new ActionException("A JavaScript entry is not UTF-8."); }
    }

    internal static byte[] Read(string path, int maxBytes)
    {
        RequireUnlinked(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (OperatingSystem.IsWindows()) VerifyWindowsFile(file.SafeFileHandle, path);
        return Read(file, maxBytes);
    }

    internal static byte[] Read(Stream file, int maxBytes)
    {
        if (file.Length > maxBytes) throw new ActionException("A package file exceeds its size limit.");
        var bytes = new byte[checked((int)file.Length)];
        file.ReadExactly(bytes);
        if (file.ReadByte() != -1) throw new ActionException("A package file changed while loading.");
        return bytes;
    }

    internal static string FullPath(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (OperatingSystem.IsWindows() && (full.Length < 3 || full[1] != ':'
                || !char.IsAsciiLetter(full[0]) || full[2] != Path.DirectorySeparatorChar))
            throw UnsafePath();
        return full;
    }

    /// <summary>
    /// The folder itself, reached without links: AppData itself may be moved with a junction, and that is the user's choice.
    /// A link at or below the folder is still refused.
    /// </summary>
    internal static string Base(string path)
    {
        var full = FullPath(path);
        if (Path.GetDirectoryName(full) is not { } parent) return full;
        parent = Base(parent);
        // A drive itself is no link, and asking for its target throws.
        var target = Path.GetDirectoryName(parent) is not null && Directory.Exists(parent)
            ? new DirectoryInfo(parent).ResolveLinkTarget(returnFinalTarget: true) : null;
        return Path.Combine(target is null ? parent : Base(target.FullName), Path.GetFileName(full));
    }

    internal static void RequireUnlinked(string path)
    {
        for (string? current = FullPath(path); current is not null; current = Path.GetDirectoryName(current))
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw UnsafePath();
    }

    internal static string Entry(string folder, string entry)
    {
        if (!PluginManifest.IsSafeEntry(entry)) throw UnsafePath();
        // Only validated relative, slash-delimited components reach the filesystem.
        return Path.Combine(folder, entry.Replace('/', Path.DirectorySeparatorChar));
    }

    // Check the opened file too, so substituting a junction during path lookup cannot escape the package.
    private static void VerifyWindowsFile(SafeFileHandle file, string path)
    {
        var final = new StringBuilder(32768);
        var length = GetFinalPathNameByHandleW(file, final, (uint)final.Capacity, 0);
        if (length == 0 || length >= final.Capacity
            || !string.Equals(final.ToString(), @"\\?\" + FullPath(path), StringComparison.OrdinalIgnoreCase)
            || !GetFileInformationByHandle(file, out var info) || info.NumberOfLinks != 1)
            throw UnsafePath();
    }

    private static ActionException UnsafePath() => new("Plugin files must use local paths without links.");

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        public uint Volume, SizeHigh, SizeLow, NumberOfLinks, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint capacity, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);
}
