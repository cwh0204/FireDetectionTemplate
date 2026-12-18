using System.Text;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Models.Storage;
using FireDetectionTemplate.Services.Communication.Protocols.Crp;
using FireDetectionTemplate.Services.Monitoring;
using static FireDetectionTemplate.Tests.TestSupport.ConfigSamples;

namespace FireDetectionTemplate.Tests.Services.Monitoring;

/// <summary>
/// 엔진의 1분 측정값 집계와 경보 정밀 기록. 구역 1: 32연 × 4단, 보드 001(1~16연)·002(17~32연).
/// </summary>
public class MonitoringStateEngineTelemetryTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    private readonly RecordingSampleSink _samples = new();
    private readonly MonitoringStateEngine _engine;

    public MonitoringStateEngineTelemetryTests()
    {
        _engine = new MonitoringStateEngine(new DetectorEvaluator(), _samples);
        var config = new MonitoringConfig([CrpChannel()], [Zone(1, "1라인", 32, 4, 1, "001", "002")], ThresholdSettings.Default);
        _engine.ApplyConfig(config, new CrpLocationMapper(config).Devices, T0);
    }

    private static ReceivedBatch Batch(string board, double seconds,
        params (int Bay, int Level, ReportedCondition Condition, double? Temperature)[] overrides)
    {
        int firstBay = board == "001" ? 1 : 17;
        var readings = new List<DetectorReading>();
        for (int bay = firstBay; bay < firstBay + 16; bay++)
        {
            for (int level = 0; level < 4; level++)
            {
                var o = overrides.FirstOrDefault(x => x.Bay == bay && x.Level == level);
                readings.Add(o.Bay == 0
                    ? new DetectorReading(new DetectorLocation(1, bay, level), 25.0, null, null, ReportedCondition.Normal)
                    : new DetectorReading(new DetectorLocation(1, bay, level), o.Temperature, null, null, o.Condition));
            }
        }

        var at = T0.AddSeconds(seconds);
        return new ReceivedBatch(1, board, 1, at, readings, 25.0, new RawFrame(1, "test", at, Encoding.ASCII.GetBytes("()")));
    }

    private static DetectorMinute Cell(TelemetryMinute minute, int bay, int level)
        => minute.Detectors.Single(d => d.Bay == bay && d.Level == level);

    // ------------------------------------------------------------------ 1분 측정값

    [Fact]
    public void 한_분_동안의_최고_온도와_수신_횟수를_남긴다()
    {
        _engine.Process(Batch("001", 1, (2, 0, ReportedCondition.Normal, 41.0)));
        _engine.Process(Batch("001", 20, (2, 0, ReportedCondition.Normal, 30.0))); // 마지막 값은 더 낮음

        var minute = _engine.CollectMinute(T0);

        Assert.Equal(T0, minute.Minute);
        var cell = Cell(minute, 2, 0);
        Assert.Equal((41.0, 2), (cell.MaxTemperature, cell.ReadingCount));
    }

    [Fact]
    public void 가장_나쁜_상태를_남긴다_화재가_주의보다_나쁘다()
    {
        _engine.Process(Batch("001", 1, (4, 1, ReportedCondition.Normal, 50.0)));        // 주의
        _engine.Process(Batch("001", 2, (4, 1, ReportedCondition.SmokeDetected, 26.0))); // 화재
        _engine.Process(Batch("001", 3, (4, 1, ReportedCondition.Fault, null)));         // 고장

        Assert.Equal(DetectorStatus.Alarm, Cell(_engine.CollectMinute(T0), 4, 1).WorstStatus);
    }

    [Theory]
    [InlineData(DetectorStatus.Alarm, DetectorStatus.Warning, DetectorStatus.Alarm)]
    [InlineData(DetectorStatus.Warning, DetectorStatus.Fault, DetectorStatus.Warning)]
    [InlineData(DetectorStatus.Offline, DetectorStatus.Fault, DetectorStatus.Fault)]
    [InlineData(DetectorStatus.Normal, DetectorStatus.Offline, DetectorStatus.Offline)]
    [InlineData(DetectorStatus.Unknown, DetectorStatus.Normal, DetectorStatus.Normal)]
    public void 상태_순서는_화재_주의_고장_두절_정상이다(DetectorStatus a, DetectorStatus b, DetectorStatus worse)
    {
        Assert.Equal(worse, StatusSeverity.Worse(a, b));
        Assert.Equal(worse, StatusSeverity.Worse(b, a));
    }

    [Fact]
    public void 받지_못한_칸은_만들지_않는다()
    {
        _engine.Process(Batch("001", 1)); // 1~16연만

        var minute = _engine.CollectMinute(T0);

        Assert.Equal(64, minute.Detectors.Count);
        Assert.All(minute.Detectors, d => Assert.InRange(d.Bay, 1, 16));
    }

    [Fact]
    public void 꺼내면_집계를_비우고_다음_1분은_새로_센다()
    {
        _engine.Process(Batch("001", 1, (2, 0, ReportedCondition.Normal, 41.0)));
        _engine.CollectMinute(T0);

        Assert.Empty(_engine.CollectMinute(T0.AddMinutes(1)).Detectors);

        _engine.Process(Batch("001", 125, (2, 0, ReportedCondition.Normal, 28.0)));
        var cell = Cell(_engine.CollectMinute(T0.AddMinutes(2)), 2, 0);
        Assert.Equal((28.0, 1), (cell.MaxTemperature, cell.ReadingCount));
    }

    [Fact]
    public void 온도를_보내지_않으면_최고_온도는_비운다()
    {
        _engine.Process(Batch("001", 1, (3, 0, ReportedCondition.Fault, null)));

        var cell = Cell(_engine.CollectMinute(T0), 3, 0);
        Assert.Null(cell.MaxTemperature);
        Assert.Equal(DetectorStatus.Fault, cell.WorstStatus);
    }

    [Fact]
    public void 구역_요약은_상태_수와_1분_최고_온도를_갖는다()
    {
        _engine.Process(Batch("001", 1, (2, 0, ReportedCondition.Normal, 41.0), (3, 0, ReportedCondition.SmokeDetected, 26.0)));
        _engine.Process(Batch("001", 30, (2, 0, ReportedCondition.Normal, 25.0), (3, 0, ReportedCondition.SmokeDetected, 26.0)));

        var zone = Assert.Single(_engine.CollectMinute(T0).Zones);

        Assert.Equal((1, "1라인", 128), (zone.ZoneId, zone.ZoneName, zone.DetectorCount));
        Assert.Equal(41.0, zone.MaxTemperature); // 지금은 25℃여도 1분 안의 최고값
        Assert.Equal((1, 63, 64), (zone.Alarm, zone.Normal, zone.Unknown));
        Assert.Equal(25.0 + 1.0 / 64, zone.AverageTemperature!.Value, 6); // 지금 값 기준 평균 (화재 칸 26℃ 포함)
    }

    // ------------------------------------------------------------------ 경보 정밀 기록

    [Fact]
    public void 화재_중인_칸은_매_수신값을_남기고_해제되는_값까지_남긴다()
    {
        _engine.Process(Batch("001", 1, (3, 0, ReportedCondition.SmokeDetected, 26.0)));
        _engine.Process(Batch("001", 2, (3, 0, ReportedCondition.SmokeDetected, 27.0)));
        _engine.Process(Batch("001", 3));  // 정상 복귀
        _engine.Process(Batch("001", 4));  // 정상이면 남기지 않음

        Assert.Equal(3, _samples.Items.Count);
        Assert.All(_samples.Items, s => Assert.Equal((1, 3, 0, "001"), (s.ZoneId, s.Bay, s.Level, s.SourceId)));
        Assert.Equal([DetectorStatus.Alarm, DetectorStatus.Alarm, DetectorStatus.Normal], _samples.Items.Select(s => s.Status));
        Assert.Equal(DetectorCause.Smoke, _samples.Items[2].Cause); // 해제 값에는 해제 전 원인
        Assert.Equal(T0.AddSeconds(2), _samples.Items[1].Time);
    }

    [Fact]
    public void 주의_중인_칸도_남기고_정상_칸은_남기지_않는다()
    {
        _engine.Process(Batch("001", 1, (5, 2, ReportedCondition.Normal, 50.0)));

        var sample = Assert.Single(_samples.Items);
        Assert.Equal((DetectorStatus.Warning, DetectorCause.WarningTemperature, 50.0), (sample.Status, sample.Cause, sample.Temperature));
    }

    private sealed class RecordingSampleSink : IAlarmSampleSink
    {
        public List<AlarmSample> Items { get; } = [];

        public void Add(in AlarmSample sample) => Items.Add(sample);
    }
}
