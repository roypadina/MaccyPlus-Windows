using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MaccyPlus.Core;

public static partial class BuiltinProviders
{
    public const string GoogleSearch = "https://www.google.com/search?q={query}";
    public const string RunShortcutId = "builtin.runShortcut";
    public const string RunCommandId = "builtin.runCommand";
    public const string OpenInAppId = "builtin.openInApp";
    public const string NtfyId = "builtin.ntfy";

    public static IReadOnlyList<ProviderDescriptor> Descriptors =>
    [
        Kind, RegexMatch, Contains, SourceApp, PathType, OpenUrl, OpenInApp, WebSearch, Reveal, OpenFile, RunShortcut, RunCommand, Ntfy,
    ];

    public static bool ShowInPicker(ProviderDescriptor descriptor) => descriptor.Id != RunShortcutId;

    public static void Register(ProviderRegistry registry, IShell shell, PathPolicy paths, NtfyProvider ntfy,
        CommandApprovals approvals, Func<IReadOnlyList<string>>? terminals = null)
    {
        registry.Add(new Condition(Kind, (input, args) =>
            input.Kinds.Any(kind => ValueClassifier.Key(kind) == (RuleJson.Text(args, "kind") ?? "url"))));
        registry.Add(new Condition(RegexMatch, (input, args) => MatchesRegex(input.Text, RuleJson.Text(args, "pattern"))));
        registry.Add(new Condition(Contains, (input, args) => RuleJson.Text(args, "needle") is { Length: > 0 } needle &&
            input.Text.Contains(needle, StringComparison.CurrentCultureIgnoreCase)));
        registry.Add(new Condition(SourceApp, (input, args) =>
            TerminalApps.SourceMatches(input.SourceApp, RuleJson.Text(args, "bundleID"), terminals?.Invoke() ?? TerminalApps.Defaults)));
        registry.Add(new Condition(PathType, (input, args) => RuleJson.Text(args, "type") switch
        {
            "file" => paths.Type(input) == global::MaccyPlus.Core.PathType.File,
            "folder" => paths.Type(input) == global::MaccyPlus.Core.PathType.Folder,
            _ => false,
        }));
        registry.Add(new Effect(OpenUrl, (input, _) => shell.OpenUrl(CheckedUrl(AsUrl(input.Text), input.Automatic))));
        registry.Add(new OpenInAppProvider(approvals, shell, paths));
        registry.Add(new Effect(WebSearch, (input, args) =>
        {
            if (input.Text.Length == 0) throw new ActionException("There is no text to search for");
            var template = RuleJson.Text(args, "template") ?? GoogleSearch;
            shell.OpenUrl(CheckedUrl(BuildSearchUrl(template, input.Text), input.Automatic));
        }));
        registry.Add(new Effect(Reveal, (input, _) => shell.Reveal(paths.First(input) ?? throw UnsafePath())));
        registry.Add(new Effect(OpenFile, (input, _) => shell.OpenFile(paths.First(input) ?? throw UnsafePath())));
        registry.Add(new Effect(RunShortcut, (_, _) => throw new ActionException("Apple Shortcuts is unavailable on Windows")));
        registry.Add(new RunCommandProvider(approvals));
        registry.Add(ntfy);
    }

    public static Uri? BuildSearchUrl(string template, string query)
    {
        var queryStart = template.IndexOf('?');
        var fragmentStart = template.IndexOf('#');
        return Uri.TryCreate(Placeholder().Replace(template, match =>
        {
            var inQuery = queryStart >= 0 && match.Index > queryStart && (fragmentStart < 0 || match.Index < fragmentStart);
            // Foundation's urlQueryAllowed leaves & and + bare. In the query they would split a parameter or become a space.
            return Encode(query, inQuery ? ":@/?!$'()*,;=" : ":@/?!$&'()*+,;=");
        }), UriKind.Absolute, out var url) ? url : null;
    }

    internal static string Encode(string value, string allowed)
    {
        var result = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(value))
        {
            var c = (char)b;
            if (char.IsAsciiLetterOrDigit(c) || "-._~".Contains(c) || allowed.Contains(c)) result.Append(c);
            else result.Append('%').Append(b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
        }
        return result.ToString();
    }

    private static Uri? AsUrl(string value)
    {
        var text = value.Trim();
        if (text.Length == 0 || text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == '\\')) return null;
        if (ValueClassifier.IsEmail(text)) text = "mailto:" + text;
        else if (!text.Contains("://", StringComparison.Ordinal) &&
                 (ValueClassifier.IsUrl(text) || !Uri.TryCreate(text, UriKind.Absolute, out _))) text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var url) ? url : null;
    }

    private static Uri CheckedUrl(Uri? url, bool automatic)
    {
        if (url is null) throw new ActionException("The copied value is not a valid link");
        if (automatic && url.Scheme is not ("http" or "https" or "mailto"))
            throw new ActionException("Automatic actions can only open HTTP, HTTPS or email links");
        return url;
    }

    private static bool MatchesRegex(string text, string? pattern)
    {
        if (string.IsNullOrEmpty(pattern)) return false;
        try { return Regex.IsMatch(text, pattern, RegexOptions.None, TimeSpan.FromMilliseconds(250)); }
        catch (Exception e) when (e is ArgumentException or RegexMatchTimeoutException) { return false; }
    }

    private static ActionException UnsafePath() => new("This action needs an accessible file or folder path");

    [GeneratedRegex(@"\{query\}")]
    private static partial Regex Placeholder();

    private sealed class Condition(ProviderDescriptor descriptor, Func<PluginInput, JsonObject, bool> evaluate) : IConditionProvider
    {
        public ProviderDescriptor Descriptor => descriptor;
        public ValueTask<bool> Evaluate(PluginInput input, JsonObject parameters, CancellationToken stop = default) =>
            new(evaluate(input, parameters));
    }

    private sealed class Effect(ProviderDescriptor descriptor, Action<PluginInput, JsonObject> run) : IActionProvider
    {
        public ProviderDescriptor Descriptor => descriptor;
        public Task<ActionOutcome> Run(PluginInput input, JsonObject parameters, CancellationToken stop = default)
        {
            stop.ThrowIfCancellationRequested();
            run(input, parameters);
            return Task.FromResult<ActionOutcome>(new ActionOutcome.SideEffect());
        }
    }

    public static string? ResolveApp(IShell shell, string? app)
    {
        if (string.IsNullOrWhiteSpace(app)) return null;
        return shell.ResolveApp(TerminalApps.ProgramName(app));
    }

    internal sealed class OpenInAppProvider(CommandApprovals approvals, IShell shell, PathPolicy paths) : IActionProvider
    {
        public ProviderDescriptor Descriptor => OpenInApp;

        public Task<ActionOutcome> Run(PluginInput input, JsonObject parameters, CancellationToken stop = default) =>
            Run(null, input, parameters, stop);

        public Task<ActionOutcome> Run(Guid? id, PluginInput input, JsonObject parameters, CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            var app = RuleJson.Text(parameters, "bundleID");
            if (string.IsNullOrWhiteSpace(app)) throw new ActionException("Choose an application in Settings");

            if (input.Files.Count > 0)
            {
                var files = input.Files.Select(file => paths.Resolve(file, input.Automatic) ?? throw UnsafePath()).ToArray();
                foreach (var file in files) Open(file);
            }
            else if (PathPolicy.Kind(input.Text) != WindowsPathKind.None)
                Open(paths.First(input) ?? throw UnsafePath());
            else
                Open(CheckedUrl(AsUrl(input.Text), input.Automatic).AbsoluteUri);
            return Task.FromResult<ActionOutcome>(new ActionOutcome.SideEffect());

            void Open(string value)
            {
                stop.ThrowIfCancellationRequested();
                if (!input.Automatic)
                {
                    shell.OpenInApp(value, TerminalApps.ProgramName(app));
                    return;
                }

                var program = TerminalApps.ProgramName(app);
                if (program.IndexOfAny(['\\', '/', ':', '%', '~']) >= 0)
                    program = paths.Resolve(program, true) ?? throw UnsafePath();
                if (id is null || shell.ResolveApp(program) is not { } target || !approvals.IsAppApproved(id.Value, target))
                    throw new ActionException("Look at this rule in Settings first");
                stop.ThrowIfCancellationRequested();
                shell.OpenResolvedApp(value, target);
            }
        }
    }

    internal sealed class RunCommandProvider(CommandApprovals approvals) : IActionProvider
    {
        public ProviderDescriptor Descriptor => RunCommand;
        public Task<ActionOutcome> Run(PluginInput input, JsonObject parameters, CancellationToken stop = default) =>
            Task.FromException<ActionOutcome>(ApprovalRequired());

        public async Task<ActionOutcome> Run(Guid id, PluginInput input, JsonObject parameters, IShell shell, CancellationToken stop)
        {
            var script = RuleJson.Text(parameters, "script");
            if (string.IsNullOrWhiteSpace(script) || !approvals.IsApproved(id, script)) throw ApprovalRequired();
            await shell.RunCommand(script, input.Text, stop);
            return new ActionOutcome.SideEffect();
        }

        private static ActionException ApprovalRequired() => new("Look at this command in Settings first");
    }
}
