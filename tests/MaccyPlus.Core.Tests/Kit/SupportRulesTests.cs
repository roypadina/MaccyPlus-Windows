using MaccyPlus.Core;

namespace MaccyPlus.Core.Tests;

public sealed class SupportRulesTests
{
    [Theory]
    [InlineData(19, false, false)]
    [InlineData(20, false, true)]
    [InlineData(39, false, true)]
    [InlineData(40, false, false)]
    [InlineData(20, true, false)]
    public void ACardGetsOneTryAfterASettledSuccess(int seconds, bool busy, bool expected) =>
        Assert.Equal(expected, SupportRules.MayTry(TimeSpan.FromSeconds(seconds), busy));
}
