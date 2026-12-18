using System.Data.Common;
using Dapper;
using FireDetectionTemplate.Models.Alarms;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Models.Storage;
using FireDetectionTemplate.Services.Storage;
using FireDetectionTemplate.Tests.TestSupport;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Tests.Services.Storage;

/// <summary>
/// 이벤트·사용자 조작·경보 정밀 기록·확인 안 한 화재를 실제 DuckDB 파일(임시 폴더)에 쓰고 읽습니다.
/// 시각은 고정 시계(현지 = UTC)를 씁니다.
/// </summary>
public sealed class EventRecorderTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    private readonly TestDatabase _database = new();
    private readonly FlakyFactory _factory;
    private readonly FixedTimeProvider _time = new(T0);
    private readonly FakeStorageSettings _settings = new();
    private readonly ListLogger _log = new();
    private readonly EventRecorder _recorder;

    public EventRecorderTests()
    {
        _factory = new FlakyFactory(_database.Factory);
        _recorder = new EventRecorder(new EventRepository(_factory, _time), _settings, _time, new Logger<EventRecorder>(_log));
    }

    public void Dispose()
    {
        _recorder.Dispose();
        _database.Dispose();
    }

    private DbConnection Open() => _database.Factory.OpenConnection();

    private static MonitoringEvent Fire(MonitoringEventChange change, double seconds, int bay = 3, int level = 1)
        => new(T0.AddSeconds(seconds), MonitoringEventCategory.Alarm, change, 1, "1라인", "001",
            [new DetectorLocation(1, bay, level)], DetectorCause.Smoke | DetectorCause.HighTemperature, 65.5, 25.0, null);

    private static FireAlarmEntry PendingFire(int bay, DateTimeOffset? clearedAt = null)
        => new(7, 1, "1라인", new DetectorLocation(1, bay, 2), "001", DetectorCause.Smoke, 27.5, T0.AddMinutes(-5), clearedAt, null, 2, null);

    // ------------------------------------------------------------------ 이벤트

    [Fact]
    public void 화재_이벤트를_감지기_위치와_읽을_수_있는_문구로_저장한다()
    {
        _recorder.Handle(Fire(MonitoringEventChange.Raised, 1));

        Assert.True(_recorder.Flush());

        using var connection = Open();
        var row = connection.QuerySingle("SELECT * FROM events");
        Assert.Equal(("Alarm", "Raised", 1, "1라인", "001"), ((string)row.category, (string)row.change_kind, (int)row.zone_id, (string)row.zone_name, (string)row.source_id));
        Assert.Equal((3, 1, 1, "3-1"), ((int)row.bay, (int)row.level, (int)row.location_count, (string)row.locations));
        Assert.Equal("Smoke, HighTemperature", (string)row.cause);
        Assert.Equal(65.5, (double)row.temperature);
        Assert.Equal(T0.AddSeconds(1).DateTime, (DateTime)row.occurred_at);
        Assert.StartsWith("[화재 발생] 1라인, 3연 1단", (string)row.message);
    }

    [Fact]
    public void 묶음_이벤트는_위치_목록을_남기고_한_칸_위치는_비운다()
    {
        _recorder.Handle(new MonitoringEvent(T0, MonitoringEventCategory.Fault, MonitoringEventChange.Raised, 1, "1라인", "001",
            [new DetectorLocation(1, 3, 0), new DetectorLocation(1, 4, 1)], DetectorCause.None, null, null, null));
        _recorder.Flush();

        using var connection = Open();
        var row = connection.QuerySingle("SELECT bay, location_count, locations, cause FROM events");
        Assert.Null(row.bay);
        Assert.Equal((2, "3-0,4-1"), ((int)row.location_count, (string)row.locations));
        Assert.Null(row.cause);
    }

    [Fact]
    public void 사용자_조작은_Operator로_저장한다()
    {
        _recorder.RecordOperatorAction(new OperatorAction(T0, OperatorActionKind.FireAcknowledged, 1, "1라인",
            new DetectorLocation(1, 5, 3), "[화재 확인] 1라인, 5연 3단, 발생 중"));
        _recorder.Flush();

        using var connection = Open();
        var row = connection.QuerySingle("SELECT category, change_kind, bay, level, message FROM events");
        Assert.Equal((EventRecord.OperatorCategory, "FireAcknowledged", 5, 3), ((string)row.category, (string)row.change_kind, (int)row.bay, (int)row.level));
        Assert.Equal("[화재 확인] 1라인, 5연 3단, 발생 중", (string)row.message);
    }

    [Fact]
    public void 이벤트는_받은_순서대로_번호가_붙는다()
    {
        _recorder.Handle(Fire(MonitoringEventChange.Raised, 1));
        _recorder.Handle(Fire(MonitoringEventChange.Cleared, 2));
        _recorder.Flush();
        _recorder.Handle(Fire(MonitoringEventChange.Raised, 3));
        _recorder.Flush();

        using var connection = Open();
        var changes = connection.Query<string>("SELECT change_kind FROM events ORDER BY id").ToList();
        Assert.Equal(["Raised", "Cleared", "Raised"], changes);
    }

    // ------------------------------------------------------------------ 실패·재시도

    [Fact]
    public void DB_쓰기가_실패하면_남겨_뒀다가_다음에_쓴다()
    {
        _factory.Fail = true;
        _recorder.Handle(Fire(MonitoringEventChange.Raised, 1));

        Assert.False(_recorder.Flush());
        Assert.Contains(_log.At(LogLevel.Error), m => m.Contains("다시 씁니다"));

        _factory.Fail = false;
        _recorder.Handle(Fire(MonitoringEventChange.Cleared, 2));
        Assert.True(_recorder.Flush());

        using var connection = Open();
        Assert.Equal(["Raised", "Cleared"], connection.Query<string>("SELECT change_kind FROM events ORDER BY id"));
        Assert.Contains(_log.At(LogLevel.Information), m => m.Contains("다시 됩니다"));
    }

    [Fact]
    public void 쌓인_양이_한도를_넘으면_오래된_것부터_버리고_오류를_남긴다()
    {
        _factory.Fail = true;
        for (int i = 0; i < EventRecorder.MaxQueued + 5; i++) _recorder.Handle(Fire(MonitoringEventChange.Raised, i));

        _recorder.Flush();

        Assert.Contains(_log.At(LogLevel.Error), m => m.Contains("5건을 버렸습니다"));
    }

    // ------------------------------------------------------------------ 확인 안 한 화재

    [Fact]
    public void 확인_안_한_화재_목록을_저장하고_다시_읽는다()
    {
        _recorder.SavePendingFires([PendingFire(5), PendingFire(6, clearedAt: T0)]);
        _recorder.Flush();

        var loaded = _recorder.LoadPendingFires();

        Assert.Equal(2, loaded.Count);
        var first = loaded.Single(f => f.Location.Bay == 5);
        Assert.Equal((0L, 1, "1라인", new DetectorLocation(1, 5, 2), "001"), (first.Id, first.ZoneId, first.ZoneName, first.Location, first.SourceId));
        Assert.Equal((DetectorCause.Smoke, 27.5, T0.AddMinutes(-5), (DateTimeOffset?)null, 2), (first.Cause, first.Temperature, first.RaisedAt, first.ClearedAt, first.Occurrences));
        Assert.Equal(T0, loaded.Single(f => f.Location.Bay == 6).ClearedAt);
    }

    [Fact]
    public void 확인_안_한_화재는_마지막_목록으로_통째로_바뀐다()
    {
        _recorder.SavePendingFires([PendingFire(5), PendingFire(6)]);
        _recorder.Flush();
        _recorder.SavePendingFires([PendingFire(7)]);
        _recorder.SavePendingFires([]); // 그사이 모두 확인
        _recorder.Flush();

        Assert.Empty(_recorder.LoadPendingFires());
    }

    // ------------------------------------------------------------------ 경보 정밀 기록

    [Fact]
    public void 경보_정밀_기록을_저장하고_보관_기간이_지나면_지운다()
    {
        _recorder.Add(new AlarmSample(T0.AddDays(-400), 1, 3, 0, "001", DetectorStatus.Alarm, DetectorCause.Smoke, ReportedCondition.SmokeDetected, 26.0, 25.0));
        _recorder.Add(new AlarmSample(T0.AddSeconds(-1), 1, 3, 0, "001", DetectorStatus.Normal, DetectorCause.Smoke, ReportedCondition.Normal, 25.0, null));
        _recorder.Flush();

        using (var connection = Open())
        {
            var latest = connection.QuerySingle("SELECT status, cause, reported_condition, temperature, zone_average FROM alarm_samples ORDER BY sampled_at DESC LIMIT 1");
            Assert.Equal(("Normal", "Smoke", "Normal", 25.0), ((string)latest.status, (string)latest.cause, (string)latest.reported_condition, (double)latest.temperature));
            Assert.Null(latest.zone_average);
        }

        _recorder.Cleanup(); // 기본 365일

        using var check = Open();
        Assert.Equal(1L, check.ExecuteScalar<long>("SELECT count(*) FROM alarm_samples"));
    }

    // ------------------------------------------------------------------ 도움

    private sealed class FlakyFactory(IDbConnectionFactory inner) : IDbConnectionFactory
    {
        public bool Fail { get; set; }

        public DbConnection OpenConnection() => Fail ? throw new IOException("DB 잠김") : inner.OpenConnection();
    }

    private sealed class FakeStorageSettings : IStorageSettingsService
    {
        public StorageSettings Current { get; set; } = StorageSettings.Default;

        public event EventHandler? Changed { add { } remove { } }

        public void Load()
        {
        }

        public Task SaveAsync(StorageSettings settings) => throw new NotSupportedException();
    }
}
