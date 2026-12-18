using System.Windows;
using FireDetectionTemplate.Views.Controls;

namespace FireDetectionTemplate.Tests.Views.Controls;

public class ZoneGridLayoutTests
{
    [Fact]
    public void 너비와_높이_중_좁은_쪽에_맞춘다()
    {
        Assert.Equal(10, ZoneGridLayout.Fit(70, 13, 700, 1000, 2, 56).Cell);   // 너비 기준
        Assert.Equal(20, ZoneGridLayout.Fit(10, 5, 1000, 100, 2, 56).Cell);    // 높이 기준
    }

    [Fact]
    public void 번호_자리를_빼고_맞춘다()
    {
        var layout = ZoneGridLayout.Fit(70, 13, 726, 1000, 2, 56, left: 26, bottom: 18);

        Assert.Equal(10, layout.Cell);
        Assert.Equal(new Size(726, 148), layout.TotalSize);
    }

    [Fact]
    public void 최소_크기보다_작아지면_넘친다()
    {
        var layout = ZoneGridLayout.Fit(999, 16, 1500, 600, 14, 56);

        Assert.Equal(14, layout.Cell);
        Assert.Equal(999 * 14, layout.GridWidth);
    }

    [Fact]
    public void 최대_크기를_넘지_않는다()
    {
        Assert.Equal(56, ZoneGridLayout.Fit(2, 2, 1000, 1000, 14, 56).Cell);
        Assert.Equal(12, ZoneGridLayout.Fit(5, 5, double.PositiveInfinity, double.PositiveInfinity, 2, 12).Cell);
    }

    [Fact]
    public void 맨_아래가_0단이고_왼쪽이_1연이다()
    {
        var layout = new ZoneGridLayout(70, 13, 10, 26, 18);

        Assert.Equal(new Rect(26, 120, 8, 8), layout.CellRect(1, 0));
        Assert.Equal(new Rect(26 + 69 * 10, 0, 8, 8), layout.CellRect(70, 12));
    }

    [Theory]
    [InlineData(26, 129.9, 0)]                 // 1연 0단 (왼쪽 아래 끝)
    [InlineData(26, 120, 0)]                   // 1연 0단 위쪽 경계
    [InlineData(26, 119.9, 1)]                 // 1연 1단
    [InlineData(35.9, 125, 0)]                 // 칸 사이 간격은 왼쪽 칸
    [InlineData(36, 125, 13)]                  // 2연 0단
    [InlineData(26 + 699.9, 0, 69 * 13 + 12)]  // 70연 12단 (오른쪽 위 끝)
    public void 클릭_위치로_칸을_찾는다(double x, double y, int expected)
    {
        var layout = new ZoneGridLayout(70, 13, 10, 26, 18);

        Assert.Equal(expected, layout.HitTest(new Point(x, y)));
    }

    [Theory]
    [InlineData(25.9, 50)]   // 단 번호 자리
    [InlineData(726, 50)]    // 오른쪽 밖
    [InlineData(100, 130)]   // 연 번호 자리
    [InlineData(100, -1)]
    public void 격자_밖은_칸이_없다(double x, double y)
    {
        var layout = new ZoneGridLayout(70, 13, 10, 26, 18);

        Assert.Equal(-1, layout.HitTest(new Point(x, y)));
    }

    [Theory]
    [InlineData(30, 1)]
    [InlineData(21, 5)]
    [InlineData(14, 5)]
    [InlineData(5, 10)]
    [InlineData(2, 20)]
    public void 연_번호는_겹치지_않는_간격으로_쓴다(double cell, int expectedStep)
    {
        Assert.Equal(expectedStep, new ZoneGridLayout(70, 13, cell, 0, 0).BayLabelStep(minSpacing: 28));
    }
}
