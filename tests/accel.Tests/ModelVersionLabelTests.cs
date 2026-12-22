namespace Accel.Tests;

using Accel.Metrics;
using Xunit;

public class ModelVersionLabelTests
{
    [Theory]
    [InlineData("Sonnet 5.6", "5.6")]
    [InlineData("Sonnet 5", "5")]
    [InlineData("Opus 4.8 (1M context)", "4.8")]
    [InlineData("claude-fable-5-2", "5.2")]
    [InlineData("claude-opus-4-8[1m]", "4.8")]
    [InlineData("claude-haiku-4-5-20251001", "4.5")]
    [InlineData("claude-sonnet-4-20250514", "4")]
    [InlineData("claude-3-5-sonnet-20241022", "3.5")]
    [InlineData("unknown-model", "")]
    [InlineData("Sonnet", "")]
    [InlineData(null, "")]
    public void From_ReadsTheVersionOfEveryModelSpelling(string? model, string expected) =>
        Assert.Equal(expected, ModelVersionLabel.From(model));
}
