using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace MaccyPlus.App;

internal static class PluginAppContainer
{
    private const string ProfilePrefix = "MaccyPlus.Plugin.";
    private const string Catalog = @"Software\MaccyPlus\PluginAppContainers";
    // HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS)
    private const int AlreadyExists = unchecked((int)0x800700B7);
    private static readonly object Gate = new();

    internal static string Name(string id, string source)
    {
        var key = id + "\0" + source;
        return ProfilePrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));
    }

    internal static ProfileSid Open(string name)
    {
        lock (Gate)
        {
            // Record the name so app cleanup can recover interrupted launches.
            try
            {
                using var catalog = Registry.CurrentUser.CreateSubKey(Catalog);
                if (!Equals(catalog.GetValue(name), name)) catalog.SetValue(name, name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                throw new IOException("Couldn't record the plugin's AppContainer profile.");
            }
            var result = CreateAppContainerProfile(name, "MaccyPlus Plugin", "Isolated MaccyPlus plugin worker",
                IntPtr.Zero, 0, out var sid);
            var operation = nameof(CreateAppContainerProfile);
            if (result == AlreadyExists)
            {
                sid.Dispose();
                result = DeriveAppContainerSidFromAppContainerName(name, out sid);
                operation = nameof(DeriveAppContainerSidFromAppContainerName);
            }
            if (result >= 0 && !sid.IsInvalid) return sid;
            sid.Dispose();
            Check(result, operation);
            throw new IOException($"{operation} didn't return an AppContainer SID.");
        }
    }

    internal static void Remove(string name)
    {
        lock (Gate)
        {
            using var catalog = Registry.CurrentUser.OpenSubKey(Catalog, writable: true);
            if (catalog?.GetValue(name) is not null) Delete(name, catalog);
        }
    }

    /// <summary>Before uninstalling. Goes through all of them; the first failure is told at the end.</summary>
    internal static void RemoveAll()
    {
        lock (Gate)
        {
            Exception? failure = null;
            using (var catalog = Registry.CurrentUser.OpenSubKey(Catalog, writable: true))
                foreach (var name in catalog?.GetValueNames().Where(n => n.StartsWith(ProfilePrefix, StringComparison.Ordinal)) ?? [])
                    try { Delete(name, catalog); }
                    catch (Exception e) when (e is IOException or Win32Exception) { failure ??= e; }
            if (failure is not null) throw failure;
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\MaccyPlus", throwOnMissingSubKey: false);
        }
    }

    private static void Delete(string name, RegistryKey? catalog)
    {
        Check(DeleteAppContainerProfile(name), nameof(DeleteAppContainerProfile));
        catalog?.DeleteValue(name, throwOnMissingValue: false);
    }

    private static void Check(int result, string operation)
    {
        if (result >= 0) return;
        if ((result & 0x7FFF0000) == 0x00070000)
        {
            var error = result & 0xFFFF;
            throw new Win32Exception(error, $"{operation} failed (Windows error {error}).");
        }
        throw new IOException($"{operation} failed (HRESULT 0x{result:X8}).");
    }

    internal sealed class ProfileSid() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
    {
        protected override bool ReleaseHandle() => FreeSid(handle) == IntPtr.Zero;
    }

    [DllImport("userenv.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int CreateAppContainerProfile(string name, string displayName, string description,
        IntPtr capabilities, uint capabilityCount, out ProfileSid sid);

    [DllImport("userenv.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int DeriveAppContainerSidFromAppContainerName(string name, out ProfileSid sid);

    [DllImport("userenv.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int DeleteAppContainerProfile(string name);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern IntPtr FreeSid(IntPtr sid);
}
