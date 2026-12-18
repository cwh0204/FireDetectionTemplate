using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Communication.Protocols;
using FireDetectionTemplate.Services.Communication.Protocols.Crp;
using FireDetectionTemplate.Tests.TestSupport;

namespace FireDetectionTemplate.Tests.Services.Communication;

/// <summary>
/// ConfigSamples.TwoLines: 1라인 70연×13단 (보드 001~005), 2라인 54연×13단 (보드 101~104), 채널 1
/// </summary>
public class CrpLocationMapperTests
{
    private static readonly RawFrame Raw = new(1, "test", DateTimeOffset.UnixEpoch, []);
    private readonly CrpLocationMapper _mapper = new(ConfigSamples.TwoLines());

    private static DeviceMessage Message(string boardId, params (int Bay, int Level)[] points)
        => new(
            boardId,
            16,
            16,
            points.Select((p, i) => new PointReading(i, p.Bay, p.Level, 23.5, null, null, ReportedCondition.Normal)).ToList(),
            0,
            null,
            Raw);

    private DetectorLocation MapOne(string boardId, int localBay, int level)
    {
        var result = _mapper.Map(1, Message(boardId, (localBay, level)));
        Assert.Equal(0, result.OutsideCount);
        return Assert.Single(result.Readings).Location;
    }

    [Fact]
    public void 장비_목록은_보드마다_맡는_연_범위를_갖는다()
    {
        var devices = _mapper.Devices;

        Assert.Equal(9, devices.Count);
        Assert.Equal(new DeviceCoverage(1, "001", 1, 1, 16, 0, 12), devices[0]);
        Assert.Equal(new DeviceCoverage(1, "005", 1, 65, 70, 0, 12), devices[4]);
        Assert.Equal(new DeviceCoverage(1, "104", 2, 49, 54, 0, 12), devices[8]);
    }

    [Fact]
    public void 첫_보드의_첫_칸은_1연_0단()
    {
        Assert.Equal(new DetectorLocation(1, 1, 0), MapOne("001", 1, 0));
    }

    [Fact]
    public void 보드_경계_16연과_17연()
    {
        Assert.Equal(new DetectorLocation(1, 16, 0), MapOne("001", 16, 0));
        Assert.Equal(new DetectorLocation(1, 17, 0), MapOne("002", 1, 0));
        Assert.Equal(new DetectorLocation(1, 32, 12), MapOne("002", 16, 12));
    }

    [Fact]
    public void 다른_구역의_보드는_그_구역으로()
    {
        Assert.Equal(new DetectorLocation(2, 1, 0), MapOne("101", 1, 0));
        Assert.Equal(new DetectorLocation(2, 54, 12), MapOne("104", 6, 12)); // 49~54연
    }

    [Fact]
    public void 마지막_보드의_연_범위_끝()
    {
        // 5번째 보드(005)는 65~70연만 맡는다
        Assert.Equal(new DetectorLocation(1, 70, 12), MapOne("005", 6, 12));

        var result = _mapper.Map(1, Message("005", (6, 0), (7, 0), (16, 0)));

        Assert.Single(result.Readings);
        Assert.Equal(2, result.OutsideCount);
    }

    [Fact]
    public void 구역_단_수를_넘는_칸은_버린다()
    {
        var result = _mapper.Map(1, Message("001", (1, 12), (1, 13), (1, 15)));

        Assert.Equal([12], result.Readings.Select(r => r.Location.Level));
        Assert.Equal(2, result.OutsideCount);
        Assert.Equal(1, result.ZoneId);
    }

    [Fact]
    public void 보드_범위를_벗어난_장비_칸은_버린다()
    {
        var result = _mapper.Map(1, Message("001", (0, 0), (17, 0), (1, -1)));

        Assert.Empty(result.Readings);
        Assert.Equal(3, result.OutsideCount);
    }

    [Fact]
    public void 위치가_없는_칸은_버린다()
    {
        var message = Message("001") with
        {
            Points = [new PointReading(0, null, null, 20, null, null, ReportedCondition.Normal)],
        };

        Assert.Equal(1, _mapper.Map(1, message).OutsideCount);
    }

    [Fact]
    public void 등록되지_않은_보드는_모른다()
    {
        var result = _mapper.Map(1, Message("009", (1, 0)));

        Assert.False(result.IsKnownSource);
        Assert.Empty(result.Readings);
    }

    [Fact]
    public void 같은_보드_ID라도_다른_채널이면_모른다()
    {
        Assert.False(_mapper.Map(2, Message("001", (1, 0))).IsKnownSource);
    }

    [Fact]
    public void 측정값과_상태를_그대로_넘긴다()
    {
        var message = Message("001") with
        {
            Points = [new PointReading(0, 3, 4, 61.5, null, null, ReportedCondition.SmokeDetected)],
        };

        var reading = Assert.Single(_mapper.Map(1, message).Readings);

        Assert.Equal(new DetectorLocation(1, 3, 4), reading.Location);
        Assert.Equal(61.5, reading.Temperature);
        Assert.Equal(ReportedCondition.SmokeDetected, reading.Condition);
    }

    [Fact]
    public void 설정이_바뀌면_새_매핑에_반영된다()
    {
        var changed = ConfigSamples.TwoLines() with
        {
            Zones = [ConfigSamples.Zone(3, "3라인", 16, 16, 1, "201")],
        };
        var mapper = new CrpLocationMapper(changed);

        Assert.Equal(1, mapper.BoardCount);
        Assert.False(mapper.Map(1, Message("001", (1, 0))).IsKnownSource);
        Assert.Equal(new DetectorLocation(3, 16, 15), mapper.Map(1, Message("201", (16, 15))).Readings[0].Location);
    }

    [Fact]
    public void 파서_결과와_함께_쓰면_16x13_프레임이_모두_구역에_들어간다()
    {
        var parsed = new CrpFrameParser().Parse(Raw with { Bytes = CrpFrames.Bytes(CrpFrames.Build("002", 16, 13)) });

        var result = _mapper.Map(1, parsed.Message!);

        Assert.Equal(208, result.Readings.Count);
        Assert.Equal(0, result.OutsideCount);
        Assert.Equal(new DetectorLocation(1, 17, 0), result.Readings[0].Location);
        Assert.Equal(new DetectorLocation(1, 32, 12), result.Readings[^1].Location);
    }

    [Fact]
    public void 삼종_구역은_CRP_매핑에_넣지_않는다()
    {
        var config = new MonitoringConfig(
            [ConfigSamples.CrpChannel()],
            [new ZoneConfig(1, "3종", DetectorKind.SmokeTemperatureGas, 16, 16, 1, ["001"])],
            ThresholdSettings.Default);

        Assert.Equal(0, new CrpLocationMapper(config).BoardCount);
    }
}
