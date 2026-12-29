using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace MaccyPlus.Core;

public enum PluginManifestError { MissingField, BadEngineEntry, DescriptionTooLong, BadManifest, UnsafePath, IncompatibleVersion }

public sealed class PluginManifestException(PluginManifestError error, string? field, string message) : Exception(message)
{
    public PluginManifestError Error { get; } = error;
    public string? Field { get; } = field;
}

public sealed record ProviderSpec(
    string Id, string Name, string Description, string? LongHelp,
    [property: JsonRequired] ProviderKind Kind, [property: JsonRequired] ProviderEngine Engine,
    IReadOnlyList<ParamSpec>? Params, JsonNode? Declarative, string? Entry, string? Function);

public sealed record PluginManifest(
    string Id, string Name, string Version, PluginManifest.AuthorInfo? Author, string Description, string? LongHelp,
    string? MinAppVersion, IReadOnlyList<Capability>? Capabilities, IReadOnlyList<ProviderSpec> Providers)
{
    public sealed record AuthorInfo(string Name, string? Url);

    public static Version AppVersion { get; } = typeof(PluginManifest).Assembly.GetName().Version!;
    internal const int MaxManifestBytes = 256 * 1024;
    internal const int MaxScriptBytes = 256 * 1024;
    internal const int MaxScripts = 16;

    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        MaxDepth = 48,
        AllowDuplicateProperties = false,
        Converters =
        {
            new PluginEnum<ProviderKind>(), new PluginEnum<ProviderEngine>(),
            new PluginEnum<Capability>(), new PluginEnum<ParamKind>(), new ParameterConverter(),
        },
    };

    public static PluginManifest Parse(ReadOnlySpan<byte> bytes, Version? appVersion = null)
    {
        if (bytes.Length > MaxManifestBytes) throw BadManifest();
        PluginManifest? manifest;
        try { manifest = JsonSerializer.Deserialize<PluginManifest>(bytes, Json); }
        catch (JsonException) { throw BadManifest(); }
        if (manifest is null) throw BadManifest();
        manifest.Validate(appVersion ?? AppVersion);
        return manifest;
    }

    public void Validate(Version? appVersion = null)
    {
        Required(Id, "id");
        Required(Name, "name");
        Required(Version, "version");
        DescriptionField(Description, "description");
        if (Author is { Name: null }) throw BadManifest();
        if (!IsSafePackageId(Id)) throw new PluginManifestException(PluginManifestError.UnsafePath, "id", "Invalid Windows package id.");
        if (Capabilities?.Any(capability => !Enum.IsDefined(capability)) == true) throw Missing("capabilities");
        if (!Supports(MinAppVersion, appVersion ?? AppVersion))
            throw new PluginManifestException(PluginManifestError.IncompatibleVersion, "minAppVersion",
                "This package requires a different version of MaccyPlus.");
        if (Providers is not { Count: > 0 }) throw Missing("providers");
        var entries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var spec in Providers)
        {
            if (spec is null) throw BadManifest();
            Required(spec.Id, "provider.id");
            Required(spec.Name, "provider.name");
            DescriptionField(spec.Description, "provider.description");
            if (!Enum.IsDefined(spec.Kind)) throw Missing("provider.kind");
            if (spec.Params?.Any(parameter => parameter is null || parameter.Key is null || parameter.Label is null
                    || !Enum.IsDefined(parameter.Kind)) == true) throw BadManifest();
            switch (spec.Engine)
            {
                case ProviderEngine.Declarative:
                    if (spec.Declarative is null) throw Missing("provider.declarative");
                    break;
                case ProviderEngine.JavaScript:
                    if (string.IsNullOrWhiteSpace(spec.Entry))
                        throw new PluginManifestException(PluginManifestError.BadEngineEntry, "provider.entry", "A JavaScript entry is required.");
                    if (!IsSafeEntry(spec.Entry))
                        throw new PluginManifestException(PluginManifestError.UnsafePath, "provider.entry", "Invalid JavaScript entry path.");
                    entries.Add(spec.Entry);
                    break;
                default:
                    throw Missing("provider.engine");
            }
        }
        if (entries.Count > MaxScripts)
            throw new PluginManifestException(PluginManifestError.BadManifest, "provider.entry", "Too many JavaScript entries.");
    }

    public IReadOnlyList<ProviderDescriptor> Descriptors(ProviderSource source) =>
        Providers.Select(spec => new ProviderDescriptor(spec.Id, spec.Name, spec.Description, spec.LongHelp,
            spec.Kind, spec.Engine, spec.Params ?? [], Capabilities ?? [], source, Id, Name)).ToArray();

    public static bool IsSafePackageId(string? id) => id is { Length: > 0 and <= 100 } && id[0] != '.' && SafeComponent(id);

    internal static bool IsSafeEntry(string entry) =>
        entry.Length <= 512 && entry.Split('/').All(SafeComponent)
        && !entry.Equals("plugin.json", StringComparison.OrdinalIgnoreCase)
        && !entry.Equals(".source.json", StringComparison.OrdinalIgnoreCase);

    internal static bool SafeComponent(string name)
    {
        if (name.Length is 0 or > 255 || name[^1] is '.' or ' ' || name.Any(char.IsControl)
            || name.AsSpan().ContainsAny("<>:\"/\\|?*")) return false;
        var stem = name.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" or "CLOCK$")
            && !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal)
                || stem.StartsWith("LPT", StringComparison.Ordinal)) && "0123456789¹²³".Contains(stem[^1]));
    }

    internal static bool Supports(string? minimum, Version appVersion)
    {
        if (minimum is null) return true;
        if (!System.Version.TryParse(minimum.Contains('.') ? minimum : minimum + ".0", out var parsed)) return false;
        return Normalize(appVersion) >= Normalize(parsed);
    }

    private static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));

    private static void Required(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value)) throw Missing(field);
    }

    private static void DescriptionField(string? value, string field)
    {
        Required(value, field);
        if (new StringInfo(value!).LengthInTextElements > 120)
            throw new PluginManifestException(PluginManifestError.DescriptionTooLong, field, "A description exceeds 120 characters.");
    }

    private static PluginManifestException Missing(string field) =>
        new(PluginManifestError.MissingField, field, $"Missing or invalid {field}.");

    private static PluginManifestException BadManifest() =>
        new(PluginManifestError.BadManifest, null, "Invalid plugin manifest.");

    private sealed record Parameter(string Key, string Label, [property: JsonRequired] ParamKind Kind, string? Placeholder);

    private sealed class ParameterConverter : JsonConverter<ParamSpec>
    {
        public override ParamSpec Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var parameter = JsonSerializer.Deserialize<Parameter>(ref reader, options) ?? throw new JsonException();
            return new(parameter.Key, parameter.Label, parameter.Kind, parameter.Placeholder);
        }

        public override void Write(Utf8JsonWriter writer, ParamSpec value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, new Parameter(value.Key, value.Label, value.Kind, value.Placeholder), options);
    }

    private sealed class PluginEnum<T> : JsonConverter<T> where T : struct, Enum
    {
        private static readonly Dictionary<string, T> Values = Enum.GetValues<T>().ToDictionary(Name, StringComparer.Ordinal);

        private static string Name(T value) => value.ToString() switch
        {
            nameof(ParamKind.BundleId) => "bundleID",
            nameof(ProviderEngine.JavaScript) => "javascript",
            var name => JsonNamingPolicy.CamelCase.ConvertName(name),
        };

        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && Values.TryGetValue(reader.GetString()!, out var value)
                ? value : throw new JsonException();

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteStringValue(Name(value));
    }
}
