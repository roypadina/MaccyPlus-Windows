using MaccyPlus.Core;
using PadinaKit;

namespace MaccyPlus.App;

internal static class UsageFacts
{
    public const string Never = "Never clipboard contents, names of files or apps, rules, patterns, servers or topics.";

    public static IReadOnlyDictionary<string, string> Settings(AppModel model)
    {
        (int Sources, int Disabled) plugins;
        try { plugins = Core.UsageFacts.PluginCounts(model.DataFolder); }
        catch (ActionException) { plugins = default; }

        return Core.UsageFacts.Settings(model.Settings.Current, model.Rules.Rules,
            model.Kit.ReadSignIn() == SignInState.On, model.Kit.Updater.CheckAutomatically, plugins);
    }

    public static IReadOnlyList<string> Diagnostics(AppModel model) =>
    [
        $"Paste automatically: {(model.Settings.Current.PasteByDefault ? "on" : "off")}",
        FormattableString.Invariant($"Rules: {model.Rules.Rules.Count}"),
    ];
}
