using System.Buffers.Binary;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MaccyPlus.Core;

public interface IPluginProcess : IDisposable
{
    Stream Input { get; }
    Stream Output { get; }
}

public delegate IPluginProcess PluginLaunch(string packageId, string source);

internal sealed record PluginRequest(string Entry, string? Script, string Function, bool Condition, string[] Texts);
internal sealed record PluginReply(string? Error, JsonElement[]? Results);

internal static class PluginWire
{
    internal const int MaxRequest = 2 * 1024 * 1024;
    internal const int MaxResponse = 1024 * 1024;
    internal const int MaxTextChars = 128 * 1024;
    internal const int MaxBatch = 64;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        MaxDepth = 8,
    };

    internal static T? Read<T>(Stream stream, int limit) where T : class
    {
        Span<byte> prefix = stackalloc byte[4];
        if (stream.Read(prefix[..1]) == 0) return null;
        stream.ReadExactly(prefix[1..]);
        var length = BinaryPrimitives.ReadInt32LittleEndian(prefix);
        if (length <= 0 || length > limit) throw InvalidFrame();
        var bytes = new byte[length];
        stream.ReadExactly(bytes);
        return JsonSerializer.Deserialize<T>(bytes, Json) ?? throw InvalidFrame();
    }

    internal static byte[] Encode<T>(T message, int limit)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        return bytes.Length <= limit ? bytes : throw InvalidFrame();
    }

    internal static void Write(Stream stream, byte[] bytes)
    {
        Span<byte> prefix = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(prefix, bytes.Length);
        stream.Write(prefix);
        stream.Write(bytes);
        stream.Flush();
    }

    private static InvalidDataException InvalidFrame() => new("Invalid plugin frame.");
}
