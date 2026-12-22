namespace Accel.Tests;

using Accel.App.Controls;
using Xunit;

public sealed class EffortBarsGeometryTests
{
    [Theory]
    [InlineData(1.0, 2, 1, 4, 2)]
    [InlineData(1.25, 3, 2, 5, 2)]
    [InlineData(1.5, 3, 2, 6, 3)]
    [InlineData(2.0, 4, 3, 8, 4)]
    public void Bars_and_gaps_are_whole_pixels_at_common_display_scales(double scale, int bar, int gap, int shortest, int step)
    {
        Assert.Equal((bar, gap, shortest, step), EffortBarsControl.PixelGeometry(scale));
    }
}
