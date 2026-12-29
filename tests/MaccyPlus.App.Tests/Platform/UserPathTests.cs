using Microsoft.Win32;
using MaccyPlus.App.Platform;

namespace MaccyPlus.App.Tests;

/// <summary>What the app leaves in the user's PATH, in a registry key of the test.</summary>
public sealed class UserPathTests : IDisposable
{
    private const string Tools = @"C:\Users\sam\AppData\Local\Programs\MaccyPlus\bin";
    private readonly string name = $@"Software\MaccyPlus-test-{Guid.NewGuid():N}";
    private readonly RegistryKey root;

    public UserPathTests() => root = Registry.CurrentUser.CreateSubKey(name);

    public void Dispose()
    {
        root.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(name, throwOnMissingSubKey: false);
    }

    private void SetPath(string value, RegistryValueKind kind) { using var key = root.CreateSubKey("Environment"); key.SetValue("Path", value, kind); }

    private (string? Value, RegistryValueKind? Kind) PathNow()
    {
        using var key = root.OpenSubKey("Environment");
        return key?.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string value ? (value, key.GetValueKind("Path")) : (null, null);
    }

    [Theory]
    [InlineData(@"%USERPROFILE%\bin;C:\tools", RegistryValueKind.ExpandString)]
    [InlineData(@"C:\tools", RegistryValueKind.String)]
    public void PathGetsTheFolderOnceAndGivesItBack(string before, RegistryValueKind kind)
    {
        SetPath(before, kind);
        UserPath.Add(Tools, root);
        UserPath.Add(Tools.ToUpperInvariant(), root);
        Assert.Equal(($"{before};{Tools}", kind), PathNow());
        UserPath.Remove(Tools, root);
        UserPath.Remove(Tools, root);
        Assert.Equal((before, kind), PathNow());
    }

    [Fact]
    public void PathThatWasNotThereGoesAgain()
    {
        UserPath.Remove(Tools, root);
        UserPath.Add(Tools, root);
        Assert.Equal((Tools, RegistryValueKind.ExpandString), PathNow());
        UserPath.Remove(Tools, root);
        Assert.Null(PathNow().Value);
    }
}
