using System.Text;
using CrpSimulator;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Communication.Protocols;
using FireDetectionTemplate.Services.Communication.Protocols.Crp;
using FireDetectionTemplate.Services.Configuration;

namespace FireDetectionTemplate.Tests.Tools.CrpSimulator;

public class SimLayoutTests
{
    private static readonly MonitoringConfig DefaultConfig = new(
        [new ChannelConfig(1, "CRP 수신", TransportKind.TcpServer, ProtocolKind.Crp, 5000, null, null, null, 12, true)],
        [],
        ThresholdSettings.Default);

    [Fact]
    public void scale_프로필은_6구역_감지기_5560개_보드_28대다()
    {
        var profile = SimulatorProfile.Scale;
        var layout = new SimLayout(profile);

        Assert.Equal(6, profile.Zones.Count);
        Assert.Equal(5560, profile.DetectorCount);
        Assert.Equal(28, layout.Boards.Count);
        Assert.Equal(28, layout.Boards.Select(b => b.BoardId).Distinct().Count());
        Assert.Equal(5560, layout.Boards.Sum(b => b.PointCount));
    }

    [Fact]
    public void small_프로필은_1구역_70연_13단_보드_5대다()
    {
        var layout = new SimLayout(SimulatorProfile.Small);

        Assert.Equal(910, SimulatorProfile.Small.DetectorCount);
        Assert.Equal(["101", "102", "103", "104", "105"], layout.Boards.Select(b => b.BoardId));
    }

    [Fact]
    public void 보드는_16연씩_맡고_마지막_보드는_남은_연만_맡는다()
    {
        var layout = new SimLayout(SimulatorProfile.Small);

        Assert.Equal([1, 17, 33, 49, 65], layout.Boards.Select(b => b.FirstBay));
        Assert.Equal([16, 16, 16, 16, 6], layout.Boards.Select(b => b.BayCount));
    }

    [Theory]
    [InlineData(1, 1, 0, "101", 1, 0)]
    [InlineData(1, 16, 12, "101", 16, 207)]
    [InlineData(1, 17, 0, "102", 1, 0)]
    [InlineData(1, 70, 12, "105", 6, 77)]
    [InlineData(6, 60, 15, "604", 12, 191)]
    public void 구역_연_단을_보드와_칸_번호로_바꾼다(int zone, int bay, int level, string boardId, int localBay, int pointIndex)
    {
        var layout = new SimLayout(SimulatorProfile.Scale);

        Assert.True(layout.TryLocate(zone, bay, level, out var address, out _));
        Assert.Equal(boardId, address.Board.BoardId);
        Assert.Equal(localBay, address.LocalBay);
        Assert.Equal(level, address.Level);
        Assert.Equal(pointIndex, address.PointIndex);
    }

    [Theory]
    [InlineData(0, 1, 0)]
    [InlineData(7, 1, 0)]
    [InlineData(1, 0, 0)]
    [InlineData(1, 71, 0)]
    [InlineData(1, 1, -1)]
    [InlineData(1, 1, 13)]
    [InlineData(5, 1, 16)]
    public void 범위를_벗어난_위치는_거부한다(int zone, int bay, int level)
    {
        var layout = new SimLayout(SimulatorProfile.Scale);

        Assert.False(layout.TryLocate(zone, bay, level, out _, out string error));
        Assert.NotEmpty(error);
    }

    [Theory]
    [InlineData("small")]
    [InlineData("scale")]
    public void 프로필을_앱_설정으로_바꾸면_저장_전_검사를_통과한다(string name)
    {
        var config = SimulatorProfile.Find(name)!.ToConfig(DefaultConfig, 5000);

        Assert.Empty(MonitoringConfigValidator.Validate(config));
        var channel = Assert.Single(config.Channels);
        Assert.Equal(1, channel.Id); // 기존 CRP 채널을 다시 씀
        Assert.All(config.Zones, z => Assert.Equal(1, z.ChannelId));
    }

    [Fact]
    public void 기존_CRP_채널이_없으면_새_채널을_만들고_구역이_그_채널을_가리킨다()
    {
        var config = SimulatorProfile.Small.ToConfig(MonitoringConfig.Empty, 5100);

        var channel = Assert.Single(config.Channels);
        Assert.True(channel.Id < 0);
        Assert.Equal(5100, channel.Port);
        Assert.All(config.Zones, z => Assert.Equal(channel.Id, z.ChannelId));
        Assert.Empty(MonitoringConfigValidator.Validate(config));
    }

    [Fact]
    public void 모든_보드의_프레임이_앱에서_5560칸_전부_겹치지_않고_범위_안으로_매핑된다()
    {
        var (layout, boards, mapper) = CreateScale();
        var parser = new CrpFrameParser();
        var locations = new HashSet<DetectorLocation>();

        foreach (var board in boards)
        {
            var message = Parse(parser, board.BuildFrame());
            var result = mapper.Map(1, message);

            Assert.Equal(board.Board.ZoneNumber, result.ZoneId);
            Assert.Equal(0, result.OutsideCount);
            Assert.Equal(board.Board.PointCount, result.Readings.Count);
            foreach (var reading in result.Readings)
            {
                Assert.True(locations.Add(reading.Location), $"{reading.Location} 중복");
            }
        }

        Assert.Equal(5560, locations.Count);
        Assert.Equal(layout.Profile.DetectorCount, locations.Count);
    }

    [Fact]
    public void 구역_연_단으로_넣은_연기_감지가_앱에서_같은_위치로_나온다()
    {
        var (layout, boards, mapper) = CreateScale();
        Assert.True(layout.TryLocate(3, 17, 5, out var address, out _));
        var board = boards.Single(b => b.Board == address.Board);

        board.SetPoint(address.PointIndex, 1, null);
        var result = mapper.Map(1, Parse(new CrpFrameParser(), board.BuildFrame()));

        var smoke = Assert.Single(result.Readings, r => r.Condition == ReportedCondition.SmokeDetected);
        Assert.Equal(new DetectorLocation(3, 17, 5), smoke.Location);
    }

    private static (SimLayout Layout, List<FakeCrpBoard> Boards, CrpLocationMapper Mapper) CreateScale()
    {
        var profile = SimulatorProfile.Scale;
        var layout = new SimLayout(profile);
        var boards = layout.Boards.Select((b, i) => new FakeCrpBoard(b, "127.0.0.1", 1, TimeSpan.FromSeconds(4), false, i)).ToList();

        // 저장소가 id를 발급한 것처럼 구역 id를 프로필 순서(1부터)로 매긴다.
        var config = profile.ToConfig(DefaultConfig, 5000);
        config = config with { Zones = config.Zones.Select((z, i) => z with { Id = i + 1 }).ToList() };

        return (layout, boards, new CrpLocationMapper(config));
    }

    private static DeviceMessage Parse(CrpFrameParser parser, string frame)
    {
        var result = parser.Parse(new RawFrame(1, "test", DateTimeOffset.UnixEpoch, Encoding.ASCII.GetBytes(frame)));
        Assert.Equal(FrameParseStatus.Data, result.Status);
        return result.Message!;
    }
}
