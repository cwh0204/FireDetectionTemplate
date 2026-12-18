using Dapper;
using DuckDB.NET.Data;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Storage;
using FireDetectionTemplate.Services.Storage;
using FireDetectionTemplate.Tests.TestSupport;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Tests.Services.Storage;

/// <summary>
/// 월별 측정값·구역 요약 파일 쓰기와 정리 (임시 폴더, 고정 시계: 현지 = UTC).
/// </summary>
public sealed class TelemetryStorageTests : IDisposable
{
    private static readonly DateTimeOffset Dec18 = new(2026, 12, 18, 9, 30, 0, TimeSpan.Zero);

    private readonly TempDirectory _directory = new();
    private readonly FixedTimeProvider _time = new(Dec18);
    private readonly ListLogger _log = new();
    private readonly FakeDiskSpace _disk = new();
    private readonly TelemetryFileStore _store;

    public TelemetryStorageTests()
    {
        _store = new TelemetryFileStore(TelemetryDir, SummaryDir, _time, _log);
    }

    public void Dispose()
    {
        _store.Dispose();
        _directory.Dispose();
    }

    private string TelemetryDir => _directory.Combine("telemetry");
    private string SummaryDir => _directory.Combine("summary");

    private static TelemetryMinute Minute(DateTimeOffset at, params DetectorMinute[] detectors)
        => new(at, detectors, [new ZoneMinute(1, "1라인", 128, 25.123, 41.0, 120, 1, 1, 0, 0, 6)]);

    private T Query<T>(string directory, string month, string sql)
    {
        _store.Close(); // 열린 파일을 닫아야 다른 연결로 읽을 수 있음
        using var connection = new DuckDBConnection($"Data Source={Path.Combine(directory, month + ".duckdb")}");
        connection.Open();
        return connection.ExecuteScalar<T>(sql)!;
    }

    private TelemetryMaintenance Maintenance() => new(TelemetryDir, SummaryDir, _disk, _time, _log);

    private void Touch(string directory, params string[] names)
    {
        Directory.CreateDirectory(directory);
        foreach (var name in names) File.WriteAllBytes(Path.Combine(directory, name), new byte[10]);
    }

    private static List<string> Names(string directory)
        => Directory.Exists(directory) ? Directory.GetFiles(directory).Select(f => Path.GetFileName(f)).Order().ToList() : [];

    // ------------------------------------------------------------------ 쓰기

    [Fact]
    public void 측정값은_현지_달_파일에_0점1도_단위로_쓴다()
    {
        _store.Write(Minute(Dec18, new DetectorMinute(1, 3, 1, DetectorStatus.Alarm, 41.26, 15), new DetectorMinute(1, 4, 1, DetectorStatus.Fault, null, 15)));

        Assert.Equal(["2026-12.duckdb"], Names(TelemetryDir).Where(n => !n.EndsWith(".wal")));
        Assert.Equal(2L, Query<long>(TelemetryDir, "2026-12", "SELECT count(*) FROM detector_minutes"));
        Assert.Equal(413, Query<int>(TelemetryDir, "2026-12", "SELECT max_temp_x10 FROM detector_minutes WHERE bay = 3"));
        Assert.Equal("Alarm", Query<string>(TelemetryDir, "2026-12", "SELECT worst_status FROM detector_minutes WHERE bay = 3"));
        Assert.Equal(1L, Query<long>(TelemetryDir, "2026-12", "SELECT count(*) FROM detector_minutes WHERE max_temp_x10 IS NULL"));
        Assert.Equal(new DateTime(2026, 12, 18, 9, 30, 0), Query<DateTime>(TelemetryDir, "2026-12", "SELECT max(minute_at) FROM detector_minutes"));
    }

    [Fact]
    public void 구역_요약은_따로_요약_폴더에_쓴다()
    {
        _store.Write(Minute(Dec18));

        Assert.Empty(Names(TelemetryDir)); // 감지기 값이 없으면 측정값 파일은 만들지 않음
        Assert.Equal(1L, Query<long>(SummaryDir, "2026-12", "SELECT count(*) FROM zone_minutes WHERE zone_name = '1라인' AND alarm = 1 AND unknown = 6"));
        Assert.Equal(25.12, Query<double>(SummaryDir, "2026-12", "SELECT avg_temp FROM zone_minutes"));
    }

    [Fact]
    public void 달이_바뀌면_새_파일에_쓴다()
    {
        var detector = new DetectorMinute(1, 1, 0, DetectorStatus.Normal, 25.0, 15);
        _store.Write(Minute(new DateTimeOffset(2026, 11, 30, 23, 59, 0, TimeSpan.Zero), detector));
        _store.Write(Minute(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), detector));

        Assert.Equal(1L, Query<long>(TelemetryDir, "2026-11", "SELECT count(*) FROM detector_minutes"));
        Assert.Equal(1L, Query<long>(TelemetryDir, "2026-12", "SELECT count(*) FROM detector_minutes"));
    }

    [Fact]
    public void 손상된_파일은_옆으로_치우고_새로_만든다()
    {
        Touch(TelemetryDir, "2026-12.duckdb"); // DuckDB 파일이 아닌 내용

        _store.Write(Minute(Dec18, new DetectorMinute(1, 1, 0, DetectorStatus.Normal, 25.0, 15)));

        Assert.Contains(Names(TelemetryDir), n => n.StartsWith("2026-12.broken-"));
        Assert.Equal(1L, Query<long>(TelemetryDir, "2026-12", "SELECT count(*) FROM detector_minutes"));
        Assert.Contains(_log.At(LogLevel.Error), m => m.Contains("옮기고 새로 만듭니다"));
    }

    // ------------------------------------------------------------------ 정리

    [Fact]
    public void 달_전체가_보관_기간을_넘긴_파일만_지운다()
    {
        // 12월 18일, 측정값 90일 → 기준 9월 19일: 6월·8월은 지우고 9월(9/30까지 데이터)은 남김
        Touch(TelemetryDir, "2026-06.duckdb", "2026-08.duckdb", "2026-08.duckdb.wal", "2026-08.broken-20260815000000.duckdb", "2026-09.duckdb", "2026-12.duckdb", "readme.txt");

        Maintenance().Run(StorageSettings.Default, []);

        Assert.Equal(["2026-09.duckdb", "2026-12.duckdb", "readme.txt"], Names(TelemetryDir));
    }

    [Fact]
    public void 구역_요약은_구역_요약_보관_기간을_따른다()
    {
        Touch(SummaryDir, "2025-11.duckdb", "2026-01.duckdb");

        Maintenance().Run(StorageSettings.Default, []); // 365일 → 기준 2025-12-18

        Assert.Equal(["2026-01.duckdb"], Names(SummaryDir));
    }

    [Fact]
    public void 이번_달과_열어_둔_달은_보관_기간이_짧아도_지우지_않는다()
    {
        Touch(TelemetryDir, "2026-11.duckdb", "2026-12.duckdb");

        Maintenance().Run(StorageSettings.Default with { TelemetryRetentionDays = 7 }, ["2026-11"]);

        Assert.Equal(["2026-11.duckdb", "2026-12.duckdb"], Names(TelemetryDir));
    }

    [Fact]
    public void 여유_공간이_부족하면_가장_오래된_측정값부터_지우고_그다음_구역_요약을_지운다()
    {
        Touch(TelemetryDir, "2026-10.duckdb", "2026-11.duckdb", "2026-12.duckdb");
        Touch(SummaryDir, "2026-01.duckdb", "2026-12.duckdb");
        _disk.Free = [5, 6, 7, 8, 11]; // GB, 지울 때마다 다음 값

        Maintenance().Run(StorageSettings.Default, []); // 기준 10GB

        Assert.Equal(["2026-12.duckdb"], Names(TelemetryDir));
        Assert.Equal(["2026-12.duckdb"], Names(SummaryDir));
        Assert.Contains(_log.At(LogLevel.Warning), m => m.Contains("가장 오래된 측정값 2026-10"));
        Assert.Contains(_log.At(LogLevel.Warning), m => m.Contains("가장 오래된 구역 요약 2026-01"));
    }

    [Fact]
    public void 지울_파일이_없으면_경고만_남기고_멈춘다()
    {
        Touch(TelemetryDir, "2026-12.duckdb");
        _disk.Free = [1];

        Maintenance().Run(StorageSettings.Default, []);

        Assert.Equal(["2026-12.duckdb"], Names(TelemetryDir));
        Assert.Contains(_log.At(LogLevel.Warning), m => m.Contains("더 지울 측정값 파일이 없습니다"));
    }

    private sealed class FakeDiskSpace : IDiskSpace
    {
        private int _calls;

        /// <summary>부를 때마다 차례로 돌려줄 GB (마지막 값 반복). 비어 있으면 충분함.</summary>
        public long[] Free { get; set; } = [];

        public long? GetAvailableBytes(string path)
        {
            if (Free.Length == 0) return long.MaxValue;
            long gb = Free[Math.Min(_calls++, Free.Length - 1)];
            return gb * 1024 * 1024 * 1024;
        }
    }
}
