using System.Text.Json.Serialization;

namespace MaccyPlus.Core;

public enum StartAction { Open, Background, Quit, Cleanup, InstallUpdate, Toast }

public sealed record StartOptions([property: JsonRequired] StartAction Action, bool Background = false, string? UpdatedFrom = null, string? UpdateFailed = null)
{
    [JsonIgnore]
    public bool Quiet => Background || Action != StartAction.Open;

    public static StartOptions Read(string[] args)
    {
        StartAction? action = null;
        var background = false;
        string? updatedFrom = null, updateFailed = null;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--open": Set(StartAction.Open); break;
                case "--background": background = true; break;
                case "--quit": Set(StartAction.Quit); break;
                case "--cleanup": Set(StartAction.Cleanup); break;
                case "--install-update": Set(StartAction.InstallUpdate); break;
                case "-ToastActivated": Set(StartAction.Toast); break;
                case "-Embedding" or "/Embedding": break;
                case "--updated-from" when updatedFrom is null: updatedFrom = VersionAfter(args, ref i); break;
                case "--update-failed" when updateFailed is null: updateFailed = VersionAfter(args, ref i); break;
                default: throw new ArgumentException("Unknown or repeated start option.");
            }
        }
        var options = new StartOptions(action ?? (background ? StartAction.Background : StartAction.Open),
            background, updatedFrom, updateFailed);
        if (!options.IsValid) throw new ArgumentException("Invalid combination of start options.");
        return options;

        void Set(StartAction next)
        {
            if (action is not null) throw new ArgumentException("Only one start action can be given.");
            action = next;
        }
    }

    internal bool IsValid => Enum.IsDefined(Action) &&
        (UpdatedFrom is null || UpdateFailed is null) &&
        (UpdatedFrom is null || ValidVersion(UpdatedFrom)) &&
        (UpdateFailed is null || ValidVersion(UpdateFailed)) &&
        (Action is StartAction.Open or StartAction.Background || UpdatedFrom is null && UpdateFailed is null) &&
        (Action != StartAction.Open || !Background) &&
        (Action != StartAction.Background || Background);

    private static string VersionAfter(string[] args, ref int index)
    {
        if (++index >= args.Length || !ValidVersion(args[index]))
            throw new ArgumentException("The update outcome needs a version.");
        return args[index];
    }

    private static bool ValidVersion(string version) => version.Length <= 48 &&
        version.All(c => c is >= '0' and <= '9' or '.') && Version.TryParse(version, out _);
}
