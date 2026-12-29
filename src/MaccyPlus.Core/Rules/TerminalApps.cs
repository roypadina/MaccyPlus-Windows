namespace MaccyPlus.Core;

public static class TerminalApps
{
    public static IReadOnlyList<string> Defaults { get; } = Array.AsReadOnly(new[]
    {
        "WindowsTerminal.exe", "OpenConsole.exe", "conhost.exe", "cmd.exe", "powershell.exe", "pwsh.exe",
        "warp.exe", "kitty.exe", "alacritty.exe", "wezterm-gui.exe", "ghostty.exe", "Code.exe",
    });

    private static readonly HashSet<string> MacTerminals = new(StringComparer.OrdinalIgnoreCase)
    {
        "com.apple.Terminal", "com.googlecode.iterm2", "dev.warp.Warp-Stable", "net.kovidgoyal.kitty",
        "org.alacritty", "com.github.wez.wezterm", "com.mitchellh.ghostty",
    };

    private static readonly Dictionary<string, string> Programs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["com.microsoft.VSCode"] = "Code.exe",
        ["com.microsoft.VSCodeInsiders"] = "Code - Insiders.exe",
        ["com.google.Chrome"] = "chrome.exe",
        ["com.microsoft.edgemac"] = "msedge.exe",
        ["org.mozilla.firefox"] = "firefox.exe",
        ["com.apple.finder"] = "explorer.exe",
        ["com.apple.Terminal"] = "WindowsTerminal.exe",
        ["dev.warp.Warp-Stable"] = "warp.exe",
        ["net.kovidgoyal.kitty"] = "kitty.exe",
        ["org.alacritty"] = "alacritty.exe",
        ["com.github.wez.wezterm"] = "wezterm-gui.exe",
        ["com.mitchellh.ghostty"] = "ghostty.exe",
        ["com.tinyspeck.slackmacgap"] = "slack.exe",
        ["com.microsoft.Word"] = "WINWORD.EXE",
        ["com.microsoft.Excel"] = "EXCEL.EXE",
        ["com.microsoft.Powerpoint"] = "POWERPNT.EXE",
        ["com.microsoft.Outlook"] = "OUTLOOK.EXE",
    };

    public static string ProgramName(string id) => Programs.GetValueOrDefault(id, id);

    public static bool SourceMatches(string? app, string? configured, IReadOnlyList<string> terminals)
    {
        if (string.IsNullOrEmpty(app) || string.IsNullOrWhiteSpace(configured)) return false;
        var name = FileName(app);
        return MacTerminals.Contains(configured)
            ? terminals.Any(t => name.Equals(FileName(ProgramName(t)), StringComparison.OrdinalIgnoreCase))
            : name.Equals(FileName(ProgramName(configured)), StringComparison.OrdinalIgnoreCase);
    }

    private static string FileName(string path) => path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
}
