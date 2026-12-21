using FireDetectionTemplate.Models.History;
using FireDetectionTemplate.Views.Controls;

namespace FireDetectionTemplate.Tests.Views.Controls;

public class TrendChartScaleTests
{
    private static readonly DateTime T0 = new(2026, 12, 18, 9, 0, 0);
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private static TrendPoint At(int minute, double? max = 25) => new(T0.AddMinutes(minute), null, max);

    [Fact]
    public void 시각과_온도를_좌표로_바꾸고_되돌린다()
    {
        var scale = new TrendChartScale(50, 10, 600, 300, T0, T0.AddHours(1), 0, 100);

        Assert.Equal((50, 650, 350), (scale.X(T0), scale.X(T0.AddHours(1)), scale.X(T0.AddMinutes(30))));
        Assert.Equal((310, 10, 160), (scale.Y(0), scale.Y(100), scale.Y(50)));
        Assert.Equal(T0.AddMinutes(30), scale.TimeAt(350));
        Assert.Equal(T0, scale.TimeAt(-100));
    }

    [Theory]
    [InlineData(20.0, 60.0)]
    [InlineData(-15.0, 85.3)]
    [InlineData(25.0, 25.0)]
    public void 온도_범위는_모든_값을_여유_있게_담고_눈금이_많지_않다(double low, double high)
    {
        var (min, max, step) = TrendChartScale.ValueRange([low, high]);

        Assert.True(min < low && max > high);
        Assert.InRange((max - min) / step, 1, 10);
        Assert.Equal(0, min % step, 6);
    }

    [Fact]
    public void 값이_없어도_범위가_나온다()
    {
        var (min, max, _) = TrendChartScale.ValueRange([]);
        Assert.True(max > min);
    }

    [Fact]
    public void 시간_눈금은_떨어지는_시각에_맞추고_개수를_넘지_않는다()
    {
        var (ticks, step) = TrendChartScale.TimeTicks(T0.AddMinutes(7), T0.AddMinutes(67), 8);

        Assert.Equal(TimeSpan.FromMinutes(10), step);
        Assert.Equal(T0.AddMinutes(10), ticks[0]);
        Assert.Equal(T0.AddMinutes(60), ticks[^1]);
    }

    [Fact]
    public void 하루_넘는_눈금은_자정에_맞춘다()
    {
        var (ticks, step) = TrendChartScale.TimeTicks(T0, T0.AddDays(7), 10);

        Assert.Equal(TimeSpan.FromDays(1), step);
        Assert.All(ticks, t => Assert.Equal(TimeSpan.Zero, t.TimeOfDay));
        Assert.Equal(7, ticks.Count);
    }

    [Fact]
    public void 기록이_비거나_온도가_없으면_선을_끊는다()
    {
        TrendPoint[] points = [At(0), At(1), At(5), At(6, null), At(7), At(8)];

        Assert.Equal([(0, 2), (2, 1), (4, 2)], TrendChartScale.Segments(points, Minute, p => p.Max));
    }

    [Fact]
    public void 온도가_하나도_없으면_구간이_없다()
        => Assert.Empty(TrendChartScale.Segments([At(0, null), At(1, null)], Minute, p => p.Max));

    [Theory]
    [InlineData(-5, 0)]
    [InlineData(0.4, 0)]
    [InlineData(0.6, 1)]
    [InlineData(4, 2)]
    [InlineData(100, 2)]
    public void 가장_가까운_점을_찾는다(double minute, int expected)
        => Assert.Equal(expected, TrendChartScale.Nearest([At(0), At(1), At(5)], p => p.Time, T0.AddMinutes(minute)));

    [Fact]
    public void 점이_없으면_가까운_점도_없다()
        => Assert.Equal(-1, TrendChartScale.Nearest(Array.Empty<TrendPoint>(), p => p.Time, T0));
}
