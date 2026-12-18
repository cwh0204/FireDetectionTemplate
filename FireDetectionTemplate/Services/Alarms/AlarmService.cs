using FireDetectionTemplate.Models.Alarms;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Configuration;
using FireDetectionTemplate.Services.Monitoring;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Services.Alarms;

/// <summary>
/// 경보 목록·확인 상태를 갖고 부저를 켜고 끕니다. 화면은 <see cref="Current"/>를 읽고 <see cref="Changed"/>로 변화를 받습니다.
/// </summary>
public interface IAlarmService
{
    /// <summary>현재 경보 상태 (불변 스냅샷이라 어느 스레드에서 읽어도 됨)</summary>
    AlarmSnapshot Current { get; }

    /// <summary>경보 상태가 바뀌면 발생합니다. 처리 루프 스레드에서도 발생하므로 화면은 UI 스레드로 넘겨 반영합니다.</summary>
    event EventHandler? Changed;

    /// <summary>화재 경보 한 줄을 확인합니다. 복귀된 줄은 목록에서 빠집니다.</summary>
    void AcknowledgeFire(long id);

    void AcknowledgeAllFires();

    /// <summary>소리만 끕니다. 새 화재가 발생하면 다시 울립니다.</summary>
    void SilenceBuzzer();

    /// <summary>알림 한 줄을 확인합니다. 정상으로 돌아온 줄은 목록에서 빠집니다.</summary>
    void AcknowledgeNotice(long id);

    void AcknowledgeAllNotices();
}

/// <summary>
/// 상태 엔진의 이벤트로 화재 경보 목록과 화재 외 이상 알림 목록을 만듭니다 (Docs/설계.md 6절 "경보").
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>화재: 감지기마다 한 줄. 확인 전에 정상으로 돌아오면 "복귀됨"으로 남고, 확인하고 복귀된 줄은 빠집니다.</item>
/// <item>부저: 확인하지 않은 화재가 있으면 울립니다. "부저 정지"는 다음 새 화재 전까지 소리만 끕니다.</item>
/// <item>알림: 장비 통신 두절은 채널별 한 줄(알림음 1회), 고장·감지기 두절은 장비별 한 줄, 주의는 감지기마다 한 줄.</item>
/// <item>저장: 확인 안 한 화재 목록이 바뀔 때마다 <see cref="IAlarmStore"/>에 넘기고, 시작할 때 <see cref="RestorePendingFires"/>로 되살립니다.
///       확인·부저 정지는 사용자 조작 기록으로 남깁니다.</item>
/// </list>
/// </remarks>
public sealed class AlarmService : IAlarmService, IMonitoringEventHandler, IDisposable
{
    /// <summary>장비가 여러 대 한꺼번에 끊길 때 알림음이 겹치지 않게 하는 간격</summary>
    public static readonly TimeSpan ChimeInterval = TimeSpan.FromSeconds(10);

    private const int MaxDetailItems = 5;

    /// <summary>되살린 화재 줄의 해제 사유 (지금 상태는 다음 수신에서 다시 판정됨)</summary>
    public const string RestoredDetail = "프로그램 재시작 전 발생";

    private readonly IBuzzer _buzzer;
    private readonly IAlarmStore _store;
    private readonly IMonitoringConfigService _config;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AlarmService> _logger;
    private readonly Lock _gate = new();

    private readonly Dictionary<DetectorLocation, FireAlarmEntry> _fires = [];
    private readonly Dictionary<NoticeKey, NoticeState> _notices = [];
    private long _nextId;
    private long _fireRaiseCount;
    private bool _silenced;
    private bool _buzzerOn;
    private long? _lastChimeTimestamp;
    private AlarmSnapshot _current;
    private IReadOnlyList<FireAlarmEntry> _savedPending = [];

    public AlarmService(IBuzzer buzzer, IAlarmStore store, IMonitoringConfigService config, TimeProvider timeProvider, ILogger<AlarmService> logger)
    {
        _buzzer = buzzer;
        _store = store;
        _config = config;
        _timeProvider = timeProvider;
        _logger = logger;
        _current = AlarmSnapshot.Empty with { Muted = buzzer.IsMuted };
    }

    public AlarmSnapshot Current => Volatile.Read(ref _current);

    public event EventHandler? Changed;

    // ------------------------------------------------------------------ 재시작 후 복원

    /// <summary>
    /// 재시작 전에 확인하지 않은 화재를 되살립니다. 지금 상태는 모르므로 "재시작 전 발생" 복귀 줄로 두고 부저를 울립니다.
    /// 같은 감지기에서 화재가 다시 들어오면 그 줄이 발생 중으로 돌아갑니다. 감시 시작 전에 한 번 부릅니다.
    /// </summary>
    /// <returns>되살린 줄 수</returns>
    public int RestorePendingFires()
    {
        IReadOnlyList<FireAlarmEntry> saved;
        try
        {
            saved = _store.LoadPendingFires();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "재시작 전 확인 안 한 화재 목록을 읽지 못했습니다 (복원 없이 감시 시작)");
            return 0;
        }

        if (saved.Count == 0) return 0;

        var now = _timeProvider.GetUtcNow();
        lock (_gate)
        {
            foreach (var entry in saved)
            {
                if (_fires.ContainsKey(entry.Location)) continue;
                _fires[entry.Location] = entry with
                {
                    Id = ++_nextId,
                    ClearedAt = entry.ClearedAt ?? now,
                    ClearDetail = RestoredDetail,
                    AcknowledgedAt = null,
                    IsRestored = true,
                };
            }
            _fireRaiseCount++; // 팝업을 펼친다
        }

        _logger.LogWarning("재시작 전에 확인하지 않은 화재 {Count}건을 되살렸습니다 ({List})", saved.Count,
            string.Join(", ", saved.Take(MaxDetailItems).Select(f => $"{f.ZoneName} {LocationText(f.Location)}")));
        Publish(chime: false);
        return saved.Count;
    }

    // ------------------------------------------------------------------ 이벤트 받기

    public void Handle(MonitoringEvent e)
    {
        bool chime = false;
        lock (_gate)
        {
            switch (e.Category)
            {
                case MonitoringEventCategory.Alarm:
                    HandleFire(e);
                    break;
                case MonitoringEventCategory.Warning:
                    HandleWarning(e);
                    break;
                case MonitoringEventCategory.Fault:
                case MonitoringEventCategory.DetectorOffline:
                    HandleDetectorGroup(e);
                    break;
                case MonitoringEventCategory.DeviceOffline:
                    chime = HandleDevice(e);
                    break;
            }
        }
        Publish(chime);
    }

    private void HandleFire(MonitoringEvent e)
    {
        foreach (var location in e.Locations)
        {
            _fires.TryGetValue(location, out var entry);
            switch (e.Change)
            {
                case MonitoringEventChange.Raised:
                case MonitoringEventChange.Changed when entry == null:
                    _fireRaiseCount++;
                    _silenced = false;
                    _fires[location] = entry is { IsAcknowledged: false }
                        // 확인 전에 복귀했다가 다시 발생: 같은 줄을 다시 발생 중으로
                        ? entry with { ClearedAt = null, ClearDetail = null, Cause = entry.Cause | e.Cause, Temperature = e.Temperature, Occurrences = entry.Occurrences + 1, IsRestored = false }
                        : new FireAlarmEntry(++_nextId, e.ZoneId, e.ZoneName, location, e.SourceId, e.Cause, e.Temperature, e.Time, null, null, 1, null);
                    break;

                case MonitoringEventChange.Changed:
                    _fires[location] = entry! with { Cause = entry.Cause | e.Cause, Temperature = e.Temperature ?? entry.Temperature };
                    break;

                case MonitoringEventChange.Cleared when entry != null:
                    if (entry.IsAcknowledged) _fires.Remove(location);
                    else _fires[location] = entry with { ClearedAt = e.Time, ClearDetail = e.Detail, Temperature = e.Temperature ?? entry.Temperature };
                    break;
            }
        }
    }

    private void HandleWarning(MonitoringEvent e)
    {
        foreach (var location in e.Locations)
        {
            var key = new NoticeKey(NoticeKind.Warning, location.ZoneId, null, location);
            var state = e.Change == MonitoringEventChange.Cleared ? Find(key) : GetOrAdd(key, e);
            if (state == null) continue;

            state.ZoneName = e.ZoneName;
            if (e.Change == MonitoringEventChange.Cleared)
            {
                state.Remove(location, e.Time);
            }
            else
            {
                state.Add(location, LocationText(location), e.Time);
                state.Cause = e.Change == MonitoringEventChange.Changed ? state.Cause | e.Cause : e.Cause;
            }
            state.Temperature = e.Temperature ?? state.Temperature;
            AfterChange(key, state);
        }
    }

    private void HandleDetectorGroup(MonitoringEvent e)
    {
        var kind = e.Category == MonitoringEventCategory.Fault ? NoticeKind.Fault : NoticeKind.DetectorOffline;

        if (e.Change == MonitoringEventChange.Cleared)
        {
            // 구역 설정 변경으로 해제될 때는 장비 ID 없이 오므로 같은 구역의 같은 종류 줄에서 모두 찾는다.
            foreach (var (key, state) in _notices.Where(n => n.Key.Kind == kind && n.Key.ZoneId == e.ZoneId).ToList())
            {
                foreach (var location in e.Locations) state.Remove(location, e.Time);
                AfterChange(key, state);
            }
            return;
        }

        var groupKey = new NoticeKey(kind, e.ZoneId, e.SourceId, null);
        var group = GetOrAdd(groupKey, e);
        group.ZoneName = e.ZoneName;
        foreach (var location in e.Locations) group.Add(location, LocationText(location), e.Time);
        AfterChange(groupKey, group);
    }

    private bool HandleDevice(MonitoringEvent e)
    {
        var member = new DeviceMember(e.ZoneId, e.SourceId);

        if (e.Change == MonitoringEventChange.Cleared)
        {
            // 구역이 지워졌으면 채널을 찾을 수 없으므로 그 장비가 들어 있는 줄을 찾는다.
            foreach (var (rowKey, row) in _notices.Where(n => n.Key.Kind == NoticeKind.DeviceOffline && n.Value.Contains(member)).ToList())
            {
                row.Remove(member, e.Time);
                AfterChange(rowKey, row);
            }
            return false;
        }

        var config = _config.Current;
        int channelId = config.Zones.FirstOrDefault(z => z.Id == e.ZoneId)?.ChannelId ?? 0;
        string channelName = config.Channels.FirstOrDefault(c => c.Id == channelId)?.Name ?? "알 수 없는 채널";

        var key = new NoticeKey(NoticeKind.DeviceOffline, channelId, null, null);
        var state = GetOrAdd(key, e);
        state.ChannelName = channelName;
        state.Add(member, e.SourceId ?? "?", e.Time);
        AfterChange(key, state);

        long now = _timeProvider.GetTimestamp();
        if (_lastChimeTimestamp is long last && _timeProvider.GetElapsedTime(last, now) < ChimeInterval) return false;
        _lastChimeTimestamp = now;
        return true;
    }

    private NoticeState? Find(NoticeKey key) => _notices.GetValueOrDefault(key);

    private NoticeState GetOrAdd(NoticeKey key, MonitoringEvent e)
    {
        if (!_notices.TryGetValue(key, out var state))
        {
            state = new NoticeState(++_nextId, key, e.ZoneName, e.Time);
            _notices[key] = state;
        }
        return state;
    }

    /// <summary>확인했고 모두 정상으로 돌아온 줄은 목록에서 뺀다.</summary>
    private void AfterChange(NoticeKey key, NoticeState state)
    {
        if (state.ActiveCount == 0 && state.Acknowledged) _notices.Remove(key);
    }

    // ------------------------------------------------------------------ 사용자 조작

    public void AcknowledgeFire(long id)
    {
        lock (_gate)
        {
            var entry = _fires.Values.FirstOrDefault(f => f.Id == id);
            if (entry == null || entry.IsAcknowledged) return;
            AcknowledgeCore(entry);
        }
        Publish(chime: false);
    }

    public void AcknowledgeAllFires()
    {
        int count;
        lock (_gate)
        {
            var targets = _fires.Values.Where(f => !f.IsAcknowledged).OrderBy(f => f.Id).ToList();
            foreach (var entry in targets) AcknowledgeCore(entry);
            count = targets.Count;
        }
        if (count > 0) Publish(chime: false);
    }

    private void AcknowledgeCore(FireAlarmEntry entry)
    {
        var now = _timeProvider.GetUtcNow();
        if (entry.IsActive) _fires[entry.Location] = entry with { AcknowledgedAt = now };
        else _fires.Remove(entry.Location);

        string state = entry.IsActive ? "발생 중"
            : entry.IsRestored ? RestoredDetail
            : $"복귀됨 {entry.ClearedAt!.Value.ToLocalTime():HH:mm:ss}";
        _logger.LogInformation("[화재 확인] {Zone}, {Location}, {State}", entry.ZoneName, LocationText(entry.Location), state);
        Record(OperatorActionKind.FireAcknowledged, entry.ZoneId, entry.ZoneName, entry.Location,
            $"[화재 확인] {entry.ZoneName}, {LocationText(entry.Location)}, {state}");
    }

    private void Record(OperatorActionKind kind, int? zoneId, string? zoneName, DetectorLocation? location, string message)
    {
        try
        {
            _store.RecordOperatorAction(new OperatorAction(_timeProvider.GetUtcNow(), kind, zoneId, zoneName, location, message));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "사용자 조작 기록 실패 ({Message})", message);
        }
    }

    public void SilenceBuzzer()
    {
        lock (_gate)
        {
            if (_silenced || !_fires.Values.Any(f => !f.IsAcknowledged)) return;
            _silenced = true;
            Record(OperatorActionKind.BuzzerSilenced, null, null, null, "[부저 정지] 확인하지 않은 화재가 남은 채 소리만 끔");
        }
        _logger.LogInformation("[부저 정지] 확인하지 않은 화재가 남아 있어 새 화재가 나면 다시 울립니다");
        Publish(chime: false);
    }

    public void AcknowledgeNotice(long id)
    {
        lock (_gate)
        {
            var (key, state) = _notices.FirstOrDefault(n => n.Value.Id == id);
            if (state == null || state.Acknowledged) return;
            AcknowledgeNoticeCore(key, state);
        }
        Publish(chime: false);
    }

    public void AcknowledgeAllNotices()
    {
        int count;
        lock (_gate)
        {
            var targets = _notices.Where(n => !n.Value.Acknowledged).ToList();
            foreach (var (key, state) in targets) AcknowledgeNoticeCore(key, state);
            count = targets.Count;
        }
        if (count > 0) Publish(chime: false);
    }

    private void AcknowledgeNoticeCore(NoticeKey key, NoticeState state)
    {
        state.Acknowledged = true;
        var entry = state.ToEntry();
        _logger.LogInformation("[알림 확인] {Title}", entry.Title);
        Record(OperatorActionKind.NoticeAcknowledged, entry.ZoneId, state.ZoneName, entry.Kind == NoticeKind.Warning ? entry.Location : null,
            $"[알림 확인] {entry.Title}");
        AfterChange(key, state);
    }

    // ------------------------------------------------------------------ 반영

    private void Publish(bool chime)
    {
        bool? buzzer = null;
        bool ringing;
        lock (_gate)
        {
            // 확인 안 한 화재 목록이 바뀌었을 때만 저장으로 넘긴다 (주의·두절 알림만 바뀐 경우는 넘기지 않음).
            // 저장소는 큐에 넣기만 하므로 잠금 안에서 넘겨 순서가 뒤바뀌지 않게 한다.
            var pending = _fires.Values.Where(f => !f.IsAcknowledged).OrderBy(f => f.Id).ToList();
            if (!pending.SequenceEqual(_savedPending))
            {
                _savedPending = pending;
                try
                {
                    _store.SavePendingFires(pending);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "확인 안 한 화재 목록 저장 요청 실패 (경보 상태는 유지됨)");
                }
            }

            bool shouldRing = !_silenced && _fires.Values.Any(f => !f.IsAcknowledged);
            if (shouldRing != _buzzerOn)
            {
                _buzzerOn = shouldRing;
                buzzer = shouldRing;
            }
            ringing = _buzzerOn;

            var snapshot = new AlarmSnapshot(
                _fires.Values.OrderBy(f => f.Id).ToList(),
                _notices.Values.OrderByDescending(n => n.UpdatedAt).ThenByDescending(n => n.Id).Select(n => n.ToEntry()).ToList(),
                _buzzerOn,
                _silenced,
                _buzzer.IsMuted,
                _fireRaiseCount);
            Volatile.Write(ref _current, snapshot);
        }

        // 소리 장치 호출은 잠금 밖에서 (느린 장치가 경보 처리를 붙잡지 않게)
        if (buzzer == true) _buzzer.Start();
        else if (buzzer == false) _buzzer.Stop();
        if (chime && !ringing) _buzzer.Chime(); // 화재 부저가 울리는 중이면 알림음은 묻힘

        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "경보 화면 알림 중 오류 (경보 상태는 유지됨)");
        }
    }

    /// <summary>종료할 때 부저를 멈춘다 (AGENTS.md 4절: 출력은 안전 상태로).</summary>
    public void Dispose()
    {
        try
        {
            _buzzer.Stop();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "종료 중 부저 정지 실패");
        }
    }

    private static string LocationText(DetectorLocation location) => $"{location.Bay}연 {location.Level}단";

    private static string ListText(IReadOnlyList<string> items)
        => items.Count <= MaxDetailItems
            ? string.Join(", ", items)
            : $"{string.Join(", ", items.Take(MaxDetailItems))} 외 {items.Count - MaxDetailItems}개";

    // ------------------------------------------------------------------ 알림 줄 상태

    private readonly record struct NoticeKey(NoticeKind Kind, int ZoneId, string? SourceId, DetectorLocation? Location);

    /// <summary>알림 한 줄. 장비·감지기 여러 개를 묶을 수 있어 멤버(장비·칸)별로 발생 중 여부를 갖는다.</summary>
    private sealed class NoticeState(long id, NoticeKey key, string zoneName, DateTimeOffset raisedAt)
    {
        private readonly Dictionary<object, string> _seen = []; // 멤버(칸 위치 또는 장비) → 표시 이름 (발생 순서)
        private readonly HashSet<object> _active = [];

        public long Id { get; } = id;
        public string ZoneName { get; set; } = zoneName;
        public string ChannelName { get; set; } = "";
        public DetectorCause Cause { get; set; }
        public double? Temperature { get; set; }
        public DateTimeOffset RaisedAt { get; private set; } = raisedAt;
        public DateTimeOffset UpdatedAt { get; private set; } = raisedAt;
        public DateTimeOffset? ClearedAt { get; private set; }
        public bool Acknowledged { get; set; }
        public int ActiveCount => _active.Count;

        public bool Contains(object member) => _active.Contains(member);

        public void Add(object member, string display, DateTimeOffset time)
        {
            if (ClearedAt != null)
            {
                // 모두 복구됐던 줄에 다시 발생: 새로 발생한 것으로 본다
                _seen.Clear();
                RaisedAt = time;
            }
            _seen.TryAdd(member, display);
            if (_active.Add(member) || ClearedAt != null) Acknowledged = false; // 새로 생긴 이상은 다시 확인받는다
            ClearedAt = null;
            UpdatedAt = time;
        }

        public void Remove(object member, DateTimeOffset time)
        {
            if (!_active.Remove(member)) return;
            UpdatedAt = time;
            if (_active.Count == 0) ClearedAt = time;
        }

        public NoticeEntry ToEntry()
        {
            var shown = (ActiveCount > 0 ? _seen.Where(s => _active.Contains(s.Key)) : _seen).Select(s => s.Value).ToList();
            string detail = ListText(shown);
            var members = (ActiveCount > 0 ? _seen.Keys.Where(_active.Contains) : _seen.Keys).ToList();
            // 구역 보기: 주의는 그 칸, 고장·감지기 두절 묶음은 첫 칸, 장비 두절은 첫 장비의 구역만
            DetectorLocation? first = key.Location ?? members.OfType<DetectorLocation>().Cast<DetectorLocation?>().FirstOrDefault();

            string title = key.Kind switch
            {
                NoticeKind.DeviceOffline => ActiveCount > 0
                    ? $"{ChannelName} · 장비 통신 두절 {ActiveCount}대"
                    : $"{ChannelName} · 장비 통신 복구 ({_seen.Count}대)",
                NoticeKind.Fault => ActiveCount > 0
                    ? $"{ZoneName} · 장비 {key.SourceId} 감지기 고장 {ActiveCount}개"
                    : $"{ZoneName} · 장비 {key.SourceId} 감지기 고장 해제",
                NoticeKind.DetectorOffline => ActiveCount > 0
                    ? $"{ZoneName} · 장비 {key.SourceId} 감지기 두절 {ActiveCount}개"
                    : $"{ZoneName} · 장비 {key.SourceId} 감지기 두절 복구",
                _ => ActiveCount > 0
                    ? $"{ZoneName} · {detail} 주의"
                    : $"{ZoneName} · {detail} 주의 해제",
            };
            if (key.Kind == NoticeKind.Warning)
            {
                detail = Cause == DetectorCause.None ? "" : MonitoringEventLogger.CauseText(Cause);
                if (Temperature is double t) detail += (detail.Length > 0 ? ", " : "") + $"{t:0.0}℃";
            }

            int? zoneId = key.Kind == NoticeKind.DeviceOffline ? members.OfType<DeviceMember>().Select(m => (int?)m.ZoneId).FirstOrDefault() : key.ZoneId;
            return new NoticeEntry(Id, key.Kind, title, detail, ActiveCount, zoneId, first, RaisedAt, UpdatedAt, ClearedAt, Acknowledged);
        }
    }

    private sealed record DeviceMember(int ZoneId, string? SourceId);
}
