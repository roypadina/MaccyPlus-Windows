namespace MaccyPlus.Core;

public static class FileLaunchPolicy
{
    private static readonly HashSet<string> Programs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".scr", ".bat", ".cmd", ".ps1", ".psm1", ".psd1", ".ps1xml", ".ps2", ".psc1", ".psc2",
        ".vbs", ".vbe", ".vb", ".js", ".jse", ".mjs", ".cjs", ".wsf", ".wsh", ".wsc", ".sct", ".hta",
        ".msi", ".msix", ".msixbundle", ".msp", ".mst", ".appx", ".appxbundle", ".appinstaller", ".application", ".appref-ms",
        ".lnk", ".url", ".website", ".scf", ".reg", ".jar", ".cpl", ".pif", ".inf", ".ins", ".isp", ".msc",
        ".dll", ".ocx", ".sys", ".vxd", ".xll", ".chm", ".diagcab", ".gadget", ".hlp", ".settingcontent-ms", ".library-ms",
        ".search-ms", ".searchconnector-ms", ".ade", ".adp", ".bas", ".fxp", ".mdb", ".mde", ".mdt", ".mdw",
        ".mdz", ".prf", ".shb", ".shs", ".py", ".pyw", ".rb", ".pl", ".psgi", ".php", ".sh", ".bash", ".zsh",
        ".ksh", ".csh", ".tcl", ".lua", ".au3", ".ahk", ".msh", ".msh1", ".msh2", ".mshxml", ".msh1xml",
        ".msh2xml", ".job", ".workflow", ".terminal",
    };

    public static bool RevealOnly(string path, string? pathExt)
    {
        // Win32 strips trailing dots and spaces. A colon in the final component can name an alternate stream.
        var name = path.AsSpan((Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/')) + 1)..).TrimEnd(" .");
        if (name.Contains(':')) return true;
        var dot = name.LastIndexOf('.');
        if (dot < 0) return false;
        var extension = name[dot..].ToString();
        return Programs.Contains(extension) || (pathExt?.Split(';', StringSplitOptions.TrimEntries)
            .Any(entry => entry.Equals(extension, StringComparison.OrdinalIgnoreCase)) ?? false);
    }
}
