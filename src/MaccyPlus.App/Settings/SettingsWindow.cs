namespace MaccyPlus.App.Settings;

/// <summary>The Settings window. Part F builds it.</summary>
internal static class SettingsWindow
{
    /// <summary>What an update would lose, in words; null: nothing.</summary>
    public static string? BusyWith => null;

    /// <param name="page">Name of a page, such as "Actions"; null: the last one.</param>
    public static void Show(AppModel model, string? page = null) { }
}
