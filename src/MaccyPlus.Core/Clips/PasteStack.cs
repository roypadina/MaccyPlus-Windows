namespace MaccyPlus.Core;

/// <summary>The first clip is staged on the clipboard. After each paste, stage the next clip.</summary>
public sealed class PasteStack(IEnumerable<Clip> selection, ItemModifiers modifiers, AppSettings settings)
{
    private readonly Queue<Clip> remaining = new(selection);

    public Guid Id { get; } = Guid.NewGuid();
    public IReadOnlyList<Clip> Items => remaining.ToArray();
    public Clip? Current => remaining.TryPeek(out var clip) ? clip : null;
    public ItemModifiers Modifiers { get; } = modifiers;
    public ItemAction Action { get; } = ItemActions.Resolve(modifiers, settings);
    public bool RemoveFormatting { get; } = ItemActions.RemoveFormatting(modifiers, settings);
    public bool PasteFirstImmediately => Modifiers != ItemModifiers.None && Action == ItemAction.PasteWithoutFormatting;

    public Clip? Advance()
    {
        remaining.TryDequeue(out _);
        return Current;
    }

    public void Interrupt() => remaining.Clear();
}
