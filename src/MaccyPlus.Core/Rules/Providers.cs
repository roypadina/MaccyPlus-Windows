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
    private readonly Dictionary<string, IConditionProvider> conditions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IActionProvider> actions = new(StringComparer.Ordinal);

    public IReadOnlyCollection<IConditionProvider> Conditions => conditions.Values;
    public IReadOnlyCollection<IActionProvider> Actions => actions.Values;

    public bool Add(IConditionProvider provider) => conditions.TryAdd(provider.Descriptor.Id, provider);
    public bool Add(IActionProvider provider) => actions.TryAdd(provider.Descriptor.Id, provider);
    public IConditionProvider? Condition(string id) => conditions.GetValueOrDefault(id);
    public IActionProvider? Action(string id) => actions.GetValueOrDefault(id);

    /// <summary>Everything that belongs to a package; the built-ins stay.</summary>
    public void RemovePlugins()
    {
        foreach (var id in conditions.Values.Where(p => p.Descriptor.PluginId is not null).Select(p => p.Descriptor.Id).ToList()) conditions.Remove(id);
        foreach (var id in actions.Values.Where(p => p.Descriptor.PluginId is not null).Select(p => p.Descriptor.Id).ToList()) actions.Remove(id);
    }
}
