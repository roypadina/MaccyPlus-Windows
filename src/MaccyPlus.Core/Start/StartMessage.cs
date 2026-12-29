using System.Text.Json;

namespace MaccyPlus.Core;

public static class StartMessage
{
    public static string Encode(StartOptions options) => JsonSerializer.Serialize(options);

    public static StartOptions? Decode(string message)
    {
        try
        {
            return JsonSerializer.Deserialize<StartOptions>(message) is { IsValid: true } options &&
                options.Action != StartAction.Cleanup ? options : null;
        }
        catch (JsonException) { return null; }
    }
}
