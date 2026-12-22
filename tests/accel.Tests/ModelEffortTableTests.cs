namespace Accel.Tests;

using Accel.Metrics;
using Xunit;

public class ModelEffortTableTests
{
    // ---------------------------------------------------------------------------------------------
    // Panels A and E only have a resolved model id and, sometimes, the session's reported effort.
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void SupportsEffort_ByBadge_FalseForHaikuWithNoReportedEffort()
    {
        var haikuBadge = ModelBadgeTable.Resolve("claude-haiku-4-5-20251001");
        Assert.True(haikuBadge.Matched);
        Assert.False(ModelEffortTable.SupportsEffort(haikuBadge));
    }

    [Theory]
    [InlineData("claude-sonnet-5")]
    [InlineData("claude-opus-5")]
    [InlineData("claude-fable-5")]
    public void SupportsEffort_ByBadge_TrueForOtherFamilies(string modelId)
    {
        var badge = ModelBadgeTable.Resolve(modelId);
        Assert.True(badge.Matched);
        Assert.True(ModelEffortTable.SupportsEffort(badge));
    }

    [Fact]
    public void SupportsEffort_ByBadge_TrueForUnmatchedBadge()
    {
        Assert.True(ModelEffortTable.SupportsEffort(ModelBadge.Unmatched));
    }

    [Fact]
    public void SupportsEffort_ByBadge_AReportedEffortIsShownEvenForHaiku()
    {
        Assert.True(ModelEffortTable.SupportsEffort(ModelBadgeTable.Resolve("claude-haiku-5-5"), "high"));
    }
}
