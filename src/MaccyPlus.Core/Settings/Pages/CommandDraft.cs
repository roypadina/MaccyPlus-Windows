namespace MaccyPlus.Core;

/// <summary>An edited script and the saved version it was based on.</summary>
public sealed class CommandDraft
{
    private readonly string original;

    public CommandDraft(string original) => (this.original, Text) = (original, original);

    public string Text { get; set; }
    public bool IsDirty => Text != original;
    public bool CanSave(string current) => IsDirty && current == original;
}
