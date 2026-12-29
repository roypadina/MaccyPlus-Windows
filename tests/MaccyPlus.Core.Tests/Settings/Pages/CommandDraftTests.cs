using Xunit;

namespace MaccyPlus.Core.Tests;

public sealed class CommandDraftTests
{
    [Fact]
    public void ANewlyImportedCommandDoesNotGetOverwrittenByAnOlderDraft()
    {
        var draft = new CommandDraft("Get-Date") { Text = "Get-Location" };
        Assert.True(draft.IsDirty);
        Assert.True(draft.CanSave("Get-Date"));
        Assert.False(draft.CanSave("Get-ChildItem"));
    }

    [Fact]
    public void ARevertedDraftHasNothingToSave()
    {
        var draft = new CommandDraft("Get-Date") { Text = "" };
        Assert.True(draft.CanSave("Get-Date"));
        draft.Text = "Get-Date";
        Assert.False(draft.IsDirty);
        Assert.False(draft.CanSave("Get-Date"));
    }
}
