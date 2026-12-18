using FireDetectionTemplate.Models.Alarms;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Alarms;
using FireDetectionTemplate.Services.Configuration;
using FireDetectionTemplate.Tests.TestSupport;
using Microsoft.Extensions.Logging;
using static FireDetectionTemplate.Tests.TestSupport.ConfigSamples;

namespace FireDetectionTemplate.Tests.Services.Alarms;

/// <summary>
/// 구역 1 "1라인"(채널 1 "CRP 수신"), 구역 2 "2라인"(같은 채널).
/// </summary>
public class AlarmServiceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeBuzzer _buzzer = new();
    private readonly FakeAlarmStore _store = new();
    private readonly FixedTimeProvider _time = new(T0);
    private readonly ListLogger _log = new();
    private readonly AlarmService _alarms;
    private int _changedCount;

    public AlarmServiceTests()
    {
        var config = new MonitoringConfig(
            [CrpChannel(name: "CRP 수신")],
            [Zone(1, "1라인", 32, 4, 1, "001", "002"), Zone(2, "2라인", 16, 4, 1, "101")],
            ThresholdSettings.Default);
        _alarms = new AlarmService(_buzzer, _store, new StaticConfig(config), _time, new Logger<AlarmService>(_log));
        _alarms.Changed += (_, _) => _changedCount++;
    }

    private static DetectorLocation At(int bay, int level, int zone = 1) => new(zone, bay, level);

    private MonitoringEvent Event(MonitoringEventCategory category, MonitoringEventChange change, double seconds,
        DetectorCause cause = DetectorCause.None, double? temperature = null, string? source = "001", int zone = 1, string? detail = null,
        params DetectorLocation[] locations)
        => new(T0.AddSeconds(seconds), category, change, zone, zone == 1 ? "1라인" : "2라인", source, locations, cause, temperature, 25.0, detail);

    private void Fire(MonitoringEventChange change, double seconds, DetectorCause cause = DetectorCause.Smoke, double? temperature = 27.5, int bay = 5, int level = 3)
        => _alarms.Handle(Event(MonitoringEventCategory.Alarm, change, seconds, cause, temperature, locations: At(bay, level)));

    private void Device(MonitoringEventChange change, double seconds, string source, int zone = 1)
    {
        _time.Advance(TimeSpan.FromSeconds(seconds) - (_time.GetUtcNow() - T0));
        _alarms.Handle(Event(MonitoringEventCategory.DeviceOffline, change, seconds, source: source, zone: zone, detail: "1~16연"));
    }

    private FireAlarmEntry OnlyFire() => Assert.Single(_alarms.Current.Fires);

    private NoticeEntry OnlyNotice() => Assert.Single(_alarms.Current.Notices);

    // ------------------------------------------------------------------ 화재

    [Fact]
    public void 화재가_나면_목록에_올리고_부저를_울린다()
    {
        Fire(MonitoringEventChange.Raised, 1);

        var fire = OnlyFire();
        Assert.Equal((At(5, 3), DetectorCause.Smoke, 27.5, true, false), (fire.Location, fire.Cause, fire.Temperature, fire.IsActive, fire.IsAcknowledged));
        Assert.True(_buzzer.IsRinging);
        Assert.True(_alarms.Current.BuzzerOn);
        Assert.Equal(1, _alarms.Current.FireRaiseCount);
        Assert.Equal(1, _changedCount);
    }

    [Fact]
    public void 원인이_늘면_원인을_더한다()
    {
        Fire(MonitoringEventChange.Raised, 1, DetectorCause.Smoke);
        Fire(MonitoringEventChange.Changed, 2, DetectorCause.HighTemperature, 65.0);

        var fire = OnlyFire();
        Assert.Equal(DetectorCause.Smoke | DetectorCause.HighTemperature, fire.Cause);
        Assert.Equal(65.0, fire.Temperature);
        Assert.Equal(1, _alarms.Current.FireRaiseCount); // 원인 변경은 새 화재가 아님
    }

    [Fact]
    public void 확인_전에_정상으로_돌아오면_복귀됨으로_남고_부저는_계속_울린다()
    {
        Fire(MonitoringEventChange.Raised, 1);
        Fire(MonitoringEventChange.Cleared, 30, temperature: 24.0);

        var fire = OnlyFire();
        Assert.Equal(T0.AddSeconds(30), fire.ClearedAt);
        Assert.True(_buzzer.IsRinging);
    }

    [Fact]
    public void 복귀된_경보를_확인하면_목록에서_빠지고_부저가_멈춘다()
    {
        Fire(MonitoringEventChange.Raised, 1);
        Fire(MonitoringEventChange.Cleared, 30);

        _alarms.AcknowledgeFire(OnlyFire().Id);

        Assert.Empty(_alarms.Current.Fires);
        Assert.False(_buzzer.IsRinging);
        Assert.Contains(_log.At(LogLevel.Information), m => m.Contains("[화재 확인]") && m.Contains("복귀됨"));
    }

    [Fact]
    public void 발생_중인_경보를_확인하면_확인됨으로_남고_해제되면_빠진다()
    {
        Fire(MonitoringEventChange.Raised, 1);
        _alarms.AcknowledgeFire(OnlyFire().Id);

        Assert.True(OnlyFire().IsAcknowledged);
        Assert.False(_buzzer.IsRinging);

        Fire(MonitoringEventChange.Cleared, 30);
        Assert.Empty(_alarms.Current.Fires);
    }

    [Fact]
    public void 확인_전에_다시_발생하면_같은_줄에서_횟수가_는다()
    {
        Fire(MonitoringEventChange.Raised, 1);
        long id = OnlyFire().Id;
        Fire(MonitoringEventChange.Cleared, 30);
        Fire(MonitoringEventChange.Raised, 40, DetectorCause.HighTemperature, 61.0);

        var fire = OnlyFire();
        Assert.Equal(id, fire.Id);
        Assert.Equal((true, 2, DetectorCause.Smoke | DetectorCause.HighTemperature), (fire.IsActive, fire.Occurrences, fire.Cause));
        Assert.Equal(T0.AddSeconds(1), fire.RaisedAt); // 처음 발생 시각 유지
    }

    [Fact]
    public void 확인한_뒤_다시_발생하면_새_경보로_부저를_다시_울린다()
    {
        Fire(MonitoringEventChange.Raised, 1);
        long id = OnlyFire().Id;
        _alarms.AcknowledgeFire(id);
        Fire(MonitoringEventChange.Cleared, 30);

        Fire(MonitoringEventChange.Raised, 40);

        var fire = OnlyFire();
        Assert.NotEqual(id, fire.Id);
        Assert.Equal(1, fire.Occurrences);
        Assert.True(_buzzer.IsRinging);
    }

    [Fact]
    public void 부저_정지는_소리만_끄고_새_화재가_나면_다시_울린다()
    {
        Fire(MonitoringEventChange.Raised, 1);

        _alarms.SilenceBuzzer();
        Assert.False(_buzzer.IsRinging);
        Assert.True(_alarms.Current.BuzzerSilenced);
        Assert.False(OnlyFire().IsAcknowledged);

        Fire(MonitoringEventChange.Changed, 2, DetectorCause.HighTemperature); // 원인 변경으로는 다시 울리지 않음
        Assert.False(_buzzer.IsRinging);

        Fire(MonitoringEventChange.Raised, 3, bay: 6);
        Assert.True(_buzzer.IsRinging);
        Assert.False(_alarms.Current.BuzzerSilenced);
    }

    [Fact]
    public void 모두_확인하면_발생_순서대로_처리한다()
    {
        Fire(MonitoringEventChange.Raised, 1, bay: 5);
        Fire(MonitoringEventChange.Raised, 2, bay: 6);
        Fire(MonitoringEventChange.Cleared, 3, bay: 5);

        _alarms.AcknowledgeAllFires();

        var fire = OnlyFire();
        Assert.Equal(At(6, 3), fire.Location);
        Assert.True(fire.IsAcknowledged);
        Assert.False(_buzzer.IsRinging);
        Assert.Equal(2, _log.At(LogLevel.Information).Count(m => m.Contains("[화재 확인]")));
    }

    [Fact]
    public void 경보는_발생_순서로_보여준다()
    {
        Fire(MonitoringEventChange.Raised, 1, bay: 9);
        Fire(MonitoringEventChange.Raised, 2, bay: 2);

        Assert.Equal([9, 2], _alarms.Current.Fires.Select(f => f.Location.Bay));
    }

    [Fact]
    public void 설정_변경으로_해제되면_사유를_남긴다()
    {
        Fire(MonitoringEventChange.Raised, 1);
        _alarms.Handle(Event(MonitoringEventCategory.Alarm, MonitoringEventChange.Cleared, 5, DetectorCause.Smoke, source: null, detail: "구역 삭제", locations: At(5, 3)));

        Assert.Equal("구역 삭제", OnlyFire().ClearDetail);
    }

    [Fact]
    public void 화면_알림_처리기의_예외는_경보_상태를_망가뜨리지_않는다()
    {
        _alarms.Changed += (_, _) => throw new InvalidOperationException("화면 오류");

        Fire(MonitoringEventChange.Raised, 1);

        Assert.Single(_alarms.Current.Fires);
        Assert.True(_buzzer.IsRinging);
        Assert.Contains(_log.At(LogLevel.Error), m => m.Contains("경보 화면 알림 중 오류"));
    }

    [Fact]
    public void 종료하면_부저를_멈춘다()
    {
        Fire(MonitoringEventChange.Raised, 1);

        _alarms.Dispose();

        Assert.False(_buzzer.IsRinging);
    }

    // ------------------------------------------------------------------ 장비 통신 두절

    [Fact]
    public void 같은_채널의_장비_두절은_한_줄로_묶고_알림음은_한_번만_낸다()
    {
        Device(MonitoringEventChange.Raised, 10, "001");
        Device(MonitoringEventChange.Raised, 11, "002");
        Device(MonitoringEventChange.Raised, 12, "101", zone: 2);

        var notice = OnlyNotice();
        Assert.Equal(NoticeKind.DeviceOffline, notice.Kind);
        Assert.Equal("CRP 수신 · 장비 통신 두절 3대", notice.Title);
        Assert.Equal("001, 002, 101", notice.Detail);
        Assert.Equal(1, notice.ZoneId);
        Assert.Equal(1, _buzzer.Chimes);
        Assert.False(_buzzer.IsRinging); // 화재 부저는 울리지 않음
    }

    [Fact]
    public void 알림음은_간격이_지나면_다시_낸다()
    {
        Device(MonitoringEventChange.Raised, 10, "001");
        Device(MonitoringEventChange.Raised, 10 + AlarmService.ChimeInterval.TotalSeconds, "002");

        Assert.Equal(2, _buzzer.Chimes);
    }

    [Fact]
    public void 화재_부저가_울리는_중에는_알림음을_내지_않는다()
    {
        Fire(MonitoringEventChange.Raised, 1);

        Device(MonitoringEventChange.Raised, 10, "001");

        Assert.Equal(0, _buzzer.Chimes);
    }

    [Fact]
    public void 장비가_모두_복구되면_복구됨으로_남고_확인하면_빠진다()
    {
        Device(MonitoringEventChange.Raised, 10, "001");
        Device(MonitoringEventChange.Raised, 11, "002");
        Device(MonitoringEventChange.Cleared, 20, "001");

        Assert.Equal("CRP 수신 · 장비 통신 두절 1대", OnlyNotice().Title);
        Assert.Equal("002", OnlyNotice().Detail);

        Device(MonitoringEventChange.Cleared, 21, "002");
        var notice = OnlyNotice();
        Assert.Equal(("CRP 수신 · 장비 통신 복구 (2대)", false), (notice.Title, notice.IsActive));

        _alarms.AcknowledgeNotice(notice.Id);
        Assert.Empty(_alarms.Current.Notices);
    }

    [Fact]
    public void 확인한_두절_줄에_장비가_더_끊기면_다시_확인받는다()
    {
        Device(MonitoringEventChange.Raised, 10, "001");
        _alarms.AcknowledgeNotice(OnlyNotice().Id);
        Assert.True(OnlyNotice().IsAcknowledged);

        Device(MonitoringEventChange.Raised, 30, "002");

        Assert.False(OnlyNotice().IsAcknowledged);
        Assert.Equal(2, OnlyNotice().ActiveCount);
    }

    [Fact]
    public void 구역을_지워_채널을_모르는_장비도_복구로_정리한다()
    {
        Device(MonitoringEventChange.Raised, 10, "101", zone: 2);
        _alarms.Handle(Event(MonitoringEventCategory.DeviceOffline, MonitoringEventChange.Cleared, 20, source: "101", zone: 2, detail: "설정 변경으로 감시 안 함"));

        Assert.False(OnlyNotice().IsActive);
    }

    // ------------------------------------------------------------------ 고장·감지기 두절·주의

    [Fact]
    public void 고장은_장비별로_묶고_첫_칸으로_구역_보기를_한다()
    {
        _alarms.Handle(Event(MonitoringEventCategory.Fault, MonitoringEventChange.Raised, 1, locations: [At(3, 0), At(4, 1)]));

        var notice = OnlyNotice();
        Assert.Equal(("1라인 · 장비 001 감지기 고장 2개", "3연 0단, 4연 1단"), (notice.Title, notice.Detail));
        Assert.Equal(At(3, 0), notice.Location);
        Assert.Equal(0, _buzzer.Chimes);
    }

    [Fact]
    public void 고장_해제는_장비_ID_없이_와도_같은_구역의_줄에서_뺀다()
    {
        _alarms.Handle(Event(MonitoringEventCategory.Fault, MonitoringEventChange.Raised, 1, locations: [At(3, 0), At(4, 1)]));
        _alarms.Handle(Event(MonitoringEventCategory.Fault, MonitoringEventChange.Cleared, 2, source: null, detail: "설정 변경", locations: [At(3, 0), At(4, 1)]));

        var notice = OnlyNotice();
        Assert.Equal(("1라인 · 장비 001 감지기 고장 해제", false), (notice.Title, notice.IsActive));
    }

    [Fact]
    public void 주의는_감지기마다_한_줄이다()
    {
        _alarms.Handle(Event(MonitoringEventCategory.Warning, MonitoringEventChange.Raised, 1, DetectorCause.WarningTemperature, 50.0, locations: At(20, 2)));
        _alarms.Handle(Event(MonitoringEventCategory.Warning, MonitoringEventChange.Raised, 2, DetectorCause.DeltaTemperature, 36.0, locations: At(21, 2)));

        Assert.Equal(2, _alarms.Current.Notices.Count);
        var latest = _alarms.Current.Notices[0]; // 최근에 바뀐 순서
        Assert.Equal("1라인 · 21연 2단 주의", latest.Title);
        Assert.Equal(At(21, 2), latest.Location);
        Assert.EndsWith("36.0℃", latest.Detail);
    }

    [Fact]
    public void 모두_확인하면_해제된_알림은_빠지고_계속_중인_알림은_확인됨으로_남는다()
    {
        _alarms.Handle(Event(MonitoringEventCategory.Warning, MonitoringEventChange.Raised, 1, DetectorCause.WarningTemperature, 50.0, locations: At(20, 2)));
        _alarms.Handle(Event(MonitoringEventCategory.Warning, MonitoringEventChange.Cleared, 2, DetectorCause.WarningTemperature, 30.0, locations: At(20, 2)));
        Device(MonitoringEventChange.Raised, 10, "001");

        _alarms.AcknowledgeAllNotices();

        var notice = OnlyNotice();
        Assert.Equal((NoticeKind.DeviceOffline, true), (notice.Kind, notice.IsAcknowledged));
    }

    // ------------------------------------------------------------------ 저장·복원

    [Fact]
    public void 확인_안_한_화재_목록이_바뀔_때만_저장으로_넘긴다()
    {
        Fire(MonitoringEventChange.Raised, 1);
        Assert.Single(Assert.Single(_store.SavedLists));

        _alarms.Handle(Event(MonitoringEventCategory.Warning, MonitoringEventChange.Raised, 2, DetectorCause.WarningTemperature, 50.0, locations: At(20, 2)));
        Assert.Single(_store.SavedLists); // 주의만 바뀌면 넘기지 않음

        _alarms.AcknowledgeAllFires();
        Assert.Empty(_store.SavedLists[^1]); // 확인하면 빈 목록
    }

    [Fact]
    public void 확인과_부저_정지를_사용자_조작으로_기록한다()
    {
        Fire(MonitoringEventChange.Raised, 1);
        _alarms.SilenceBuzzer();
        _alarms.AcknowledgeFire(OnlyFire().Id);
        Device(MonitoringEventChange.Raised, 10, "001");
        _alarms.AcknowledgeAllNotices();

        Assert.Equal(
            [OperatorActionKind.BuzzerSilenced, OperatorActionKind.FireAcknowledged, OperatorActionKind.NoticeAcknowledged],
            _store.Actions.Select(a => a.Kind));
        var fire = _store.Actions[1];
        Assert.Equal((1, (DetectorLocation?)At(5, 3)), (fire.ZoneId, fire.Location));
        Assert.Equal("[화재 확인] 1라인, 5연 3단, 발생 중", fire.Message);
    }

    [Fact]
    public void 재시작_전_확인_안_한_화재를_복귀_줄로_되살리고_부저를_울린다()
    {
        _store.Pending = [new FireAlarmEntry(0, 1, "1라인", At(5, 3), "001", DetectorCause.Smoke, 27.5, T0.AddHours(-1), null, null, 1, null)];

        Assert.Equal(1, _alarms.RestorePendingFires());

        var fire = OnlyFire();
        Assert.True(fire.IsRestored);
        Assert.False(fire.IsActive); // 지금 상태는 모르므로 복귀 줄
        Assert.False(fire.IsAcknowledged);
        Assert.Equal(T0.AddHours(-1), fire.RaisedAt);
        Assert.True(_buzzer.IsRinging);
        Assert.Equal(1, _alarms.Current.FireRaiseCount); // 팝업을 펼침
    }

    [Fact]
    public void 되살린_줄은_같은_감지기에서_화재가_다시_들어오면_발생_중으로_돌아간다()
    {
        _store.Pending = [new FireAlarmEntry(0, 1, "1라인", At(5, 3), "001", DetectorCause.Smoke, 27.5, T0.AddHours(-1), null, null, 1, null)];
        _alarms.RestorePendingFires();
        long id = OnlyFire().Id;

        Fire(MonitoringEventChange.Raised, 1, DetectorCause.HighTemperature, 70.0);

        var fire = OnlyFire();
        Assert.Equal((id, true, false, 2), (fire.Id, fire.IsActive, fire.IsRestored, fire.Occurrences));
        Assert.Equal(DetectorCause.Smoke | DetectorCause.HighTemperature, fire.Cause);
    }

    [Fact]
    public void 되살린_줄을_확인하면_목록에서_빠지고_부저가_멈춘다()
    {
        _store.Pending = [new FireAlarmEntry(0, 1, "1라인", At(5, 3), "001", DetectorCause.Smoke, 27.5, T0.AddHours(-1), null, null, 1, null)];
        _alarms.RestorePendingFires();

        _alarms.AcknowledgeAllFires();

        Assert.Empty(_alarms.Current.Fires);
        Assert.False(_buzzer.IsRinging);
        Assert.Equal("[화재 확인] 1라인, 5연 3단, 프로그램 재시작 전 발생", Assert.Single(_store.Actions).Message);
    }

    [Fact]
    public void 저장소를_읽지_못해도_예외_없이_복원_없이_시작한다()
    {
        _store.LoadFails = true;

        Assert.Equal(0, _alarms.RestorePendingFires());
        Assert.Empty(_alarms.Current.Fires);
        Assert.Contains(_log.Entries, e => e.Level == LogLevel.Error);
    }

    private sealed class FakeAlarmStore : IAlarmStore
    {
        public IReadOnlyList<FireAlarmEntry> Pending { get; set; } = [];
        public bool LoadFails { get; set; }
        public List<IReadOnlyList<FireAlarmEntry>> SavedLists { get; } = [];
        public List<OperatorAction> Actions { get; } = [];

        public IReadOnlyList<FireAlarmEntry> LoadPendingFires() => LoadFails ? throw new IOException("DB 잠김") : Pending;
        public void SavePendingFires(IReadOnlyList<FireAlarmEntry> pending) => SavedLists.Add(pending);
        public void RecordOperatorAction(OperatorAction action) => Actions.Add(action);
    }

    private sealed class FakeBuzzer : IBuzzer
    {
        public bool IsMuted => false;
        public bool IsRinging { get; private set; }
        public int Chimes { get; private set; }

        public void Start() => IsRinging = true;
        public void Stop() => IsRinging = false;
        public void Chime() => Chimes++;
    }

    private sealed class StaticConfig(MonitoringConfig config) : IMonitoringConfigService
    {
        public MonitoringConfig Current => config;

        public event EventHandler<MonitoringConfigChangedEventArgs>? ConfigChanged { add { } remove { } }

        public void Load()
        {
        }

        public Task<MonitoringConfig> SaveAsync(MonitoringConfig config) => throw new NotSupportedException();
    }
}
