namespace MaccyPlus.Core.Tests;

internal sealed class PluginTestFolder : IDisposable
{
    internal string Path { get; } = Directory.CreateTempSubdirectory("maccyplus-plugins-").FullName;

    internal string Write(string relative, string contents)
    {
        var path = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
        return path;
    }

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
