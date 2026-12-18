using System.Text;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Communication.Protocols.Crp;
using FireDetectionTemplate.Services.Monitoring;
using static FireDetectionTemplate.Tests.TestSupport.ConfigSamples;

namespace FireDetectionTemplate.Tests.Services.Monitoring;

/// <summary>
/// 구역 1: 32연 × 4단, 보드 001(1~16연)·002(17~32연), 채널 1 두절 판정 12초.
/// </summary>
public class MonitoringStateEngineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    private readonly MonitoringStateEngine _engine = new(new DetectorEvaluator());

    private static MonitoringConfig Config(ThresholdSettings? thresholds = null, int bays = 32, string name = "1라인")
        => new([CrpChannel()], [Zone(1, name, bays, 4, 1, "001", "002")], thresholds ?? ThresholdSettings.Default);

    private IReadOnlyList<MonitoringEvent> Apply(MonitoringConfig config, DateTimeOffset? now = null)
        => _engine.ApplyConfig(config, new CrpLocationMapper(config).Devices, now ?? T0);

    /// <summary>보드 하나가 맡은 칸 전부를 25℃ 정상으로 보내고, 일부 칸만 바꾼다.</summary>
    private static ReceivedBatch Batch(string board, double secondsFromStart,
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

        var at = T0.AddSeconds(secondsFromStart);
        return new ReceivedBatch(1, board, 1, at, readings, 25.0, new RawFrame(1, "test", at, Encoding.ASCII.GetBytes("()")));
    }

    private ZoneStatusSummary Summary() => Assert.Single(_engine.GetZoneSummaries());

    [Fact]
    public void 처음에는_모든_칸이_수신_전이다()
    {
        Assert.Empty(Apply(Config()));

        var summary = Summary();
        Assert.Equal(128, summary.Unknown);
        Assert.Equal(128, summary.Total);
    }

    [Fact]
    public void 요약의_평균과_최고_온도는_믿을_수_있는_칸만_센다()
    {
        Apply(Config());
        _engine.Process(Batch("001", 1, (2, 0, ReportedCondition.Normal, 40.0), (3, 0, ReportedCondition.Fault, null)));

        var summary = Summary();
        Assert.Equal(40.0, summary.MaxTemperature);
        Assert.Equal((62 * 25.0 + 40.0) / 63, summary.AverageTemperature!.Value, 6);
    }

    [Fact]
    public void 격자_버전은_크기가_바뀔_때만_바뀐다()
    {
        Apply(Config());
        long first = Summary().LayoutVersion;

        Apply(Config(name: "이름만 바꿈"));
        Assert.Equal(first, Summary().LayoutVersion);
        Assert.Equal("이름만 바꿈", Summary().ZoneName);

        Apply(Config(bays: 20));
        Assert.True(Summary().LayoutVersion > first);
    }

    [Fact]
    public void 정상_값을_받으면_이벤트_없이_정상이_된다()
    {
        Apply(Config());

        Assert.Empty(_engine.Process(Batch("001", 1)));

        var summary = Summary();
        Assert.Equal(64, summary.Normal);
        Assert.Equal(64, summary.Unknown);
        Assert.Equal(25.0, summary.AverageTemperature);
    }

    [Fact]
    public void 연기_감지는_화재_발생_한_건이고_같은_상태가_계속되면_다시_남기지_않는다()
    {
        Apply(Config());

        var raised = Assert.Single(_engine.Process(Batch("001", 1, (3, 2, ReportedCondition.SmokeDetected, 25.0))));
        Assert.Equal(MonitoringEventCategory.Alarm, raised.Category);
        Assert.Equal(MonitoringEventChange.Raised, raised.Change);
        Assert.Equal(DetectorCause.Smoke, raised.Cause);
        Assert.Equal("001", raised.SourceId);
        Assert.Equal("1라인", raised.ZoneName);
        Assert.Equal([new DetectorLocation(1, 3, 2)], raised.Locations);

        Assert.Empty(_engine.Process(Batch("001", 5, (3, 2, ReportedCondition.SmokeDetected, 25.0))));

        var cleared = Assert.Single(_engine.Process(Batch("001", 9)));
        Assert.Equal(MonitoringEventCategory.Alarm, cleared.Category);
        Assert.Equal(MonitoringEventChange.Cleared, cleared.Change);
        Assert.Equal(DetectorCause.Smoke, cleared.Cause); // 해제되기 전 원인
    }

    [Fact]
    public void 화재_원인이_더해지면_원인_변경_한_건()
    {
        Apply(Config());
        _engine.Process(Batch("001", 1, (3, 2, ReportedCondition.SmokeDetected, 25.0)));

        var changed = Assert.Single(_engine.Process(Batch("001", 5, (3, 2, ReportedCondition.SmokeDetected, 65.0))));

        Assert.Equal(MonitoringEventChange.Changed, changed.Change);
        Assert.Equal(DetectorCause.Smoke | DetectorCause.HighTemperature, changed.Cause);
        Assert.Equal(65.0, changed.Temperature);
    }

    [Fact]
    public void 화재에서_주의로_내려가면_화재_해제와_주의_발생()
    {
        Apply(Config());
        _engine.Process(Batch("001", 1, (3, 2, ReportedCondition.Normal, 65.0)));

        var events = _engine.Process(Batch("001", 5, (3, 2, ReportedCondition.Normal, 50.0)));

        Assert.Collection(events,
            e => Assert.Equal((MonitoringEventCategory.Alarm, MonitoringEventChange.Cleared), (e.Category, e.Change)),
            e => Assert.Equal((MonitoringEventCategory.Warning, MonitoringEventChange.Raised), (e.Category, e.Change)));
    }

    [Fact]
    public void 고장과_감지기_두절은_장비별로_묶어_한_건씩_남긴다()
    {
        Apply(Config());
        _engine.Process(Batch("001", 1));

        var events = _engine.Process(Batch("001", 5,
            (1, 0, ReportedCondition.Fault, null),
            (2, 0, ReportedCondition.Fault, null),
            (3, 0, ReportedCondition.Fault, null),
            (4, 1, ReportedCondition.Offline, null),
            (5, 1, ReportedCondition.Offline, null)));

        Assert.Equal(2, events.Count);
        var fault = Assert.Single(events, e => e.Category == MonitoringEventCategory.Fault);
        Assert.Equal(MonitoringEventChange.Raised, fault.Change);
        Assert.Equal(3, fault.Locations.Count);
        Assert.Equal("001", fault.SourceId);
        var offline = Assert.Single(events, e => e.Category == MonitoringEventCategory.DetectorOffline);
        Assert.Equal(2, offline.Locations.Count);

        var recovered = _engine.Process(Batch("001", 9));
        Assert.Equal(2, recovered.Count);
        Assert.All(recovered, e => Assert.Equal(MonitoringEventChange.Cleared, e.Change));
        Assert.Equal(3, recovered.Single(e => e.Category == MonitoringEventCategory.Fault).Locations.Count);
    }

    [Fact]
    public void 화재가_묶음_이벤트보다_먼저_나온다()
    {
        Apply(Config());

        var events = _engine.Process(Batch("001", 1,
            (1, 0, ReportedCondition.Fault, null),
            (9, 3, ReportedCondition.SmokeDetected, 25.0)));

        Assert.Equal(MonitoringEventCategory.Alarm, events[0].Category);
        Assert.Equal(MonitoringEventCategory.Fault, events[1].Category);
    }

    [Fact]
    public void 리셋중_값은_직전_화재를_유지한다()
    {
        Apply(Config());
        _engine.Process(Batch("001", 1, (3, 2, ReportedCondition.SmokeDetected, 25.0)));

        Assert.Empty(_engine.Process(Batch("001", 5, (3, 2, ReportedCondition.Transient, null))));
        Assert.Equal(1, Summary().Alarm);
    }

    [Fact]
    public void 구역_평균_대비_편차가_크면_주의()
    {
        Apply(Config());
        _engine.Process(Batch("001", 1));

        var warning = Assert.Single(_engine.Process(Batch("001", 5, (8, 1, ReportedCondition.Normal, 36.0))));

        Assert.Equal(MonitoringEventCategory.Warning, warning.Category);
        Assert.Equal(DetectorCause.DeltaTemperature, warning.Cause);
        Assert.Equal(25.0, warning.ZoneAverage); // 이 프레임을 반영하기 전 평균
    }

    [Fact]
    public void 유효_온도가_5개_미만인_구역은_편차_판정을_하지_않는다()
    {
        var config = new MonitoringConfig([CrpChannel()], [Zone(1, "작은 구역", 2, 2, 1, "001")], ThresholdSettings.Default);
        Apply(config);
        var readings = new[]
        {
            new DetectorReading(new DetectorLocation(1, 1, 0), 25.0, null, null, ReportedCondition.Normal),
            new DetectorReading(new DetectorLocation(1, 1, 1), 25.0, null, null, ReportedCondition.Normal),
            new DetectorReading(new DetectorLocation(1, 2, 0), 25.0, null, null, ReportedCondition.Normal),
            new DetectorReading(new DetectorLocation(1, 2, 1), 40.0, null, null, ReportedCondition.Normal),
        };

        _engine.Process(new ReceivedBatch(1, "001", 1, T0, readings, null, new RawFrame(1, "t", T0, [])));
        var events = _engine.Process(new ReceivedBatch(1, "001", 1, T0.AddSeconds(4), readings, null, new RawFrame(1, "t", T0, [])));

        Assert.Empty(events);
        Assert.Equal(4, Summary().Normal);
    }

    [Fact]
    public void 범위_밖_위치와_모르는_구역의_값은_무시한다()
    {
        Apply(Config());
        var outside = new[]
        {
            new DetectorReading(new DetectorLocation(1, 33, 0), 25.0, null, null, ReportedCondition.SmokeDetected),
            new DetectorReading(new DetectorLocation(1, 1, 4), 25.0, null, null, ReportedCondition.SmokeDetected),
            new DetectorReading(new DetectorLocation(2, 1, 0), 25.0, null, null, ReportedCondition.SmokeDetected),
        };

        Assert.Empty(_engine.Process(new ReceivedBatch(1, "001", 1, T0, outside, null, new RawFrame(1, "t", T0, []))));
        Assert.Empty(_engine.Process(new ReceivedBatch(1, "001", 9, T0, outside, null, new RawFrame(1, "t", T0, []))));
        Assert.Equal(128, Summary().Unknown);
    }

    // ------------------------------------------------------------------ 장비 통신 두절

    [Fact]
    public void 두절_판정_시간과_정확히_같으면_아직_두절이_아니다()
    {
        Apply(Config());
        _engine.Process(Batch("001", 0));
        _engine.Process(Batch("002", 0));

        Assert.Empty(_engine.CheckDevices(T0.AddSeconds(12)));

        var events = _engine.CheckDevices(T0.AddSeconds(12.001));
        Assert.Equal(2, events.Count);
        Assert.All(events, e => Assert.Equal((MonitoringEventCategory.DeviceOffline, MonitoringEventChange.Raised), (e.Category, e.Change)));
    }

    [Fact]
    public void 시작_후_한_번도_못_받은_장비도_두절로_판정한다()
    {
        Apply(Config());
        _engine.Process(Batch("001", 5));

        var offline = Assert.Single(_engine.CheckDevices(T0.AddSeconds(12.5)));
        Assert.Equal("002", offline.SourceId);
        Assert.Contains("17~32연", offline.Detail);
        Assert.Contains("시작 후", offline.Detail);

        var later = Assert.Single(_engine.CheckDevices(T0.AddSeconds(17.5)));
        Assert.Equal("001", later.SourceId);
        Assert.DoesNotContain("시작 후", later.Detail);

        Assert.Empty(_engine.CheckDevices(T0.AddSeconds(30))); // 이미 두절이면 다시 남기지 않음
        Assert.Equal((2, 2), _engine.DeviceCounts);
    }

    [Fact]
    public void 두절_중인_장비가_설정에서_빠지면_해제로_남긴다()
    {
        Apply(Config());
        _engine.CheckDevices(T0.AddSeconds(13)); // 001·002 모두 두절

        var events = Apply(new MonitoringConfig([CrpChannel()], [Zone(1, "1라인", 16, 4, 1, "001")], ThresholdSettings.Default), T0.AddSeconds(20));

        var cleared = events.Where(e => e.Category == MonitoringEventCategory.DeviceOffline).ToList();
        Assert.Equal(["001", "002"], cleared.Select(e => e.SourceId).Order());
        Assert.All(cleared, e => Assert.Equal(MonitoringEventChange.Cleared, e.Change));
        Assert.All(cleared, e => Assert.Contains("설정 변경", e.Detail));
    }

    [Fact]
    public void 두절_중인_장비가_그대로_남으면_해제하지_않는다()
    {
        Apply(Config());
        _engine.CheckDevices(T0.AddSeconds(13));

        var events = Apply(Config(name: "이름만 바꿈"), T0.AddSeconds(20));

        Assert.DoesNotContain(events, e => e.Category == MonitoringEventCategory.DeviceOffline);
    }

    [Fact]
    public void 두절된_장비의_칸은_두절로_보이고_다시_받으면_복구_한_건()
    {
        Apply(Config());
        _engine.Process(Batch("001", 0));
        _engine.Process(Batch("002", 0));
        _engine.CheckDevices(T0.AddSeconds(13));
        Assert.Equal(128, Summary().Offline);

        var events = _engine.Process(Batch("001", 14));

        var restored = Assert.Single(events);
        Assert.Equal((MonitoringEventCategory.DeviceOffline, MonitoringEventChange.Cleared), (restored.Category, restored.Change));
        Assert.Equal("001", restored.SourceId);
        var summary = Summary();
        Assert.Equal(64, summary.Normal);
        Assert.Equal(64, summary.Offline);
    }

    [Fact]
    public void 장비가_끊겨도_화재였던_칸은_화재로_남는다()
    {
        Apply(Config());
        _engine.Process(Batch("001", 0, (3, 2, ReportedCondition.SmokeDetected, 25.0)));

        var events = _engine.CheckDevices(T0.AddSeconds(13));
        Assert.DoesNotContain(events, e => e.Category == MonitoringEventCategory.Alarm); // 두절로 화재를 해제하지 않음

        Assert.Equal(1, Summary().Alarm);
        var cells = new List<DetectorCellView>();
        _engine.CopyChanges(1, 0, cells);
        var fire = cells.Single(c => c.Bay == 3 && c.Level == 2);
        Assert.Equal(DetectorStatus.Alarm, fire.Status);
        Assert.True(fire.DeviceOffline);
        Assert.Equal(DetectorStatus.Offline, cells.Single(c => c.Bay == 3 && c.Level == 1).Status);
    }

    [Fact]
    public void 두절된_장비의_온도는_구역_평균에서_뺀다()
    {
        Apply(Config());
        _engine.Process(Batch("001", 0));
        _engine.Process(Batch("002", 10, (17, 0, ReportedCondition.Normal, 35.0)));
        _engine.CheckDevices(T0.AddSeconds(13)); // 001만 두절

        Assert.Equal((25.0 * 63 + 35.0) / 64, Summary().AverageTemperature!.Value, 6);
    }

    [Fact]
    public void 사용_안_하는_채널의_장비는_두절_감시를_하지_않는다()
    {
        var config = Config() with { Channels = [CrpChannel(enabled: false)] };
        Apply(config);

        Assert.Empty(_engine.CheckDevices(T0.AddMinutes(10)));
        Assert.Equal((0, 0), _engine.DeviceCounts);
    }

    // ------------------------------------------------------------------ 설정 변경

    [Fact]
    public void 임계치를_바꾸면_다음_수신을_기다리지_않고_다시_판정한다()
    {
        Apply(Config());
        _engine.Process(Batch("001", 0, (3, 2, ReportedCondition.Normal, 50.0)));
        Assert.Equal(1, Summary().Warning);

        var events = Apply(Config(new ThresholdSettings(60, 55, 30)));

        var cleared = Assert.Single(events);
        Assert.Equal((MonitoringEventCategory.Warning, MonitoringEventChange.Cleared), (cleared.Category, cleared.Change));
        Assert.Equal("임계치 변경", cleared.Detail);
        Assert.Equal(0, Summary().Warning);
    }

    [Fact]
    public void 임계치를_낮추면_바로_화재가_된다()
    {
        Apply(Config());
        _engine.Process(Batch("001", 0, (3, 2, ReportedCondition.Normal, 50.0)));

        var events = Apply(Config(new ThresholdSettings(48, 40, 10)));

        Assert.Contains(events, e => e.Category == MonitoringEventCategory.Alarm && e.Change == MonitoringEventChange.Raised);
        Assert.Equal(1, Summary().Alarm);
    }

    [Fact]
    public void 이름만_바꾸면_상태를_유지한다()
    {
        Apply(Config());
        _engine.Process(Batch("001", 0, (3, 2, ReportedCondition.SmokeDetected, 25.0)));

        Assert.Empty(Apply(Config(name: "A라인")));

        var summary = Summary();
        Assert.Equal("A라인", summary.ZoneName);
        Assert.Equal(1, summary.Alarm);
    }

    [Fact]
    public void 구역_크기를_바꾸면_진행_중인_상태를_해제하고_수신_전으로_만든다()
    {
        Apply(Config());
        _engine.Process(Batch("001", 0, (3, 2, ReportedCondition.SmokeDetected, 25.0), (1, 0, ReportedCondition.Fault, null)));

        var events = Apply(Config(bays: 30));

        Assert.Contains(events, e => e.Category == MonitoringEventCategory.Alarm && e.Change == MonitoringEventChange.Cleared && e.Detail == "설정 변경");
        Assert.Contains(events, e => e.Category == MonitoringEventCategory.Fault && e.Change == MonitoringEventChange.Cleared);
        var summary = Summary();
        Assert.Equal(120, summary.Unknown);
        Assert.Equal(120, summary.Total);
    }

    [Fact]
    public void 구역을_지우면_진행_중인_화재를_해제로_남긴다()
    {
        Apply(Config());
        _engine.Process(Batch("001", 0, (3, 2, ReportedCondition.SmokeDetected, 25.0)));

        var events = Apply(new MonitoringConfig([CrpChannel()], [], ThresholdSettings.Default));

        var cleared = Assert.Single(events);
        Assert.Equal("구역 삭제", cleared.Detail);
        Assert.Empty(_engine.GetZoneSummaries());
        Assert.Equal(-1, _engine.CopyChanges(1, 0, new List<DetectorCellView>()));
    }

    [Fact]
    public void 설정이_그대로면_장비의_마지막_수신_시각을_이어간다()
    {
        Apply(Config());
        _engine.Process(Batch("001", 10));
        _engine.Process(Batch("002", 10));

        Apply(Config(name: "A라인"), T0.AddSeconds(15));

        Assert.Empty(_engine.CheckDevices(T0.AddSeconds(22)));
        Assert.Equal(2, _engine.CheckDevices(T0.AddSeconds(22.5)).Count);
    }

    // ------------------------------------------------------------------ 화면 읽기

    [Fact]
    public void 바뀐_칸만_가져간다()
    {
        Apply(Config());
        var all = new List<DetectorCellView>();
        long version = _engine.CopyChanges(1, 0, all);
        Assert.Equal(128, all.Count);

        _engine.Process(Batch("001", 0));
        var changed = new List<DetectorCellView>();
        version = _engine.CopyChanges(1, version, changed);
        Assert.Equal(64, changed.Count);
        Assert.All(changed, c => Assert.InRange(c.Bay, 1, 16));
        Assert.All(changed, c => Assert.Equal(DetectorStatus.Normal, c.Status));

        var none = new List<DetectorCellView>();
        Assert.Equal(version, _engine.CopyChanges(1, version, none));
        Assert.Empty(none);
    }
}
