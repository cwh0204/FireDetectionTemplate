using System.Text;
using CrpSimulator;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Communication.Protocols.Crp;

namespace FireDetectionTemplate.Tests.Tools.CrpSimulator;

public class SimulatorCommandsTests
{
    private readonly SimLayout _layout = new(SimulatorProfile.Small);
    private readonly List<FakeCrpBoard> _boards;
    private readonly SimulatorCommands _commands;

    public SimulatorCommandsTests()
    {
        _boards = _layout.Boards.Select((b, i) => new FakeCrpBoard(b, "127.0.0.1", 1, TimeSpan.FromSeconds(4), false, i)).ToList();
        _commands = new SimulatorCommands(_layout, _boards);
    }

    private FakeCrpBoard Board(string id) => _boards.Single(b => b.Board.BoardId == id);

    /// <summary>보드가 지금 보낼 프레임을 앱 파서로 읽어 칸 하나의 상태를 돌려준다.</summary>
    private PointReading ReadPoint(string boardId, int pointIndex)
    {
        var result = new CrpFrameParser().Parse(new RawFrame(1, "t", DateTimeOffset.UnixEpoch, Encoding.ASCII.GetBytes(Board(boardId).BuildFrame())));
        return result.Message!.Points.Single(p => p.Index == pointIndex);
    }

    [Fact]
    public void smoke는_해당_칸을_연기_감지로_보낸다()
    {
        string output = _commands.Execute("smoke 1 17 3");

        Assert.Contains("보드 102", output);
        Assert.Equal(ReportedCondition.SmokeDetected, ReadPoint("102", 3).Condition);
        Assert.Equal(1, Board("102").OverrideCount);
    }

    [Fact]
    public void heat는_온도를_고정하고_정상_상태로_보낸다()
    {
        _commands.Execute("heat 1 70 12 65.5");

        var point = ReadPoint("105", 77);
        Assert.Equal(ReportedCondition.Normal, point.Condition);
        Assert.Equal(65.5, point.Temperature!.Value, 3);
    }

    [Theory]
    [InlineData("fault 1 1 0", ReportedCondition.Fault)]
    [InlineData("fault 1 1 0 8", ReportedCondition.Fault)]
    [InlineData("offline 1 1 0", ReportedCondition.Offline)]
    [InlineData("reset 1 1 0", ReportedCondition.Transient)]
    [InlineData("code 1 1 0 2", ReportedCondition.GasDetected)]
    public void 상태_명령은_해당_코드로_보낸다(string command, ReportedCondition expected)
    {
        _commands.Execute(command);

        Assert.Equal(expected, ReadPoint("101", 0).Condition);
    }

    [Fact]
    public void clear는_한_칸만_clear_all은_전부_되돌린다()
    {
        _commands.Execute("smoke 1 1 0");
        _commands.Execute("smoke 1 1 1");
        _commands.Execute("smoke 1 20 0");

        _commands.Execute("clear 1 1 0");
        Assert.Equal(ReportedCondition.Normal, ReadPoint("101", 0).Condition);
        Assert.Equal(ReportedCondition.SmokeDetected, ReadPoint("101", 1).Condition);

        _commands.Execute("clear all");
        Assert.All(_boards, b => Assert.Equal(0, b.OverrideCount));
    }

    [Theory]
    [InlineData("smoke 1 71 0", "연은 1~70")]
    [InlineData("smoke 1 1 13", "단은 0~12")]
    [InlineData("smoke 2 1 0", "구역 번호는 1~1")]
    [InlineData("smoke 1 a 0", "숫자로")]
    [InlineData("smoke 1 1", "사용법")]
    [InlineData("heat 1 1 0 120", "0~99.9")]
    [InlineData("heat 1 1 0", "사용법")]
    [InlineData("fault 1 1 0 3", "6~9")]
    [InlineData("code 1 1 0 10", "사용법")]
    [InlineData("drop 999 10", "보드 999는 없습니다")]
    [InlineData("drop 101 0", "사용법")]
    [InlineData("silent 101", "사용법")]
    [InlineData("garbage", "사용법")]
    [InlineData("boom", "알 수 없는 명령")]
    public void 잘못된_입력은_이유를_알려주고_아무것도_바꾸지_않는다(string command, string expected)
    {
        string output = _commands.Execute(command);

        Assert.Contains(expected, output);
        Assert.All(_boards, b => Assert.Equal(0, b.OverrideCount));
    }

    [Fact]
    public void silent는_송신을_멈추고_0초로_다시_시작한다()
    {
        _commands.Execute("silent 103 30");
        Assert.True(Board("103").Silent);

        _commands.Execute("silent 103 0");
        Assert.False(Board("103").Silent);
    }

    [Fact]
    public void status는_모든_보드를_보여준다()
    {
        string output = _commands.Execute("status");

        Assert.Contains("보드 5대 중 0대 연결", output);
        foreach (var id in new[] { "101", "102", "103", "104", "105" })
        {
            Assert.Contains(id, output);
        }
    }

    [Fact]
    public void 리셋_명령에_응답하고_연기는_풀리지만_고정한_온도는_남는다()
    {
        _commands.Execute("smoke 1 17 3");
        _commands.Execute("heat 1 17 4 70");

        Assert.Equal("(102RSR0103)", Board("102").HandleCommand("[102RSR0103]"));
        Assert.Equal("(102RSR0104)", Board("102").HandleCommand("[102RSR0104]"));

        Assert.Equal(ReportedCondition.Transient, ReadPoint("102", 3).Condition);
        Assert.Equal(1, Board("102").OverrideCount); // 온도만 남음
    }

    [Theory]
    [InlineData("[101RSR0103]")] // 다른 보드
    [InlineData("[102RSR1703]")] // 17연
    [InlineData("[102RSR0113]")] // 13단 (0~12)
    [InlineData("[102RSR01]")]
    [InlineData("[102RSTA]")]
    public void 모르는_명령에는_응답하지_않는다(string command)
        => Assert.Null(Board("102").HandleCommand(command));

    [Fact]
    public void 송신을_멈춘_보드는_리셋에도_응답하지_않는다()
    {
        _commands.Execute("silent 102 30");

        Assert.Null(Board("102").HandleCommand("[102RSR0103]"));
    }

    [Fact]
    public void 빈_입력은_아무것도_하지_않는다()
    {
        Assert.Equal(string.Empty, _commands.Execute("   "));
    }
}
