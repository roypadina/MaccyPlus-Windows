using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace MaccyPlus.App.Platform;

public sealed record SourceApp(string FileName, string Path);
public sealed record InstalledApp(string Name, string? Path, string? AppId = null);

public sealed class SourceApps
{
    private const string AppPaths = @"Software\Microsoft\Windows\CurrentVersion\App Paths";
    private readonly ConcurrentDictionary<string, ImageSource?> icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase);

    public SourceApp? Foreground() => ForWindow(DesktopNative.GetForegroundWindow());
    public SourceApp? ClipboardOwner() => ForWindow(GetClipboardOwner());

    internal static SourceApp? ForWindow(nint window)
    {
        if (window == 0) return null;
        DesktopNative.GetWindowThreadProcessId(window, out var process);
        var path = ProcessPath(process);
        if (path is null) return null;
        if (Path.GetFileName(path).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            string? app = null;
            EnumChildWindows(window, (child, _) =>
            {
                DesktopNative.GetWindowThreadProcessId(child, out var other);
                if (other == process || other == 0 || !IsWindowVisible(child)) return true;
                var className = new StringBuilder(128);
                GetClassName(child, className, className.Capacity);
                var candidate = ProcessPath(other);
                if (candidate is null) return true;
                app ??= candidate;
                if (className.ToString() != "Windows.UI.Core.CoreWindow") return true;
                app = candidate;
                return false;
            }, 0);
            path = app ?? path;
        }
        return new(Path.GetFileName(path), path);
    }

    public ImageSource? Icon(string? path)
    {
        if (path is null || !LocalExe(path)) return null;
        return icons.GetOrAdd(path, file =>
        {
            try
            {
                using var icon = System.Drawing.Icon.ExtractAssociatedIcon(file);
                if (icon is null) return null;
                var image = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(32, 32));
                image.Freeze();
                return image;
            }
            catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException or ExternalException)
            {
                return null;
            }
        });
    }

    public string DisplayName(string exe) => names.GetOrAdd(exe, value =>
    {
        var path = LocalExe(value) ? value : FindAppPath(value) ?? Installed().FirstOrDefault(row =>
            Path.GetFileName(row.Path)?.Equals(value, StringComparison.OrdinalIgnoreCase) == true)?.Path;
        return path is null ? Path.GetFileNameWithoutExtension(value) : Description(path);
    });

    public IReadOnlyList<InstalledApp> Installed() => AppPathEntries()
        .Concat(StartMenuEntries()).Concat(PackagedEntries())
        .DistinctBy(entry => entry.Path ?? entry.AppId, StringComparer.OrdinalIgnoreCase)
        .OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

    public InstalledApp? Resolve(string app)
    {
        if (LocalExe(app)) return new(Description(app), app);
        if (app.Length == 0 || app.IndexOfAny(['\\', '/', ':', '\0']) >= 0) return null;
        if (FindAppPath(app) is { } path) return new(Description(path), path);
        return StartMenuEntries().Concat(PackagedEntries()).FirstOrDefault(entry =>
            app.Equals(entry.AppId, StringComparison.OrdinalIgnoreCase) ||
            app.Equals(Path.GetFileName(entry.Path), StringComparison.OrdinalIgnoreCase) ||
            app.Equals(entry.Name, StringComparison.OrdinalIgnoreCase));
    }

    private static string? FindAppPath(string exe)
    {
        if (exe.IndexOfAny(['\\', '/', ':', '\0']) >= 0) return null;
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exe += ".exe";
        foreach (var (hive, view) in RegistryLocations())
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var key = root.OpenSubKey($@"{AppPaths}\{exe}");
            if (key?.GetValue(null) is string path && LocalExe(path.Trim('"'))) return path.Trim('"');
        }
        return null;
    }

    private static IEnumerable<InstalledApp> AppPathEntries()
    {
        foreach (var (hive, view) in RegistryLocations())
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var paths = root.OpenSubKey(AppPaths);
            foreach (var name in paths?.GetSubKeyNames() ?? [])
            {
                using var entry = paths!.OpenSubKey(name);
                if (entry?.GetValue(null) is not string value || !LocalExe(value.Trim('"'))) continue;
                var path = value.Trim('"');
                yield return new(Description(path), path);
            }
        }
    }

    private static IEnumerable<(RegistryHive, RegistryView)> RegistryLocations()
    {
        yield return (RegistryHive.CurrentUser, RegistryView.Default);
        yield return (RegistryHive.LocalMachine, RegistryView.Registry64);
        yield return (RegistryHive.LocalMachine, RegistryView.Registry32);
    }

    private static IReadOnlyList<InstalledApp> StartMenuEntries()
    {
        List<InstalledApp> found = [];
        object? shell = null;
        try
        {
            shell = Com("WScript.Shell");
            if (shell is null) return found;
            foreach (var folder in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
            {
                var path = Environment.GetFolderPath(folder);
                if (path.Length == 0 || !IsLocalDrivePath(path) || !Directory.Exists(path)) continue;
                var links = Directory.EnumerateFiles(path, "*.lnk", new EnumerationOptions
                {
                    RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
                });
                foreach (var link in links)
                {
                    object? shortcut = null;
                    try
                    {
                        shortcut = ((dynamic)shell).CreateShortcut(link);
                        string target = ((dynamic)shortcut).TargetPath;
                        if (LocalExe(target)) found.Add(new(Path.GetFileNameWithoutExtension(link), target));
                    }
                    catch (COMException) { }
                    finally { Release(shortcut); }
                }
            }
        }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException) { }
        finally { Release(shell); }
        return found;
    }

    private static IReadOnlyList<InstalledApp> PackagedEntries()
    {
        List<InstalledApp> found = [];
        object? shell = null, folder = null, items = null;
        try
        {
            shell = Com("Shell.Application");
            if (shell is null) return found;
            folder = ((dynamic)shell).NameSpace("shell:AppsFolder");
            if (folder is null) return found;
            items = ((dynamic)folder).Items();
            int count = ((dynamic)items).Count;
            for (var i = 0; i < count; i++)
            {
                object? item = ((dynamic)items).Item(i);
                if (item is null) continue;
                try
                {
                    if (((dynamic)item).Path is string appId && ((dynamic)item).Name is string name &&
                        appId.Contains('!') && appId.IndexOfAny(['\\', '/', ':']) < 0)
                        found.Add(new(name, null, appId));
                }
                finally { Release(item); }
            }
        }
        catch (COMException) { }
        finally { Release(items); Release(folder); Release(shell); }
        return found;
    }

    private static object? Com(string name) => Type.GetTypeFromProgID(name) is { } type ? Activator.CreateInstance(type) : null;
    private static void Release(object? instance)
    {
        if (instance is not null && Marshal.IsComObject(instance)) Marshal.ReleaseComObject(instance);
    }

    private static string Description(string path)
    {
        if (IsLocalDrivePath(path))
        {
            try
            {
                if (FileVersionInfo.GetVersionInfo(path).FileDescription is { Length: > 0 } description) return description;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception) { }
        }
        return Path.GetFileNameWithoutExtension(path);
    }

    private static bool LocalExe(string? path) => path is not null && IsLocalDrivePath(path) &&
        path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path);

    private static bool IsLocalDrivePath(string path)
    {
        if (path.Length < 3 || path[1] != ':' || path[2] != '\\' || path.AsSpan(2).Contains(':')) return false;
        var root = path[..3];
        if (GetDriveType(root) is not (2 or 3 or 5 or 6)) return false;
        var device = new StringBuilder(1024);
        if (QueryDosDevice(root[..2], device, device.Capacity) == 0 ||
            device.ToString().StartsWith(@"\??", StringComparison.Ordinal))
            return false;
        try
        {
            var current = root;
            foreach (var part in Path.GetFullPath(path)[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
            }
            return true;
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return false; }
    }

    private static string? ProcessPath(uint process)
    {
        if (process == 0) return null;
        using var handle = OpenProcess(0x1000, false, process);
        if (handle.IsInvalid) return null;
        var path = new StringBuilder(32_768);
        var size = (uint)path.Capacity;
        return QueryFullProcessImageName(handle, 0, path, ref size) ? path.ToString() : null;
    }

    private delegate bool ChildWindow(nint window, nint state);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EnumChildWindows(nint window, ChildWindow callback, nint state);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int count);
    [DllImport("user32.dll")] private static extern nint GetClipboardOwner();
    [DllImport("kernel32.dll")] internal static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint process);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern uint GetDriveType(string root);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern uint QueryDosDevice(string name, StringBuilder target, int capacity);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref uint size);
}
