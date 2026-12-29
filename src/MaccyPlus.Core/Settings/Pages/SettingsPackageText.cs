namespace MaccyPlus.Core;

public static class SettingsPackageText
{
    private static readonly Lazy<Dictionary<string, string>> Bundled = new(ReadBundled);

    public static string BundledDescription(string? id) =>
        id is null ? "" : Bundled.Value.GetValueOrDefault(id, "");

    private static Dictionary<string, string> ReadBundled()
    {
        var assembly = typeof(PluginManifest).Assembly;
        var descriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith("BundledPlugins/", StringComparison.Ordinal) ||
                !name.EndsWith("/plugin.json", StringComparison.Ordinal)) continue;
            using var stream = assembly.GetManifestResourceStream(name)!;
            try
            {
                var manifest = PluginManifest.Parse(PluginFiles.Read(stream, PluginManifest.MaxManifestBytes));
                descriptions[manifest.Id] = manifest.Description;
            }
            catch (PluginManifestException) { } // The loader shows invalid bundled packages without their metadata.
        }
        return descriptions;
    }
}
