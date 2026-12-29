using System.Collections.Immutable;
using System.Text.Json.Nodes;

namespace MaccyPlus.Core;

public enum ValueKind { Url, Email, Phone, FilePath, ColorHex, Image, Text }

/// <summary>What conditions and actions get to see of a clip.</summary>
/// <param name="Text">The clip's text without white space around it; the paths of files, one per line.</param>
/// <param name="Png">The picture, read only when an action asks.</param>
/// <param name="Automatic">true: a rule runs by itself; false: the user asked for it.</param>
/// <param name="FromNtfyClient">Put on the clipboard by a program that receives ntfy messages: never send it back by itself.</param>
public sealed record PluginInput(
    string Text,
    IReadOnlySet<ValueKind> Kinds,
    string? SourceApp,
    IReadOnlyList<string> Files,
    Func<byte[]?> Png,
    bool Automatic = false,
    bool FromNtfyClient = false);

public abstract record ActionOutcome
{
    /// <summary>The new text for the clipboard.</summary>
    public sealed record Replace(string Text) : ActionOutcome;
    public sealed record SideEffect : ActionOutcome;
    public sealed record Nothing : ActionOutcome;
}

public enum Capability { Network, FileRead, FileWrite, Storage }
public enum ProviderKind { Condition, Action }
public enum ProviderEngine { Native, Declarative, JavaScript }
public enum SourceKind { Builtin, Bundled, Marketplace, Local }

/// <param name="Payload">Marketplace id, or the folder of a local plugin.</param>
public sealed record ProviderSource(SourceKind Kind, string? Payload = null)
{
    public bool IsVerified => Kind is SourceKind.Builtin or SourceKind.Bundled || this is { Kind: SourceKind.Marketplace, Payload: "maccyplus-official" };
}

/// <summary>How Settings shows a parameter. BundleId is a program on Windows; Command is new on Windows: several lines of PowerShell.</summary>
public enum ParamKind { Text, ValueKind, BundleId, PathType, Secret, Command }

public sealed record ParamSpec(string Key, string Label, ParamKind Kind, string? Placeholder = null);

public sealed record ProviderDescriptor(
    string Id,
    string Name,
    string Description,
    string? LongHelp,
    ProviderKind Kind,
    ProviderEngine Engine,
    IReadOnlyList<ParamSpec> Params,
    IReadOnlyList<Capability> Capabilities,
    ProviderSource Source,
    string? PluginId = null,
    string? PluginName = null);

public interface IConditionProvider
{
    ProviderDescriptor Descriptor { get; }
    /// <summary>A throw counts as "does not match". Never touches the network, a UNC path from copied text included.</summary>
    ValueTask<bool> Evaluate(PluginInput input, JsonObject parameters, CancellationToken stop = default);
}

public interface IActionProvider
{
    ProviderDescriptor Descriptor { get; }
    Task<ActionOutcome> Run(PluginInput input, JsonObject parameters, CancellationToken stop = default);
}

/// <summary>An error whose words may be shown: it never quotes clipboard contents.</summary>
public sealed class ActionException(string message) : Exception(message);

/// <summary>Every condition and action by id. A later registration of the same id is refused, so a plugin cannot take over a built-in.</summary>
public sealed class ProviderRegistry
{
    private sealed record Providers(ImmutableDictionary<string, IConditionProvider> Conditions,
        ImmutableDictionary<string, IActionProvider> Actions);
    private readonly object gate = new();
    private volatile Providers providers = new(ImmutableDictionary.Create<string, IConditionProvider>(StringComparer.Ordinal),
        ImmutableDictionary.Create<string, IActionProvider>(StringComparer.Ordinal));

    internal object Revision => providers;
    public IReadOnlyCollection<IConditionProvider> Conditions => providers.Conditions.Values.ToImmutableArray();
    public IReadOnlyCollection<IActionProvider> Actions => providers.Actions.Values.ToImmutableArray();

    public bool Add(IConditionProvider provider)
    {
        lock (gate)
        {
            var id = provider.Descriptor.Id;
            if (providers.Conditions.ContainsKey(id)) return false;
            providers = providers with { Conditions = providers.Conditions.Add(id, provider) };
            return true;
        }
    }

    public bool Add(IActionProvider provider)
    {
        lock (gate)
        {
            var id = provider.Descriptor.Id;
            if (providers.Actions.ContainsKey(id)) return false;
            providers = providers with { Actions = providers.Actions.Add(id, provider) };
            return true;
        }
    }

    public IConditionProvider? Condition(string id) => providers.Conditions.GetValueOrDefault(id);
    public IActionProvider? Action(string id) => providers.Actions.GetValueOrDefault(id);

    internal bool TryGetAction(string id, object? expected, out IActionProvider? action)
    {
        var snapshot = providers;
        if (expected is null || ReferenceEquals(snapshot, expected))
        {
            action = snapshot.Actions.GetValueOrDefault(id);
            return true;
        }
        action = null;
        return false;
    }

    /// <summary>Everything that belongs to a package; the built-ins stay.</summary>
    public void RemovePlugins() => ReplacePlugins([], []);

    internal void ReplacePlugins(IEnumerable<IConditionProvider> conditions, IEnumerable<IActionProvider> actions)
    {
        lock (gate)
        {
            var nextConditions = providers.Conditions.RemoveRange(providers.Conditions.Values
                .Where(p => p.Descriptor.PluginId is not null).Select(p => p.Descriptor.Id)).ToBuilder();
            var nextActions = providers.Actions.RemoveRange(providers.Actions.Values
                .Where(p => p.Descriptor.PluginId is not null).Select(p => p.Descriptor.Id)).ToBuilder();
            foreach (var provider in conditions) nextConditions.TryAdd(provider.Descriptor.Id, provider);
            foreach (var provider in actions) nextActions.TryAdd(provider.Descriptor.Id, provider);
            if (SameProviders(providers.Conditions, nextConditions) && SameProviders(providers.Actions, nextActions)) return;
            providers = new(nextConditions.ToImmutable(), nextActions.ToImmutable());
        }
    }

    private static bool SameProviders<T>(IReadOnlyDictionary<string, T> current, IDictionary<string, T> next) where T : class =>
        current.Count == next.Count && current.All(item => next.TryGetValue(item.Key, out var provider) && ReferenceEquals(item.Value, provider));
}
