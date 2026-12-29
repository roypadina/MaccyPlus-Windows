using System.Diagnostics;
using System.Runtime.InteropServices;
using MaccyPlus.Core;

namespace MaccyPlus.App.Platform;

public sealed class ShellActions : IShell
{
    private readonly SourceApps apps;

    public ShellActions(SourceApps? apps = null) => this.apps = apps ?? new();

    public void OpenUrl(Uri url)
    {
        if (!url.IsAbsoluteUri || url.IsFile) throw new ArgumentException("A URL is required.", nameof(url));
        Launch(new(url.AbsoluteUri) { UseShellExecute = true });
    }

    public string? ResolveApp(string app)
    {
        var target = apps.Resolve(app);
        return target?.Path is { } path ? Path.GetFullPath(path) : target?.AppId;
    }

    public void OpenInApp(string fileOrUrl, string app) =>
        Open(fileOrUrl, () => ResolveApp(app) ?? throw new InvalidOperationException("The selected app was not found."));

    public void OpenResolvedApp(string fileOrUrl, string app) => Open(fileOrUrl, () => app);

    private void Open(string fileOrUrl, Func<string> app)
    {
        var file = Path.IsPathFullyQualified(fileOrUrl);
        if (!file && Uri.TryCreate(fileOrUrl, UriKind.Absolute, out var uri) && uri.IsFile)
        {
            fileOrUrl = uri.LocalPath;
            file = true;
        }
        if (file)
        {
            if (FileLaunchPolicy.RevealOnly(fileOrUrl, Environment.GetEnvironmentVariable("PATHEXT")))
            {
                Reveal(fileOrUrl);
                return;
            }
        }
        else if (!Uri.TryCreate(fileOrUrl, UriKind.Absolute, out _))
        {
            throw new ArgumentException("A full path or URL is required.", nameof(fileOrUrl));
        }

        var target = app();
        if (Path.IsPathFullyQualified(target))
        {
            var start = new ProcessStartInfo(target) { UseShellExecute = false };
            start.ArgumentList.Add(fileOrUrl);
            Launch(start);
        }
        else
        {
            ActivatePackaged(target, fileOrUrl, file);
        }
    }

    public void Reveal(string path)
    {
        RequirePath(path);
        if (Directory.Exists(path))
        {
            Launch(new(path) { UseShellExecute = true, Verb = "explore" });
            return;
        }
        Marshal.ThrowExceptionForHR(SHParseDisplayName(path, 0, out var item, 0, out _));
        try { Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(item, 0, 0, 0)); }
        finally { Marshal.FreeCoTaskMem(item); }
    }

    public void OpenFile(string path)
    {
        RequirePath(path);
        if (FileLaunchPolicy.RevealOnly(path, Environment.GetEnvironmentVariable("PATHEXT"))) Reveal(path);
        else Launch(new(path) { UseShellExecute = true });
    }

    public Task RunCommand(string script, string text, CancellationToken stop) => PowerShellCommand.Run(script, text, stop);

    private static void RequirePath(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("A full path is required.", nameof(path));
    }

    private static void Launch(ProcessStartInfo info)
    {
        using var process = Process.Start(info);
    }

    private static void ActivatePackaged(string appId, string itemName, bool file)
    {
        var itemId = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"); // IShellItem
        var arrayId = new Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"); // IShellItemArray
        Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(itemName, 0, in itemId, out var item));
        try
        {
            Marshal.ThrowExceptionForHR(SHCreateShellItemArrayFromShellItem(item, in arrayId, out var array));
            try
            {
                var manager = (ActivationManager)Activator.CreateInstance(
                    Type.GetTypeFromCLSID(new("45BA127D-10A8-46EA-8AB7-56EA9078943C"), throwOnError: true)!)!;
                try
                {
                    var result = file ? manager.ActivateForFile(appId, array, "open", out _) :
                        manager.ActivateForProtocol(appId, array, out _);
                    Marshal.ThrowExceptionForHR(result);
                }
                finally { Marshal.ReleaseComObject(manager); }
            }
            finally { Marshal.Release(array); }
        }
        finally { Marshal.Release(item); }
    }

    [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ActivationManager
    {
        [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string id,
            [MarshalAs(UnmanagedType.LPWStr)] string? arguments, uint options, out uint process);
        [PreserveSig] int ActivateForFile([MarshalAs(UnmanagedType.LPWStr)] string id, nint items,
            [MarshalAs(UnmanagedType.LPWStr)] string verb, out uint process);
        [PreserveSig] int ActivateForProtocol([MarshalAs(UnmanagedType.LPWStr)] string id, nint items, out uint process);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string name, nint bind, out nint pidl, uint mask, out uint attributes);
    [DllImport("shell32.dll")] private static extern int SHOpenFolderAndSelectItems(nint folder, uint count, nint items, uint flags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string name, nint bind, in Guid iid, out nint item);
    [DllImport("shell32.dll")] private static extern int SHCreateShellItemArrayFromShellItem(nint item, in Guid iid, out nint array);
}
