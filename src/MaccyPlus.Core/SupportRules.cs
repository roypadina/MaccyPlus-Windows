namespace MaccyPlus.Core;

/// <summary>MaccyPlus's success moment. The shared kit owns both cards' pacing and answers.</summary>
public static class SupportRules
{
    public const int PicksNeeded = 60;
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    public static bool MayTry(TimeSpan sinceSuccess, bool busy) =>
        !busy && sinceSuccess >= Wait && sinceSuccess < Wait + Wait;
}
