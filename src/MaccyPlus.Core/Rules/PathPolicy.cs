using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace MaccyPlus.Core;

public enum WindowsPathKind { None, Drive, Network, Device, Home, Environment, FileUri }
public enum PathType { File, Folder }

public interface IPathProbe
{
    bool IsFixedDrive(string root);
    FileAttributes? Attributes(string path);
}

/// <summary>Classifies copied paths without I/O. Automatic paths are verified one local component at a time.</summary>
public sealed partial class PathPolicy
{
    private readonly IPathProbe probe;
    private readonly Func<string> home;
    private readonly Func<string, string?> environment;

    public PathPolicy(IPathProbe? probe = null, Func<string>? home = null, Func<string, string?>? environment = null)
    {
        this.probe = probe ?? new WindowsPathProbe();
        this.home = home ?? (() => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        this.environment = environment ?? Environment.GetEnvironmentVariable;
    }

    public static WindowsPathKind Kind(string path)
    {
        if (path.StartsWith("file://", StringComparison.OrdinalIgnoreCase)) return WindowsPathKind.FileUri;
        if (path is "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith(@"~\", StringComparison.Ordinal))
            return WindowsPathKind.Home;
        var p = path.Replace('/', '\\');
        if (p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\\.\", StringComparison.Ordinal))
            return WindowsPathKind.Device;
        if (p.StartsWith(@"\\", StringComparison.Ordinal)) return WindowsPathKind.Network;
        if (p.Length >= 3 && char.IsAsciiLetter(p[0]) && p[1] == ':' && p[2] == '\\') return WindowsPathKind.Drive;
        return EnvironmentPath().IsMatch(p) ? WindowsPathKind.Environment : WindowsPathKind.None;
    }

    public string? Resolve(string value, bool automatic) => Resolve(value, automatic, out _);

    public string? First(PluginInput input) => Resolve(input.Files.FirstOrDefault() ?? input.Text, input.Automatic);

    // Conditions are also evaluated while rendering history actions. They must never touch a remote path.
    public PathType? Type(PluginInput input)
    {
        var path = Resolve(input.Files.FirstOrDefault() ?? input.Text, true, out var attributes);
        if (path is null || attributes is null) return null;
        return attributes.Value.HasFlag(FileAttributes.Directory) ? PathType.Folder : PathType.File;
    }

    private string? Resolve(string value, bool automatic, out FileAttributes? attributes)
    {
        attributes = null;
        var path = value;
        switch (Kind(path))
        {
            case WindowsPathKind.FileUri:
                if (!Uri.TryCreate(path, UriKind.Absolute, out var file) || !file.IsFile ||
                    file.Query.Length != 0 || file.Fragment.Length != 0 || file.UserInfo.Length != 0) return null;
                var unescaped = Uri.UnescapeDataString(file.AbsolutePath);
                path = file.Host.Length != 0 && !file.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                    ? "//" + file.Host + unescaped
                    : unescaped.Length > 2 && unescaped[0] == '/' && unescaped[2] == ':' ? unescaped[1..] : unescaped;
                break;
            case WindowsPathKind.Home:
                if (home() is not { Length: > 0 } userHome) return null;
                path = userHome.TrimEnd('\\', '/') + (path.Length == 1 ? "" : path[1..]);
                break;
            case WindowsPathKind.Environment:
                var end = path.IndexOf('%', 1);
                if (environment(path[1..end]) is not { Length: > 0 } expanded) return null;
                path = expanded.TrimEnd('\\', '/') + path[(end + 1)..];
                break;
        }

        path = path.Replace('/', '\\');
        var kind = Kind(path);
        if (kind != WindowsPathKind.Drive && (automatic || kind != WindowsPathKind.Network)) return null;

        var parts = (kind == WindowsPathKind.Drive ? path[3..] : path[2..]).TrimEnd('\\').Split('\\');
        if (kind == WindowsPathKind.Network && (parts.Length < 2 || parts[1].Equals("pipe", StringComparison.OrdinalIgnoreCase) ||
            parts[1].Equals("mailslot", StringComparison.OrdinalIgnoreCase))) return null;
        if (parts.Any(p => p.Any(c => char.IsControl(c) || c is ':' or '*' or '?' or '"' or '<' or '>' or '|') ||
                           p.EndsWith('.') || p.EndsWith(' ') || DeviceName().IsMatch(p))) return null;
        if (!automatic) return path;

        var prefix = path[..3];
        if (!probe.IsFixedDrive(prefix)) return null;
        attributes = probe.Attributes(prefix);
        foreach (var part in parts)
        {
            if (!Safe(attributes)) return null;
            if (part.Length == 0) continue;
            prefix = prefix.TrimEnd('\\') + "\\" + part;
            attributes = probe.Attributes(prefix);
        }
        return Safe(attributes) ? prefix : null;
    }

    private static bool Safe(FileAttributes? attributes) =>
        attributes is { } a && (a & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Offline)) == 0;

    [GeneratedRegex(@"\A%[^%\\/:]+%\\")]
    private static partial Regex EnvironmentPath();
    [GeneratedRegex(@"\A(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]|CONIN\$|CONOUT\$)(?:[ .]|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeviceName();

    private sealed class WindowsPathProbe : IPathProbe
    {
        public bool IsFixedDrive(string root)
        {
            if (!OperatingSystem.IsWindows()) return false;
            var target = new StringBuilder(1024);
            // Query the local DOS device table before probing the filesystem. Reject mapped and substituted drives.
            return QueryDosDevice(root[..2], target, target.Capacity) != 0 &&
                   target.ToString().StartsWith(@"\Device\HarddiskVolume", StringComparison.OrdinalIgnoreCase) &&
                   new DriveInfo(root).DriveType == DriveType.Fixed;
        }

        public FileAttributes? Attributes(string path)
        {
            try { return File.GetAttributes(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        }

        [DllImport("kernel32.dll", EntryPoint = "QueryDosDeviceW", CharSet = CharSet.Unicode)]
        private static extern uint QueryDosDevice(string deviceName, StringBuilder targetPath, int max);
    }
}
