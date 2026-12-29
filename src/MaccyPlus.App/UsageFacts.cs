namespace MaccyPlus.App;

/// <summary>Part G writes them.</summary>
internal static class UsageFacts
{
    public static IReadOnlyDictionary<string, string> Settings(AppModel model) => new Dictionary<string, string>();
    public static IReadOnlyList<string> Diagnostics(AppModel model) => [];
}
