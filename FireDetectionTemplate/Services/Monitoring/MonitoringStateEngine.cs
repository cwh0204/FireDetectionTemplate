using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Models.Storage;
using FireDetectionTemplate.Services.Communication.Protocols;

namespace FireDetectionTemplate.Services.Monitoring;

/// <summary>
/// 화면·요약 표시가 감지기 상태를 읽는 창구입니다. 어느 스레드에서 불러도 됩니다.
/// </summary>
public interface IMonitoringStateReader
{
    /// <summary>구역별 상태 수 (설정의 구역 순서)</summary>
    IReadOnlyList<ZoneStatusSummary> GetZoneSummaries();

    /// <summary>
    /// <paramref name="sinceVersion"/> 이후 바뀐 칸을 <paramref name="changes"/>에 넣습니다. 처음에는 0을 넘기면 전체를 받습니다.
    /// </summary>
    /// <returns>
    /// 다음에 넘길 버전. 구역이 없으면 -1. 버전은 모든 구역이 같이 쓰는 증가 번호라, 설정 변경으로 구역이 새로 만들어져도
    /// 이후 변화는 놓치지 않습니다. 격자를 새로 그릴 때는 0을 넘겨 전체를 다시 받습니다.
    /// </returns>
    long CopyChanges(int zoneId, long sinceVersion, ICollection<DetectorCellView> changes);
}

/// <summary>
/// 감지기 상태를 갖고 판정·상태 변화·장비 통신 두절을 처리합니다 (AGENTS.md 2절 5·6단계).
/// </summary>
/// <remarks>
/// <para>
/// 쓰기(<see cref="ApplyConfig"/>, <see cref="Process"/>, <see cref="CheckDevices"/>)는 한 스레드에서만 부릅니다
/// (<see cref="MonitoringStateService"/>의 처리 루프). 읽기(<see cref="IMonitoringStateReader"/>)는 구역별 잠금으로 보호합니다.
/// </para>
/// <para>
/// 감지기 상태는 구역마다 [연, 단] 배열에 둡니다 (Docs/설계.md 6절, 문자열 키 없음).
/// 장비 통신이 끊기면 칸의 판정은 그대로 두고 "장비 두절" 표시만 겹칩니다. 화재였던 칸은 화재로 보입니다.
/// </para>
/// <para>
/// 저장(8단계): 칸마다 1분 동안의 최고 온도·가장 나쁜 상태·수신 횟수를 모으고 <see cref="CollectMinute"/>로 꺼내 비웁니다.
/// 화재·주의 중인 칸의 매 수신값은 <see cref="IAlarmSampleSink"/>로 넘깁니다.
/// </para>
/// </remarks>
public sealed class MonitoringStateEngine : IMonitoringStateReader
{
    /// <summary>구역 평균 대비 편차 판정에 필요한 최소 유효 감지기 수 (표본이 적으면 평균이 의미 없음)</summary>
    public const int MinSamplesForDelta = 5;

    private readonly IDetectorEvaluator _evaluator;
    private readonly IAlarmSampleSink? _sampleSink;
    private volatile IReadOnlyDictionary<int, ZoneState> _zones = new Dictionary<int, ZoneState>();
    private volatile IReadOnlyList<ZoneState> _zoneOrder = [];
    private Dictionary<(int ChannelId, string SourceId), DeviceState> _devices = [];
    private ThresholdSettings _thresholds = ThresholdSettings.Default;
    private long _version;

    /// <param name="sampleSink">경보 정밀 기록을 받을 곳 (없으면 남기지 않음)</param>
    public MonitoringStateEngine(IDetectorEvaluator evaluator, IAlarmSampleSink? sampleSink = null)
    {
        _evaluator = evaluator;
        _sampleSink = sampleSink;
    }

    public ThresholdSettings Thresholds => _thresholds;

    /// <summary>감시 중인 장비 수와 그중 두절 수 (요약 로그용)</summary>
    public (int Total, int Offline) DeviceCounts => (_devices.Count, _devices.Values.Count(d => d.Offline));

    // ------------------------------------------------------------------ 설정

    /// <summary>
    /// 설정을 반영합니다. 크기·배치가 같은 구역은 상태를 유지하고, 바뀌거나 지운 구역은 진행 중인 상태를 해제합니다.
    /// 임계치가 바뀌면 모든 감지기를 마지막 값으로 다시 판정합니다.
    /// </summary>
    /// <param name="devices">감시할 장비 (프로토콜별 위치 매퍼가 설정에서 만든 목록)</param>
    public IReadOnlyList<MonitoringEvent> ApplyConfig(MonitoringConfig config, IReadOnlyList<DeviceCoverage> devices, DateTimeOffset now)
    {
        var events = new EventCollector(now);
        var oldZones = _zones;
        var newZones = new Dictionary<int, ZoneState>();
        var order = new List<ZoneState>();
        var kept = new HashSet<int>();

        foreach (var zone in config.Zones)
        {
            if (zone.BayCount < 1 || zone.LevelCount < 1 || newZones.ContainsKey(zone.Id)) continue;

            ZoneState state;
            if (oldZones.TryGetValue(zone.Id, out var old) && HasSameLayout(old.Config, zone))
            {
                state = old;
                lock (state.Gate) state.Config = zone; // 이름만 바뀐 경우
                kept.Add(zone.Id);
            }
            else
            {
                if (old != null) ClearZone(old, events, "설정 변경");
                ++_version; // 0은 "전체 읽기"라 새 구역도 0보다 큰 버전에서 시작
                state = new ZoneState(zone) { Version = _version, LayoutVersion = _version };
            }

            newZones[zone.Id] = state;
            order.Add(state);
        }

        foreach (var (id, old) in oldZones)
        {
            if (!newZones.ContainsKey(id)) ClearZone(old, events, "구역 삭제");
        }

        // 장비 감시: 같은 장비가 같은 범위를 맡으면 마지막 수신 시각·두절 여부를 이어 간다.
        var channels = config.Channels.ToDictionary(c => c.Id);
        var newDevices = new Dictionary<(int, string), DeviceState>();
        foreach (var coverage in devices)
        {
            if (!channels.TryGetValue(coverage.ChannelId, out var channel) || !channel.IsEnabled) continue; // 사용 안 하는 채널은 감시 안 함
            if (!newZones.TryGetValue(coverage.ZoneId, out var zoneState)) continue;

            var key = (coverage.ChannelId, coverage.SourceId);
            var timeout = TimeSpan.FromSeconds(channel.OfflineTimeoutSeconds);
            if (_devices.TryGetValue(key, out var existing) && existing.Coverage == coverage && kept.Contains(coverage.ZoneId))
            {
                existing.Timeout = timeout;
                newDevices[key] = existing;
            }
            else
            {
                newDevices[key] = new DeviceState(coverage, zoneState, timeout, now);
            }
        }

        // 두절 중이던 장비가 감시에서 빠지면(배치 변경·채널 끄기·구역 삭제) 두절을 해제로 남긴다 (경보 목록이 계속 두절로 남지 않게).
        foreach (var (key, old) in _devices)
        {
            if (old.Offline && !(newDevices.TryGetValue(key, out var carried) && ReferenceEquals(carried, old)))
            {
                events.AddDevice(MonitoringEventChange.Cleared, old.Zone.Config, old.Coverage, $"{DescribeRange(old.Coverage)}, 설정 변경으로 감시 안 함");
            }
        }

        _devices = newDevices;

        bool thresholdsChanged = config.Thresholds != _thresholds;
        _thresholds = config.Thresholds;
        if (thresholdsChanged)
        {
            foreach (var zone in order.Where(z => kept.Contains(z.Config.Id)))
            {
                Reevaluate(zone, events, "임계치 변경");
            }
        }

        _zoneOrder = order;
        _zones = newZones;
        return events.Flush();
    }

    private static bool HasSameLayout(ZoneConfig a, ZoneConfig b)
        => a.DetectorKind == b.DetectorKind
        && a.BayCount == b.BayCount
        && a.LevelCount == b.LevelCount
        && a.ChannelId == b.ChannelId
        && a.BoardIds.SequenceEqual(b.BoardIds);

    // ------------------------------------------------------------------ 수신

    /// <summary>프레임 하나의 수신값을 판정합니다. 시각은 수신 시각(<see cref="ReceivedBatch.ReceivedAt"/>)을 씁니다.</summary>
    public IReadOnlyList<MonitoringEvent> Process(ReceivedBatch batch)
    {
        if (!_zones.TryGetValue(batch.ZoneId, out var zone))
            return []; // 설정 반영 직전·직후에 들어온 값

        var events = new EventCollector(batch.ReceivedAt);

        if (_devices.TryGetValue((batch.ChannelId, batch.SourceId), out var device) && device.Zone == zone)
        {
            device.LastSeen = batch.ReceivedAt;
            if (device.Offline)
            {
                device.Offline = false;
                SetDeviceOverlay(device, offline: false);
                events.AddDevice(MonitoringEventChange.Cleared, zone.Config, device.Coverage, DescribeRange(device.Coverage));
            }
        }

        lock (zone.Gate)
        {
            double? average = zone.Average();
            var config = zone.Config;

            foreach (var reading in batch.Readings)
            {
                var location = reading.Location;
                if (location.ZoneId != config.Id
                    || location.Bay < 1 || location.Bay > config.BayCount
                    || location.Level < 0 || location.Level >= config.LevelCount)
                {
                    continue;
                }

                ref var cell = ref zone.Cells[zone.IndexOf(location.Bay, location.Level)];
                var previous = cell.Evaluation;
                var next = _evaluator.Evaluate(reading.Condition, reading.Temperature, previous, _thresholds, average);

                cell.Evaluation = next;
                cell.Condition = reading.Condition;
                cell.Temperature = reading.Temperature;
                cell.LastReceivedAt = batch.ReceivedAt;
                cell.HasReading = true;
                cell.Version = zone.Version = ++_version;

                // 1분 집계
                cell.MinuteCount++;
                cell.MinuteWorst = cell.MinuteCount == 1 ? next.Status : StatusSeverity.Worse(cell.MinuteWorst, next.Status);
                if (reading.Temperature is double t && (cell.MinuteMax is not double max || t > max)) cell.MinuteMax = t;

                // 정밀 기록: 화재·주의 중이거나 막 벗어난 값 (해제 순간의 값도 남김)
                if (_sampleSink != null && (IsAlarmOrWarning(previous.Status) || IsAlarmOrWarning(next.Status)))
                {
                    _sampleSink.Add(new AlarmSample(batch.ReceivedAt, config.Id, location.Bay, location.Level, batch.SourceId,
                        next.Status, IsAlarmOrWarning(next.Status) ? next.Cause : previous.Cause, reading.Condition, reading.Temperature, average));
                }

                events.AddTransition(config, batch.SourceId, location, previous, next, reading.Temperature, average, detail: null);
            }
        }

        return events.Flush();
    }

    private static bool IsAlarmOrWarning(DetectorStatus status) => status is DetectorStatus.Alarm or DetectorStatus.Warning;

    // ------------------------------------------------------------------ 1분 측정값

    /// <summary>
    /// 지난 1분 동안 모은 칸별 측정값과 구역 요약을 꺼내고 집계를 비웁니다. 처리 루프에서만 부릅니다.
    /// </summary>
    /// <param name="minute">집계한 1분의 시작 시각</param>
    public TelemetryMinute CollectMinute(DateTimeOffset minute)
    {
        var zoneOrder = _zoneOrder;
        var detectors = new List<DetectorMinute>();
        var zones = new List<ZoneMinute>(zoneOrder.Count);
        Span<int> counts = stackalloc int[6];

        foreach (var zone in zoneOrder)
        {
            lock (zone.Gate)
            {
                counts.Clear();
                double sum = 0;
                int samples = 0;
                double? zoneMax = null;

                for (int i = 0; i < zone.Cells.Length; i++)
                {
                    ref var cell = ref zone.Cells[i];
                    counts[(int)cell.DisplayStatus]++;
                    if (cell.AverageSample is double t)
                    {
                        sum += t;
                        samples++;
                    }

                    if (cell.MinuteCount == 0) continue;

                    var location = zone.LocationOf(i);
                    detectors.Add(new DetectorMinute(zone.Config.Id, location.Bay, location.Level, cell.MinuteWorst, cell.MinuteMax, cell.MinuteCount));
                    if (cell.MinuteMax is double m && (zoneMax is not double zm || m > zm)) zoneMax = m;

                    cell.MinuteCount = 0;
                    cell.MinuteMax = null;
                    cell.MinuteWorst = DetectorStatus.Unknown;
                }

                zones.Add(new ZoneMinute(
                    zone.Config.Id, zone.Config.Name, zone.Cells.Length,
                    samples > 0 ? sum / samples : null, zoneMax,
                    counts[(int)DetectorStatus.Normal], counts[(int)DetectorStatus.Warning], counts[(int)DetectorStatus.Alarm],
                    counts[(int)DetectorStatus.Fault], counts[(int)DetectorStatus.Offline], counts[(int)DetectorStatus.Unknown]));
            }
        }

        return new TelemetryMinute(minute, detectors, zones);
    }

    // ------------------------------------------------------------------ 장비 통신 두절

    /// <summary>
    /// 장비별 마지막 수신 시각을 확인해 두절 판정 시간을 넘긴 장비를 두절로 바꿉니다. 처리 루프가 1초마다 부릅니다.
    /// </summary>
    public IReadOnlyList<MonitoringEvent> CheckDevices(DateTimeOffset now)
    {
        var events = new EventCollector(now);

        foreach (var device in _devices.Values)
        {
            if (device.Offline) continue;

            var since = device.LastSeen ?? device.WatchStart;
            var elapsed = now - since;
            if (elapsed <= device.Timeout) continue;

            device.Offline = true;
            SetDeviceOverlay(device, offline: true);

            string reason = device.LastSeen == null
                ? $"시작 후 {device.Timeout.TotalSeconds:0}초 동안 수신 없음"
                : $"{device.Timeout.TotalSeconds:0}초 넘게 수신 없음";
            events.AddDevice(MonitoringEventChange.Raised, device.Zone.Config, device.Coverage, $"{DescribeRange(device.Coverage)}, {reason}");
        }

        return events.Flush();
    }

    private void SetDeviceOverlay(DeviceState device, bool offline)
    {
        var zone = device.Zone;
        var c = device.Coverage;
        lock (zone.Gate)
        {
            for (int bay = c.FirstBay; bay <= Math.Min(c.LastBay, zone.Config.BayCount); bay++)
            {
                for (int level = c.FirstLevel; level <= Math.Min(c.LastLevel, zone.Config.LevelCount - 1); level++)
                {
                    ref var cell = ref zone.Cells[zone.IndexOf(bay, level)];
                    cell.DeviceOffline = offline;
                    cell.Version = zone.Version = ++_version;
                }
            }
        }
    }

    private static string DescribeRange(DeviceCoverage c) => $"{c.FirstBay}~{c.LastBay}연";

    // ------------------------------------------------------------------ 다시 판정·해제

    private void Reevaluate(ZoneState zone, EventCollector events, string detail)
    {
        lock (zone.Gate)
        {
            double? average = zone.Average();
            for (int i = 0; i < zone.Cells.Length; i++)
            {
                ref var cell = ref zone.Cells[i];
                if (!cell.HasReading) continue;

                var previous = cell.Evaluation;
                var next = _evaluator.Evaluate(cell.Condition, cell.Temperature, previous, _thresholds, average);
                if (next == previous) continue;

                cell.Evaluation = next;
                cell.Version = zone.Version = ++_version;
                events.AddTransition(zone.Config, null, zone.LocationOf(i), previous, next, cell.Temperature, average, detail);
            }
        }
    }

    /// <summary>구역이 바뀌거나 지워질 때 진행 중이던 화재·주의·고장·두절을 해제 이벤트로 남긴다.</summary>
    private static void ClearZone(ZoneState zone, EventCollector events, string detail)
    {
        lock (zone.Gate)
        {
            for (int i = 0; i < zone.Cells.Length; i++)
            {
                var cell = zone.Cells[i];
                if (!cell.HasReading) continue;
                events.AddTransition(zone.Config, null, zone.LocationOf(i), cell.Evaluation, default, cell.Temperature, null, detail);
            }
        }
    }

    // ------------------------------------------------------------------ 읽기

    public IReadOnlyList<ZoneStatusSummary> GetZoneSummaries()
    {
        var zones = _zoneOrder;
        var result = new List<ZoneStatusSummary>(zones.Count);
        Span<int> counts = stackalloc int[6];
        foreach (var zone in zones)
        {
            lock (zone.Gate)
            {
                counts.Clear();
                double sum = 0, max = double.MinValue;
                int samples = 0;
                foreach (var cell in zone.Cells)
                {
                    counts[(int)cell.DisplayStatus]++;
                    if (cell.AverageSample is double t)
                    {
                        sum += t;
                        samples++;
                        if (t > max) max = t;
                    }
                }

                result.Add(new ZoneStatusSummary(
                    zone.Config, zone.LayoutVersion,
                    counts[(int)DetectorStatus.Unknown], counts[(int)DetectorStatus.Normal], counts[(int)DetectorStatus.Warning],
                    counts[(int)DetectorStatus.Alarm], counts[(int)DetectorStatus.Fault], counts[(int)DetectorStatus.Offline],
                    samples > 0 ? sum / samples : null,
                    samples > 0 ? max : null));
            }
        }
        return result;
    }

    public long CopyChanges(int zoneId, long sinceVersion, ICollection<DetectorCellView> changes)
    {
        if (!_zones.TryGetValue(zoneId, out var zone)) return -1;

        lock (zone.Gate)
        {
            bool all = sinceVersion <= 0;
            if (!all && sinceVersion >= zone.Version) return zone.Version;

            for (int i = 0; i < zone.Cells.Length; i++)
            {
                var cell = zone.Cells[i];
                if (!all && cell.Version <= sinceVersion) continue;

                var location = zone.LocationOf(i);
                changes.Add(new DetectorCellView(
                    location.Bay, location.Level, cell.DisplayStatus, cell.Evaluation.Cause,
                    cell.Temperature, cell.LastReceivedAt, cell.DeviceOffline));
            }
            return zone.Version;
        }
    }

    // ------------------------------------------------------------------ 내부 상태

    private struct Cell
    {
        public Evaluation Evaluation;          // 기본값: 수신 전
        public ReportedCondition Condition;
        public double? Temperature;
        public DateTimeOffset? LastReceivedAt;
        public bool HasReading;
        public bool DeviceOffline;
        public long Version;

        // 1분 집계 (CollectMinute가 비움)
        public int MinuteCount;
        public DetectorStatus MinuteWorst;
        public double? MinuteMax;

        /// <summary>장비가 끊기면 두절로 보이되, 화재는 화재로 남긴다.</summary>
        public readonly DetectorStatus DisplayStatus
            => DeviceOffline && Evaluation.Status != DetectorStatus.Alarm ? DetectorStatus.Offline : Evaluation.Status;

        /// <summary>구역 평균에 넣을 온도 (온도를 믿을 수 있고 장비가 연결된 칸만)</summary>
        public readonly double? AverageSample
            => !DeviceOffline && Temperature is double t
               && Condition is ReportedCondition.Normal or ReportedCondition.SmokeDetected or ReportedCondition.GasDetected
                ? t
                : null;
    }

    private sealed class ZoneState(ZoneConfig config)
    {
        public readonly Lock Gate = new();
        public ZoneConfig Config = config;
        public readonly Cell[] Cells = new Cell[config.BayCount * config.LevelCount];
        public long Version;
        public long LayoutVersion;

        public int IndexOf(int bay, int level) => (bay - 1) * Config.LevelCount + level;

        public DetectorLocation LocationOf(int index)
            => new(Config.Id, index / Config.LevelCount + 1, index % Config.LevelCount);

        /// <summary>
        /// 구역 평균 온도. 프레임마다 새로 더한다 (구역당 수백~수천 칸이라 가볍고, 누적 합계의 오차가 쌓이지 않음).
        /// </summary>
        public double? Average(int minSamples = MinSamplesForDelta)
        {
            double sum = 0;
            int count = 0;
            foreach (var cell in Cells)
            {
                if (cell.AverageSample is double t)
                {
                    sum += t;
                    count++;
                }
            }
            return count >= minSamples ? sum / count : null;
        }
    }

    private sealed class DeviceState(DeviceCoverage coverage, ZoneState zone, TimeSpan timeout, DateTimeOffset watchStart)
    {
        public DeviceCoverage Coverage { get; } = coverage;
        public ZoneState Zone { get; } = zone;
        public TimeSpan Timeout { get; set; } = timeout;
        public DateTimeOffset WatchStart { get; } = watchStart;
        public DateTimeOffset? LastSeen { get; set; }
        public bool Offline { get; set; }
    }

    /// <summary>
    /// 작업 하나(프레임 하나·두절 확인 한 번·설정 반영 한 번)에서 생긴 이벤트를 모은다.
    /// 화재·주의는 감지기마다 한 건, 고장·감지기 두절은 장비별로 묶어 한 건으로 만든다.
    /// </summary>
    private sealed class EventCollector(DateTimeOffset time)
    {
        private readonly List<MonitoringEvent> _single = [];
        private readonly Dictionary<(MonitoringEventCategory, MonitoringEventChange, int ZoneId, string? SourceId, string? Detail), (ZoneConfig Zone, List<DetectorLocation> Locations)> _grouped = [];
        private readonly List<MonitoringEvent> _devices = [];

        public void AddDevice(MonitoringEventChange change, ZoneConfig zone, DeviceCoverage coverage, string detail)
            => _devices.Add(new MonitoringEvent(time, MonitoringEventCategory.DeviceOffline, change, zone.Id, zone.Name,
                coverage.SourceId, [], DetectorCause.None, null, null, detail));

        public void AddTransition(ZoneConfig zone, string? sourceId, DetectorLocation location,
            Evaluation previous, Evaluation next, double? temperature, double? average, string? detail)
        {
            if (previous.Status == next.Status)
            {
                if (previous.Cause != next.Cause && CategoryOf(next.Status) is MonitoringEventCategory category)
                    AddSingle(category, MonitoringEventChange.Changed, zone, sourceId, location, next.Cause, temperature, average, detail);
                return;
            }

            if (CategoryOf(previous.Status) is MonitoringEventCategory cleared)
                Add(cleared, MonitoringEventChange.Cleared, zone, sourceId, location, previous.Cause, temperature, average, detail);

            if (CategoryOf(next.Status) is MonitoringEventCategory raised)
                Add(raised, MonitoringEventChange.Raised, zone, sourceId, location, next.Cause, temperature, average, detail);
        }

        private void Add(MonitoringEventCategory category, MonitoringEventChange change, ZoneConfig zone, string? sourceId,
            DetectorLocation location, DetectorCause cause, double? temperature, double? average, string? detail)
        {
            if (category is MonitoringEventCategory.Alarm or MonitoringEventCategory.Warning)
            {
                AddSingle(category, change, zone, sourceId, location, cause, temperature, average, detail);
                return;
            }

            var key = (category, change, zone.Id, sourceId, detail);
            if (!_grouped.TryGetValue(key, out var group))
            {
                group = (zone, []);
                _grouped[key] = group;
            }
            group.Locations.Add(location);
        }

        private void AddSingle(MonitoringEventCategory category, MonitoringEventChange change, ZoneConfig zone, string? sourceId,
            DetectorLocation location, DetectorCause cause, double? temperature, double? average, string? detail)
            => _single.Add(new MonitoringEvent(time, category, change, zone.Id, zone.Name, sourceId, [location], cause, temperature, average, detail));

        private static MonitoringEventCategory? CategoryOf(DetectorStatus status) => status switch
        {
            DetectorStatus.Alarm => MonitoringEventCategory.Alarm,
            DetectorStatus.Warning => MonitoringEventCategory.Warning,
            DetectorStatus.Fault => MonitoringEventCategory.Fault,
            DetectorStatus.Offline => MonitoringEventCategory.DetectorOffline,
            _ => null,
        };

        /// <summary>장비 복구 → 화재 → 주의 → 고장·감지기 두절 묶음 → 장비 두절 순서로 돌려준다.</summary>
        public IReadOnlyList<MonitoringEvent> Flush()
        {
            if (_single.Count == 0 && _grouped.Count == 0 && _devices.Count == 0) return [];

            var result = new List<MonitoringEvent>(_single.Count + _grouped.Count + _devices.Count);
            result.AddRange(_devices.Where(e => e.Change == MonitoringEventChange.Cleared));
            result.AddRange(_single.Where(e => e.Category == MonitoringEventCategory.Alarm));
            result.AddRange(_single.Where(e => e.Category == MonitoringEventCategory.Warning));
            foreach (var ((category, change, _, sourceId, detail), (zone, locations)) in _grouped)
            {
                result.Add(new MonitoringEvent(time, category, change, zone.Id, zone.Name, sourceId, locations, DetectorCause.None, null, null, detail));
            }
            result.AddRange(_devices.Where(e => e.Change != MonitoringEventChange.Cleared));
            return result;
        }
    }
}
