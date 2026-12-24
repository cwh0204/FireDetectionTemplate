using System.Windows;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Views.Controls;

namespace FireDetectionTemplate.Tests.Views.Controls;

public class ZoneGridLayoutTests
{
    [Fact]
    public void 남는_높이는_정해진_비율까지_세로로_늘린다()
    {
        var layout = ZoneGridLayout.Fit(70, 13, 700, 1000, 2, 64);

        Assert.Equal((10, 30), (layout.CellWidth, layout.CellHeight)); // 높이는 너비의 3배까지만
    }

    [Fact]
    public void 연이_적은_구역은_옆으로_지나치게_늘리지_않는다()
    {
        var layout = ZoneGridLayout.Fit(16, 14, 1400, 420, 2, 64);

        Assert.Equal((48, 30), (layout.CellWidth, layout.CellHeight)); // 64까지 가능하지만 높이의 1.6배까지만
    }

    [Fact]
    public void 번호_자리를_빼고_맞춘다()
    {
        var layout = ZoneGridLayout.Fit(70, 13, 726, 278, 2, 64, left: 26, bottom: 18);

        Assert.Equal((10, 20), (layout.CellWidth, layout.CellHeight));
        Assert.Equal(new Size(726, 278), layout.TotalSize);
    }

    [Fact]
    public void 최소_크기보다_작아지면_넘친다()
    {
        var layout = ZoneGridLayout.Fit(999, 16, 1500, 600, 14, 64);

        Assert.Equal(14, layout.CellWidth);
        Assert.Equal(999 * 14, layout.GridWidth);
    }

    [Fact]
    public void 최대_크기를_넘지_않는다()
    {
        Assert.Equal(64, ZoneGridLayout.Fit(2, 2, 1000, 1000, 14, 64).CellWidth);
        Assert.Equal(12, ZoneGridLayout.Fit(5, 5, double.PositiveInfinity, double.PositiveInfinity, 2, 12).CellHeight);
    }

    [Fact]
    public void 위치_표시는_오른쪽에_자리가_없으면_왼쪽에_놓는다()
    {
        var bounds = new Rect(0, 0, 200, 100);
        var label = new Size(60, 20);

        Assert.Equal(new Rect(26, 40, 60, 20), ZoneGridLayout.PlaceLabel(new Rect(10, 45, 10, 10), label, bounds, []));
        Assert.Equal(new Rect(114, 40, 60, 20), ZoneGridLayout.PlaceLabel(new Rect(180, 45, 10, 10), label, bounds, []));
    }

    [Fact]
    public void 위치_표시는_다른_표시와_겹치지_않는다()
    {
        var bounds = new Rect(0, 0, 200, 100);
        var target = new Rect(10, 45, 10, 10);

        var above = ZoneGridLayout.PlaceLabel(target, new Size(60, 20), bounds, [new Rect(26, 40, 60, 20)]);
        Assert.Equal(new Rect(0, 19, 60, 20), above);
        Assert.Null(ZoneGridLayout.PlaceLabel(target, new Size(60, 20), bounds, [bounds]));
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(2, 1, 2)]
    [InlineData(3, 2, 2)]
    [InlineData(6, 2, 3)]
    [InlineData(7, 3, 3)]
    public void 구역_수에_맞춰_카드가_화면을_채운다(int count, int columns, int rows)
    {
        var layout = ZoneCardLayout.Fit(count, 1440, 800);

        Assert.Equal((columns, rows), (layout.Columns, layout.Rows));
        Assert.InRange(layout.TotalHeight, 797, 800);
        Assert.Equal(1440, layout.CardRect(columns - 1).Right, 3);
    }

    [Fact]
    public void 창이_좁거나_구역이_많으면_열을_줄이고_스크롤한다()
    {
        Assert.Equal(1, ZoneCardLayout.Fit(6, 700, 800).Columns);
        Assert.Equal(ZoneCardLayout.MinCardHeight, ZoneCardLayout.Fit(20, 1440, 800).CardHeight);
        Assert.Equal(0, ZoneCardLayout.Fit(0, 1440, 800).TotalHeight);
    }

    [Fact]
    public void 맨_아래가_0단이고_왼쪽이_1연이다()
    {
        var layout = new ZoneGridLayout(70, 13, 10, 10, 26, 18);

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
        var layout = new ZoneGridLayout(70, 13, 10, 10, 26, 18);

        Assert.Equal(expected, layout.HitTest(new Point(x, y)));
    }

    [Theory]
    [InlineData(25.9, 50)]   // 단 번호 자리
    [InlineData(726, 50)]    // 오른쪽 밖
    [InlineData(100, 130)]   // 연 번호 자리
    [InlineData(100, -1)]
    public void 격자_밖은_칸이_없다(double x, double y)
    {
        var layout = new ZoneGridLayout(70, 13, 10, 10, 26, 18);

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
        Assert.Equal(expectedStep, new ZoneGridLayout(70, 13, cell, cell, 0, 0).BayLabelStep(minSpacing: 28));
    }

    // ------------------------------------------------------------------ 구역 상세 (한 줄, 넘치면 옆으로 스크롤)

    private static ZoneGridLayout FitDetail(int bays, double width = 1482, double height = 700, int levels = 16, bool canScroll = true)
        => ZoneGridLayout.FitRow(bays, levels, width, height, 64, 16, 30, 20, 20, canScroll);

    [Theory]
    [InlineData(16)]
    [InlineData(46)]
    [InlineData(100)] // 1920 화면에서 숫자가 들어가는 거의 끝
    public void 상세는_숫자가_들어가면_한_줄로_화면에_모두_담는다(int bays)
    {
        var layout = FitDetail(bays);

        Assert.Equal(1, layout.Bands);
        Assert.True(layout.CellWidth >= ZoneGridLayout.MinValueWidth, $"{layout.CellWidth}");
        Assert.True(layout.TotalSize.Width <= 1482 && layout.TotalSize.Height <= 700, $"{layout.TotalSize}");
    }

    [Theory]
    [InlineData(130, 1482)]
    [InlineData(100, 928)] // 1366 화면
    public void 상세는_숫자가_안_들어가면_접지_않고_옆으로_넘친다(int bays, double width)
    {
        var layout = FitDetail(bays, width);

        Assert.Equal(1, layout.Bands);
        Assert.Equal(ZoneGridLayout.ScrollCellWidth, layout.CellWidth);
        Assert.True(layout.TotalSize.Width > width);
    }

    [Fact]
    public void 상세는_칸이_너무_낮아지면_세로로_넘친다()
        => Assert.Equal(ZoneGridLayout.MinValueHeight, FitDetail(46, height: 200).CellHeight);

    [Fact]
    public void 스크롤할_수_없는_카드에서는_칸을_줄여_너비에_맞춘다()
        => Assert.InRange(FitDetail(130, canScroll: false).TotalSize.Width, 1300, 1482);

    [Theory]
    [InlineData(-1, 1, 0, 0)]           // 선택 없음 → 1연 0단
    [InlineData(0, 1, 0, 16)]           // 오른쪽 = 다음 연
    [InlineData(0, -1, 0, 0)]           // 왼쪽 끝
    [InlineData(0, 0, 1, 1)]            // 위 = 높은 단
    [InlineData(15, 0, 1, 15)]          // 맨 위에서 다음 연으로 넘어가지 않음
    [InlineData(1599, 1, 0, 1599)]      // 오른쪽 끝
    public void 방향키로_옆_칸을_고른다(int index, int bays, int levels, int expected)
        => Assert.Equal(expected, FitDetail(100).Move(index, bays, levels));

    [Fact]
    public void 화면_밖의_화재를_세고_가장_가까운_칸을_알려_준다()
    {
        var layout = FitDetail(100, 928);
        var cells = new DetectorCellView[1600];
        for (int i = 0; i < cells.Length; i++) cells[i] = new DetectorCellView(i / 16 + 1, i % 16, DetectorStatus.Normal, DetectorCause.None, 22, null, false);
        foreach (int bay in new[] { 2, 5, 30, 80, 90 }) cells[(bay - 1) * 16] = cells[(bay - 1) * 16] with { Status = DetectorStatus.Alarm };

        double left = layout.CellRect(20, 0).X, right = layout.CellRect(60, 0).X;

        Assert.Equal((2, 4 * 16, 2, 79 * 16), layout.CountOutside(cells, DetectorStatus.Alarm, left, right));
        Assert.Equal((0, -1, 0, -1), layout.CountOutside(cells, DetectorStatus.Warning, left, right));
    }

    [Theory]
    [InlineData(32, 48, "연기")]    // 넓은 칸
    [InlineData(22, 18, "연기")]    // 옆으로 스크롤하는 칸
    [InlineData(16, 44, "연\n기")]  // 좁고 긴 칸은 세로로
    [InlineData(16, 18, "연")]      // 둘 다 안 되면 첫 글자
    public void 칸_모양에_맞춰_원인을_쓴다(double width, double height, string expected)
        => Assert.Equal(expected, ZoneGridLayout.FitCause("연기", width, height, 12).Text);

    // ------------------------------------------------------------------ 상태판 카드 (아주 길 때만 접기)

    private static ZoneGridLayout FitFolded() => ZoneGridLayout.Fit(130, 13, 420, 206, 2, 64, fold: ZoneGridFold.Card(16));

    [Theory]
    [InlineData(46, 16, 252, 228, 1)]   // 구역 8개를 세 열로 놓은 카드
    [InlineData(70, 13, 520, 206, 1)]
    [InlineData(130, 13, 1230, 370, 1)]
    [InlineData(46, 16, 190, 228, 1)]   // 칸 너비가 딱 4px
    [InlineData(46, 16, 189, 228, 2)]
    [InlineData(130, 13, 420, 206, 2)]
    public void 상태판_카드는_한_줄로_잇고_칸이_너무_좁을_때만_접는다(int bays, int levels, double width, double height, int bands)
        => Assert.Equal(bands, ZoneGridLayout.Fit(bays, levels, width, height, 2, 64, fold: ZoneGridFold.Card(16)).Bands);

    [Theory]
    [InlineData(46, 14, 429, 151)]  // 구역 8개를 세 열로 놓은 카드
    [InlineData(46, 14, 429, 600)]  // 높이가 남아도 세로로 길게 늘리지 않음
    [InlineData(70, 13, 670, 300)]
    public void 상태판_카드의_칸은_정사각형에_가깝다(int bays, int levels, double width, double height)
    {
        var layout = ZoneGridLayout.Fit(bays, levels, width, height, 2, 64, fold: ZoneGridFold.Card(16));

        Assert.InRange(layout.CellHeight, layout.CellWidth / ZoneGridLayout.MaxWide, (layout.CellWidth + 0.5) * 1.3); // 0.5px 단위로 내리는 오차 허용
        Assert.True(layout.CellWidth >= 9, $"{layout.CellWidth}x{layout.CellHeight}");
        Assert.True(layout.TotalSize.Width <= width && layout.TotalSize.Height <= height, $"{layout.TotalSize}");
    }

    [Fact]
    public void 한_줄이든_접었든_모든_칸을_눌러_찾을_수_있다()
    {
        foreach (var layout in new[] { FitDetail(130, levels: 13), FitFolded() })
        {
            for (int bay = 1; bay <= 130; bay++)
            {
                for (int level = 0; level < 13; level++)
                {
                    var rect = layout.CellRect(bay, level);
                    Assert.Equal((bay - 1) * 13 + level, layout.HitTest(new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2)));
                }
            }
        }
    }

    [Fact]
    public void 접은_마지막_줄의_빈_자리는_칸이_없다()
    {
        var layout = FitFolded();
        var last = layout.CellRect(130, 0);

        Assert.Equal(2, layout.Bands);
        Assert.Equal(-1, layout.HitTest(new Point(last.Right + layout.CellWidth * 2, last.Y + 1)));
        Assert.Equal(-1, layout.HitTest(new Point(last.X, layout.BandTop(1) - 5)));
    }

    [Fact]
    public void 두_줄에_걸친_덩어리는_더_많이_들어간_줄에_표시한다()
    {
        var layout = FitFolded(); // 첫 줄은 1~80연

        Assert.Equal(80, layout.BaysPerBand);
        Assert.Equal(layout.CellsRect(81, 92, 0, 3), layout.CellsRect(79, 92, 0, 3));
    }
}
