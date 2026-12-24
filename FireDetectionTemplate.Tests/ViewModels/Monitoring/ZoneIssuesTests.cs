using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.ViewModels.Monitoring;

namespace FireDetectionTemplate.Tests.ViewModels.Monitoring;

public class ZoneIssuesTests
{
    // 32연 × 4단, 보드 2대 (001: 1~16연, 002: 17~32연)
    private static readonly ZoneConfig s_zone = new(1, "구역 1", DetectorKind.SmokeTemperature, 32, 4, 1, ["001", "002"]);

    private static DetectorCellView[] Cells(params DetectorCellView[] abnormal)
    {
        var cells = new DetectorCellView[s_zone.BayCount * s_zone.LevelCount];
        for (int i = 0; i < cells.Length; i++)
            cells[i] = new DetectorCellView(i / 4 + 1, i % 4, DetectorStatus.Normal, DetectorCause.None, 22, null, false);
        foreach (var cell in abnormal) cells[(cell.Bay - 1) * 4 + cell.Level] = cell;
        return cells;
    }

    private static DetectorCellView Cell(int bay, int level, DetectorStatus status, DetectorCause cause = DetectorCause.None, double? temperature = null, bool deviceOffline = false)
        => new(bay, level, status, cause, temperature, null, deviceOffline);

    private static DetectorCellView[] Board(int firstBay, DetectorStatus status, bool deviceOffline)
        => [.. from bay in Enumerable.Range(firstBay, 16) from level in Enumerable.Range(0, 4) select Cell(bay, level, status, deviceOffline: deviceOffline)];

    [Fact]
    public void 모두_정상이면_비어_있다()
    {
        Assert.Empty(ZoneIssues.Build(s_zone, Cells()));
        Assert.Empty(ZoneIssues.BuildCallouts(s_zone, Cells()));
    }

    [Fact]
    public void 급한_순서로_나열한다()
    {
        var cells = Cells([
            Cell(1, 0, DetectorStatus.Fault),
            Cell(2, 0, DetectorStatus.Offline),
            Cell(3, 0, DetectorStatus.Warning, DetectorCause.WarningTemperature, 48),
            Cell(4, 1, DetectorStatus.Alarm, DetectorCause.HighTemperature, 72),
            .. Board(17, DetectorStatus.Offline, deviceOffline: true)]);

        var issues = ZoneIssues.Build(s_zone, cells);

        Assert.Equal(["4연 1단", "3연 0단", "CRP 002", "1연 0단", "2연 0단"], issues.Select(i => i.Place));
        Assert.Equal(["72.0℃", "48.0℃", "64개", "고장", "두절"], issues.Select(i => i.ValueText));
        Assert.Equal(3 * 4 + 1, issues[0].CellIndex);
    }

    [Fact]
    public void 한_보드에_고장이_많으면_한_줄로_묶는다()
    {
        var few = ZoneIssues.Build(s_zone, Cells([.. Enumerable.Range(1, 5).Select(b => Cell(b, 0, DetectorStatus.Fault))]));
        var many = ZoneIssues.Build(s_zone, Cells([.. Enumerable.Range(1, 6).Select(b => Cell(b, 0, DetectorStatus.Fault))]));

        Assert.Equal(5, few.Count);
        Assert.Equal(("CRP 001", "6개"), (Assert.Single(many).Place, many[0].ValueText));
    }

    [Fact]
    public void 화재는_많아도_묶지_않는다()
        => Assert.Equal(64, ZoneIssues.Build(s_zone, Cells(Board(1, DetectorStatus.Alarm, false))).Count);

    [Fact]
    public void 연기_화재는_온도_대신_원인을_보여_준다()
    {
        var cells = Cells(Cell(5, 2, DetectorStatus.Alarm, DetectorCause.Smoke, 23));

        Assert.DoesNotContain("℃", ZoneIssues.Build(s_zone, cells)[0].ValueText);
        Assert.DoesNotContain("℃", ZoneIssues.BuildCallouts(s_zone, cells)[0].Text);
    }

    [Fact]
    public void 붙어_있는_화재는_한_표시에_가장_높은_온도로_묶는다()
    {
        var callouts = ZoneIssues.BuildCallouts(s_zone, Cells(
            Cell(21, 2, DetectorStatus.Alarm, DetectorCause.HighTemperature, 65),
            Cell(22, 3, DetectorStatus.Alarm, DetectorCause.HighTemperature, 72),
            Cell(30, 0, DetectorStatus.Alarm, DetectorCause.HighTemperature, 61)));

        Assert.Equal(["21~22연 2~3단 72.0℃", "30연 0단 61.0℃"], callouts.Select(c => c.Text));
    }

    [Fact]
    public void 두절은_격자_위에_표시하지_않고_목록에만_나온다()
    {
        var cells = Cells([
            .. Board(1, DetectorStatus.Offline, deviceOffline: true),
            Cell(3, 1, DetectorStatus.Alarm, DetectorCause.HighTemperature, 70, deviceOffline: true),
            Cell(20, 0, DetectorStatus.Offline),
            Cell(25, 2, DetectorStatus.Fault)]);

        Assert.Equal(["3연 1단 70.0℃", "25연 2단 고장"], ZoneIssues.BuildCallouts(s_zone, cells).Select(c => c.Text));
        Assert.Equal(["3연 1단", "CRP 001", "25연 2단", "20연 0단"], ZoneIssues.Build(s_zone, cells).Select(i => i.Place));
    }

    [Fact]
    public void 장비가_끊긴_화재_칸은_화재로_남는다()
    {
        var issue = Assert.Single(ZoneIssues.Build(s_zone, Cells(Cell(1, 0, DetectorStatus.Alarm, DetectorCause.HighTemperature, 70, deviceOffline: true))));

        Assert.Equal((DetectorStatus.Alarm, 0), (issue.Status, issue.Rank));
    }

    [Fact]
    public void 보드로_묶인_줄은_그_보드의_같은_상태_칸_모두에_해당한다()
    {
        var cells = Cells([Cell(2, 0, DetectorStatus.Alarm, DetectorCause.Smoke, 23), .. Board(17, DetectorStatus.Offline, deviceOffline: true)]);
        var issues = ZoneIssues.Build(s_zone, cells);
        var (fire, board) = (issues[0], issues[1]);

        Assert.Equal((null, 1), (fire.Board, board.Board));
        Assert.True(board.Covers(20 * 4 + 2, cells[20 * 4 + 2]));
        Assert.False(board.Covers(4, cells[4]));
        Assert.True(fire.Covers(4, cells[4]));
        Assert.False(fire.Covers(5, cells[5]));
    }

    [Theory]
    [InlineData(DetectorStatus.Alarm, DetectorCause.Smoke, "연기", "연기")]
    [InlineData(DetectorStatus.Alarm, DetectorCause.Gas, "가스", "가스")]
    [InlineData(DetectorStatus.Alarm, DetectorCause.HighTemperature | DetectorCause.Smoke, "72.4", "72")]
    [InlineData(DetectorStatus.Normal, DetectorCause.None, "72.4", "72")]
    [InlineData(DetectorStatus.Offline, DetectorCause.None, null, null)]
    public void 연기_화재_칸에는_온도_대신_원인을_쓴다(DetectorStatus status, DetectorCause cause, string? wide, string? narrow)
    {
        var cell = Cell(1, 0, status, cause, 72.4);

        Assert.Equal((wide, narrow), (ZoneMonitorViewModel.CellValue(cell, true), ZoneMonitorViewModel.CellValue(cell, false)));
    }

    [Theory]
    [InlineData(59, "방금")]
    [InlineData(60, "1분 전")]
    [InlineData(3600, "1시간 전")]
    [InlineData(86400 * 2, "2일 전")]
    public void 지난_시간을_짧게_쓴다(int seconds, string expected)
        => Assert.Equal(expected, IssueRow.AgoText(TimeSpan.FromSeconds(seconds)));
}
