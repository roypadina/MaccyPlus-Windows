using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MaccyPlus.Core;

public sealed class ActionEngine(
    RuleStore store, ProviderRegistry registry, IShell shell, INotices notices, ILog log, TimeProvider time,
    Func<Task<CurrentCopy>> takeIn, Func<string, bool, uint, Task<bool>> putText,
    Func<IReadOnlyList<ClipContent>, string> plainText, Action? refreshPlugins = null)
{
    public sealed record ResolvedAction(ActionConfig Config, ProviderDescriptor Descriptor);

    private static readonly TimeSpan EchoWindow = TimeSpan.FromMinutes(10);
    private readonly object echoGate = new();
    private readonly Dictionary<string, Echo> echoes = [];
    private uint? lastAutomaticSequence;

    /// <summary>Increments ruleActions or ruleActionFailed by one.</summary>
    public event Action<string>? Usage;
    /// <summary>Nothing was done: the user hears a beep.</summary>
    public event Action? Refused;

    public PluginInput Input(Clip clip, bool automatic = false, bool fromNtfyClient = false)
    {
        var files = clip.Content(ClipFormat.Files);
        var fileNames = files is null ? [] : JsonSerializer.Deserialize<string[]>(files.Data() ?? [])
            ?? throw new ActionException("The copied files could not be read");
        var image = clip.Content(ClipFormat.Image);
        var png = new Lazy<byte[]?>(() => image?.Data());
        var text = (fileNames.Length > 0 ? string.Join('\n', fileNames) : plainText(clip.Contents)).Trim();
        return new(text, ValueClassifier.Kinds(text, fileNames, image is not null), clip.SourceApp, fileNames,
            () => png.Value, automatic, fromNtfyClient);
    }

    public async Task<IReadOnlyList<ActionRule>> Matching(Clip clip, CancellationToken stop = default)
    {
        try
        {
            refreshPlugins?.Invoke();
            return await Matching(Input(clip), store.ReadForRun().Rules, stop);
        }
        catch (Exception e) { log.Error($"Could not evaluate rules ({e.GetType().Name})."); return []; }
    }

    private async Task<IReadOnlyList<ActionRule>> Matching(PluginInput input, IReadOnlyList<ActionRule> rules, CancellationToken stop)
    {
        var matches = new List<ActionRule>();
        foreach (var rule in rules)
        {
            if (!rule.Enabled || rule.Conditions.Count == 0) continue;
            var wantsAll = rule.MatchMode == MatchMode.All;
            var matched = wantsAll;
            foreach (var condition in rule.Conditions)
            {
                stop.ThrowIfCancellationRequested();
                var yes = await Matches(condition, input, stop);
                if (yes == wantsAll) continue;
                matched = yes;
                break;
            }
            if (matched) matches.Add(rule);
        }
        return matches;
    }

    private async ValueTask<bool> Matches(RuleCondition condition, PluginInput input, CancellationToken stop)
    {
        try
        {
            return registry.Condition(condition.Provider) is { } provider && await provider.Evaluate(input, condition.Params, stop);
        }
        catch (Exception e)
        {
            log.Error($"Could not evaluate a rule condition ({e.GetType().Name}).");
            return false;
        }
    }

    public async Task<IReadOnlyList<ResolvedAction>> Resolve(Clip clip, CancellationToken stop = default)
    {
        var matches = await Matching(clip, stop);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<ResolvedAction>();
        foreach (var config in matches.SelectMany(rule => rule.Actions))
            if (registry.Action(config.Provider)?.Descriptor is { } descriptor && BuiltinProviders.ShowInPicker(descriptor) &&
                seen.Add(config.Provider))
                result.Add(new(config, descriptor));
        return result;
    }

    public async Task Run(ActionConfig config, CancellationToken stop = default)
    {
        try { await Run(config, await takeIn(), stop); }
        catch (Exception e) { Fail(e); }
    }

    public async Task Run(ActionConfig config, Clip clip, uint sequence, CancellationToken stop = default)
    {
        try { await Execute(config, Input(clip), sequence, clip.KeepLocal, stop); }
        catch (Exception e) { Fail(e); }
    }

    public async Task Run(ActionConfig config, CurrentCopy copy, CancellationToken stop = default)
    {
        try
        {
            if (TryClip(copy) is { } clip) await Execute(config, Input(clip), copy.Sequence, copy.KeepLocal, stop);
        }
        catch (Exception e) { Fail(e); }
    }

    public Task RunDefaultForCurrent(CancellationToken stop = default) => RunForCurrent(null, stop);

    public Task RunActionForCurrent(Guid actionId, CancellationToken stop = default) => RunForCurrent(actionId, stop);

    private async Task RunForCurrent(Guid? actionId, CancellationToken stop)
    {
        try
        {
            var current = await takeIn();
            if (TryClip(current) is not { } clip) return;
            var input = Input(clip);
            refreshPlugins?.Invoke();
            var snapshot = store.ReadForRun();
            if (snapshot.Problem is { } problem) throw new ActionException(problem);
            var providers = registry.Revision;
            var action = actionId is { } id
                ? snapshot.Rules.SelectMany(rule => rule.Actions).FirstOrDefault(config => config.Id == id)
                : (await Matching(input, snapshot.Rules, stop)).FirstOrDefault()?.Actions.FirstOrDefault();
            if (action is null) throw new ActionException("No action is available for the last copy");
            await Execute(action, input, current.Sequence, current.KeepLocal, stop, snapshot, providers);
        }
        catch (Exception e) { Fail(e); }
    }

    public async Task NewCopy(CurrentCopy copy, CancellationToken stop = default)
    {
        if (copy.State != CopyState.Taken || copy.Contents is not { Count: > 0 } || copy.Own != OwnWrite.None) return;
        lock (echoGate)
        {
            if (lastAutomaticSequence == copy.Sequence) return;
            lastAutomaticSequence = copy.Sequence;
        }
        try
        {
            var owner = copy.OwnerApp ?? "";
            var fromNtfy = owner[(owner.LastIndexOfAny(['/', '\\']) + 1)..].Equals("NtfyBar.exe", StringComparison.OrdinalIgnoreCase);
            if (copy.KeepLocal && !fromNtfy) return;
            var input = Input(AsClip(copy), automatic: true, fromNtfyClient: fromNtfy);
            if (fromNtfy && input.Files.Count == 0 && EchoKey(input) is { } received)
                Observe(received);
            if (copy.KeepLocal) return;

            refreshPlugins?.Invoke();
            var snapshot = store.ReadForRun();
            var providers = registry.Revision;
            var matched = await Matching(input, snapshot.Rules, stop);
            var action = matched.Where(rule => rule.AutoRunDefault).Select(rule => rule.Actions.FirstOrDefault())
                .FirstOrDefault(config => config is not null);
            if (action is null) return;
            if (action.Provider == BuiltinProviders.NtfyId &&
                (fromNtfy || copy.Contents.Any(content => content.Format == ClipFormat.Files))) return;
            await Execute(action, input, copy.Sequence, copy.KeepLocal, stop, snapshot, providers);
        }
        catch (Exception e) { Fail(e); }
    }

    private Clip? TryClip(CurrentCopy copy)
    {
        if (copy.State == CopyState.Taken && copy.Contents is { Count: > 0 }) return AsClip(copy);
        var reason = copy.State switch
        {
            CopyState.Ignored => "The last copy was marked private or is ignored, so nothing was done",
            CopyState.Unreadable => "Another program is using the clipboard, so nothing was done",
            _ => "There is nothing on the clipboard to use",
        };
        Refused?.Invoke();
        notices.Beep();
        notices.Show(reason);
        return null;
    }

    private static Clip AsClip(CurrentCopy copy) => new()
    {
        Id = copy.ClipId ?? Guid.NewGuid(), Contents = copy.Contents ?? [], SourceApp = copy.SourceApp, KeepLocal = copy.KeepLocal,
    };

    private async Task<bool> Execute(ActionConfig config, PluginInput input, uint sequence, bool keepLocal, CancellationToken stop,
        RuleStore.RuleSnapshot? expected = null, object? expectedProviders = null)
    {
        IActionProvider? provider = null;
        string? sendKey = null;
        var sent = false;
        try
        {
            stop.ThrowIfCancellationRequested();
            if (config.Provider == BuiltinProviders.NtfyId && input.Files.Count == 0 && EchoKey(input) is { } key)
            {
                if (!Begin(key, input.Automatic)) return false;
                sendKey = key;
            }
            refreshPlugins?.Invoke();
            Task<ActionOutcome> Start()
            {
                if (!registry.TryGetAction(config.Provider, expectedProviders, out provider))
                    return Task.FromResult<ActionOutcome>(new ActionOutcome.Nothing());
                return provider switch
                {
                    BuiltinProviders.RunCommandProvider command => command.Run(config.Id, input, config.Params, shell, stop),
                    BuiltinProviders.OpenInAppProvider app => app.Run(config.Id, input, config.Params, stop),
                    null => throw new ActionException("This rule action is unavailable"),
                    _ => provider.Run(input, config.Params, stop),
                };
            }
            if (expected is null && store.ReadForRun().Problem is { } problem) throw new ActionException(problem);
            var running = expected is null ? Start() : store.StartIfCurrent(expected, Start);
            if (running is null) return false;
            var result = await running;
            if (result is ActionOutcome.Nothing) return false;
            if (result is ActionOutcome.Replace replace && !await putText(replace.Text, keepLocal, sequence)) return false;
            sent = true;
            Count("ruleActions");
            return true;
        }
        catch (Exception e)
        {
            Fail(e, provider is NtfyProvider && e is ActionException, count: true);
            return false;
        }
        finally
        {
            if (sendKey is not null) Complete(sendKey, sent);
        }
    }

    private void Fail(Exception failure, bool alreadyNotified = false, bool count = false)
    {
        log.Error($"Could not run a rule action ({failure.GetType().Name}).");
        if (count) Count("ruleActionFailed");
        else Refused?.Invoke();
        notices.Beep();
        if (!alreadyNotified)
            notices.Show(failure is ActionException ? failure.Message : "Could not run this action");
    }

    private void Count(string key)
    {
        try { Usage?.Invoke(key); }
        catch (Exception e) { log.Error($"Could not count a rule action ({e.GetType().Name})."); }
    }

    private static string? EchoKey(PluginInput input)
    {
        if (input.Png() is { Length: > 0 } png)
            return "png:" + (PngPixels.Digest(png) ?? Convert.ToHexString(SHA256.HashData(png)));
        if (input.Text.Length == 0) return null;
        return "text:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input.Text.ReplaceLineEndings("\n"))));
    }

    private void Observe(string key)
    {
        lock (echoGate)
        {
            var now = time.GetUtcNow();
            Prune(now);
            echoes[key] = new(true, now, echoes.GetValueOrDefault(key).Sending);
        }
    }

    private bool Begin(string key, bool automatic)
    {
        lock (echoGate)
        {
            var now = time.GetUtcNow();
            Prune(now);
            var exists = echoes.TryGetValue(key, out var echo);
            if (automatic && exists) return false;
            echoes[key] = exists ? echo with { Sending = echo.Sending + 1 } : new(false, now, 1);
            return true;
        }
    }

    private void Complete(string key, bool sent)
    {
        lock (echoGate)
        {
            var echo = echoes[key];
            if (sent) echoes[key] = new(true, time.GetUtcNow(), echo.Sending - 1);
            else if (echo.Seen || echo.Sending > 1) echoes[key] = echo with { Sending = echo.Sending - 1 };
            else echoes.Remove(key);
        }
    }

    private void Prune(DateTimeOffset now)
    {
        foreach (var key in echoes.Where(pair => pair.Value.Sending == 0 && now - pair.Value.At >= EchoWindow).Select(pair => pair.Key).ToArray())
            echoes.Remove(key);
    }

    private readonly record struct Echo(bool Seen, DateTimeOffset At, int Sending);
}
