namespace MaccyPlus.Core;

public static partial class BuiltinProviders
{
    private static ProviderDescriptor Kind { get; } = Describe(
        "builtin.kind", "Value kind", ProviderKind.Condition,
        "Matches when the copied item is a specific type — URL, email, phone number, file path, color, image, or text.",
        "Choose a kind from the picker. The rule matches when the clipboard item belongs to that kind. One item can be several kinds at once — a web address is both a URL and text, so it matches either.",
        new ParamSpec("kind", "Kind", ParamKind.ValueKind, "url"));

    private static ProviderDescriptor RegexMatch { get; } = Describe(
        "builtin.regex", "Regex match", ProviderKind.Condition,
        "Matches when the copied text matches a regular expression pattern you provide.",
        "Enter a regular expression in the Pattern field. The rule matches when the clipboard text fits the pattern anywhere in the text. Use ^ at the start and $ at the end of your pattern to require the whole text to match. An empty or invalid pattern never matches.",
        new ParamSpec("pattern", "Pattern", ParamKind.Text, "^https?://"));

    private static ProviderDescriptor Contains { get; } = Describe(
        "builtin.contains", "Contains text", ProviderKind.Condition,
        "Matches when the copied text contains the words you type — uppercase/lowercase doesn't matter.",
        "Type any text in the Text field; the rule matches whenever the clipboard contains it, ignoring uppercase and lowercase differences. Leave it empty and it never matches.",
        new ParamSpec("needle", "Text", ParamKind.Text, "search term"));

    private static ProviderDescriptor SourceApp { get; } = Describe(
        "builtin.sourceApp", "Source application", ProviderKind.Condition,
        "Matches when the text was copied from a specific app on your PC.",
        "Pick the app from the Application field (or type its file name). The rule matches only when you copied the text while that app was in the foreground. If no app is selected, the rule never matches.",
        new ParamSpec("bundleID", "Program", ParamKind.BundleId, "msedge.exe"));

    private static ProviderDescriptor PathType { get; } = Describe(
        "builtin.pathType", "Path type", ProviderKind.Condition,
        "Matches when the copied local path is a file, or when it is a folder.",
        "Pick File or Folder. The path is looked up on disk, so a path that does not exist matches neither. Pair it with the file path kind condition to split one rule into a file rule and a folder rule — for example open files in their app, but open folders in Explorer.",
        new ParamSpec("type", "Path type", ParamKind.PathType, "file"));

    private static ProviderDescriptor OpenUrl { get; } = Describe(
        "builtin.openURL", "Open as URL", ProviderKind.Action,
        "Opens the copied text as a link. Web addresses open in your browser; email addresses open in your mail app.",
        "No setup needed. If the copied text already looks like a link it opens as-is. Text that looks like an email address opens your mail app. Anything else is treated as a web address. Fails if the text cannot be turned into a valid link.");

    private static ProviderDescriptor OpenInApp { get; } = Describe(
        "builtin.openInApp", "Open in app", ProviderKind.Action,
        "Opens the copied text or file in a specific program you choose. Works with links and file paths.",
        "Pick the program from the Application field. When the rule fires, the copied content is sent directly to that app — file paths open as files, links open as links. Fails if the chosen app is not installed on your PC.",
        new ParamSpec("bundleID", "Application", ParamKind.BundleId, "msedge.exe"));

    private static ProviderDescriptor WebSearch { get; } = Describe(
        "builtin.webSearch", "Web search", ProviderKind.Action,
        "Searches the web for the copied text. Uses Google by default; swap in any search engine URL.",
        "The copied text is inserted into the Search URL at the {query} placeholder and the result opens in your browser. The default is a Google search. To use a different search engine, replace the URL with that engine's search URL and put {query} where the search terms go. Fails if the clipboard is empty.",
        new ParamSpec("template", "Search URL", ParamKind.Text, GoogleSearch));

    private static ProviderDescriptor Reveal { get; } = Describe(
        "builtin.revealInFinder", "Reveal in Explorer", ProviderKind.Action,
        "Shows the copied local path in Explorer. Folders open; files are selected inside their folder.",
        "No setup needed. Works with copied files and with plain-text paths such as C:\\Users\\sam\\Documents or ~\\Downloads\\report.pdf. A folder path opens that folder in Explorer; a file path opens the containing folder with the file selected. Fails if the text is not a local path.");

    private static ProviderDescriptor OpenFile { get; } = Describe(
        "builtin.openFile", "Open file", ProviderKind.Action,
        "Opens the copied local path with its default app. Folder paths open in Explorer.",
        "No setup needed. Works with copied files and with plain-text paths such as C:\\Reports\\report.txt or ~\\Downloads\\report.pdf. The file opens in whichever app Windows normally uses for it; a folder path opens that folder in Explorer. Fails if the text is not a local path. Programs and scripts are revealed in Explorer.");

    private static ProviderDescriptor RunShortcut { get; } = Describe(
        "builtin.runShortcut", "Run Shortcut", ProviderKind.Action,
        "Runs one of your Shortcuts (from the Shortcuts app), passing the copied text to it.",
        "Apple Shortcuts is unavailable on Windows.",
        new ParamSpec("shortcutName", "Shortcut name", ParamKind.Text, "My Shortcut"));

    internal static ProviderDescriptor Ntfy { get; } = Describe(
        "builtin.ntfy", "Send to ntfy", ProviderKind.Action,
        "Sends the copied text, file or image to an ntfy topic, on ntfy.sh or your own server.",
        "Fill in the topic. Leave the server empty for ntfy.sh, or enter your own server's address. Title and tags are optional; tags are comma-separated, and emoji names such as warning or tada show as emoji. For a protected topic enter a username and password, or leave the username empty and put an access token (tk_…) in the password field. The password is protected on your PC. Copied files and images arrive as attachments, one message each; ntfy.sh accepts files up to 15 MB.",
        new ParamSpec("server", "Server", ParamKind.Text, "Server (empty = https://ntfy.sh)"),
        new ParamSpec("topic", "Topic", ParamKind.Text, "Topic"),
        new ParamSpec("title", "Title", ParamKind.Text, "Title (optional)"),
        new ParamSpec("tags", "Tags", ParamKind.Text, "Tags, comma-separated (optional)"),
        new ParamSpec("username", "Username", ParamKind.Text, "Username (optional)"),
        new ParamSpec("password", "Password", ParamKind.Secret, "Password or token (optional)"));

    private static ProviderDescriptor RunCommand { get; } = Describe(
        RunCommandId, "Run command", ProviderKind.Action,
        "Runs a PowerShell command, passing the copied text to it on standard input.",
        "Write your PowerShell script in the Command field. Save it in Settings to approve it on your PC.",
        new ParamSpec("script", "Command", ParamKind.Command));

    private static ProviderDescriptor Describe(string id, string name, ProviderKind kind, string description, string help,
        params ParamSpec[] parameters) => new(id, name, description, help, kind, ProviderEngine.Native,
            Array.AsReadOnly(parameters), [], new(SourceKind.Builtin));
}
