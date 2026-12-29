using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace MaccyPlus.Core;

// The JSON is the Mac app's: `rules export` there can be imported here. Ids are upper-case UUIDs.

[JsonConverter(typeof(JsonStringEnumConverter<MatchMode>))]
public enum MatchMode
{
    [JsonStringEnumMemberName("all")] All,
    [JsonStringEnumMemberName("any")] Any,
}

public sealed record RuleCondition
{
    [JsonPropertyName("id")] public Guid Id { get; init; } = Guid.NewGuid();
    /// <summary>builtin.kind, com.maccyplus.soft-wrap …; an unknown one never matches and is kept.</summary>
    [JsonPropertyName("provider")] public required string Provider { get; init; }
    [JsonPropertyName("params")] public JsonObject Params { get; init; } = [];
}

public sealed record ActionConfig
{
    [JsonPropertyName("id")] public Guid Id { get; init; } = Guid.NewGuid();
    [JsonPropertyName("provider")] public required string Provider { get; init; }
    [JsonPropertyName("params")] public JsonObject Params { get; init; } = [];
    /// <summary>A global shortcut, such as ctrl+shift+u. The Mac's cmd is the Windows key and opt is Alt.</summary>
    [JsonPropertyName("shortcut"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Shortcut { get; init; }
}

public sealed record ActionRule
{
    [JsonPropertyName("id")] public Guid Id { get; init; } = Guid.NewGuid();
    [JsonPropertyName("schemaVersion")] public int SchemaVersion { get; init; } = 3;
    [JsonPropertyName("name")] public string Name { get; init; } = "New rule";
    [JsonPropertyName("enabled")] public bool Enabled { get; init; } = true;
    [JsonPropertyName("matchMode")] public MatchMode MatchMode { get; init; }
    [JsonPropertyName("conditions")] public IReadOnlyList<RuleCondition> Conditions { get; init; } = [];
    /// <summary>The first one is the default.</summary>
    [JsonPropertyName("actions")] public IReadOnlyList<ActionConfig> Actions { get; init; } = [];
    /// <summary>Run the default action the moment a matching value is copied.</summary>
    [JsonPropertyName("autoRunDefault")] public bool AutoRunDefault { get; init; }
}
