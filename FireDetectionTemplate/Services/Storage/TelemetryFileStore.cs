using System.Globalization;
using System.IO;
using Dapper;
using DuckDB.NET.Data;
using FireDetectionTemplate.Models.Storage;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Services.Storage;

/// <summary>
/// 1분 측정값을 월별 파일에 씁니다: 감지기 측정값은 <c>telemetry/yyyy-MM.duckdb</c>, 구역 요약은 <c>summary/yyyy-MM.duckdb</c>.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>달은 현지 시각 기준입니다. 쓰는 달의 파일만 열어 두고, 달이 바뀌면 닫고 새 파일을 엽니다.</item>
/// <item>파일이 손상돼 열리지 않으면 <c>yyyy-MM.broken-시각.duckdb</c>로 이름을 바꿔 두고 새로 만듭니다
///       (<c>app.duckdb</c>와 다른 달 파일은 영향 없음). 치운 파일도 그 달의 보관 기간이 지나면 같이 지워집니다.</item>
/// <item>온도는 0.1℃ 단위 정수(SMALLINT)로 저장해 파일 크기를 줄입니다.</item>
/// </list>
/// 한 스레드에서만 씁니다 (<see cref="TelemetryRecorder"/>가 잠금으로 보호).
/// </remarks>
public sealed class TelemetryFileStore : IDisposable
{
    public const string DetectorTable = "detector_minutes";
    public const string ZoneTable = "zone_minutes";

    private const string DetectorSchema = """
        CREATE TABLE IF NOT EXISTS detector_minutes (
            minute_at     TIMESTAMP NOT NULL,
            zone_id       INTEGER NOT NULL,
            bay           SMALLINT NOT NULL,
            level         SMALLINT NOT NULL,
            worst_status  VARCHAR NOT NULL,
            max_temp_x10  SMALLINT,
            reading_count SMALLINT NOT NULL
        );
        """;

    private const string ZoneSchema = """
        CREATE TABLE IF NOT EXISTS zone_minutes (
            minute_at      TIMESTAMP NOT NULL,
            zone_id        INTEGER NOT NULL,
            zone_name      VARCHAR NOT NULL,
            detector_count INTEGER NOT NULL,
            avg_temp       DOUBLE,
            max_temp       DOUBLE,
            normal         INTEGER NOT NULL,
            warning        INTEGER NOT NULL,
            alarm          INTEGER NOT NULL,
            fault          INTEGER NOT NULL,
            offline        INTEGER NOT NULL,
            unknown        INTEGER NOT NULL
        );
        """;

    private readonly TimeProvider _timeProvider;
    private readonly MonthlyDatabase _detectors;
    private readonly MonthlyDatabase _zones;

    public TelemetryFileStore(string telemetryDirectory, string summaryDirectory, TimeProvider timeProvider, ILogger logger)
    {
        _timeProvider = timeProvider;
        _detectors = new MonthlyDatabase(telemetryDirectory, DetectorSchema, "측정값", timeProvider, logger);
        _zones = new MonthlyDatabase(summaryDirectory, ZoneSchema, "구역 요약", timeProvider, logger);
    }

    /// <summary>지금 열어 둔 달 (정리할 때 지우지 않음)</summary>
    public IEnumerable<string> OpenMonths => new[] { _detectors.Month, _zones.Month }.OfType<string>();

    public static string MonthKey(DateTime local) => local.ToString("yyyy-MM", CultureInfo.InvariantCulture);

    public void Write(TelemetryMinute minute)
    {
        var local = LocalTime.ToLocal(minute.Minute, _timeProvider.LocalTimeZone);
        string month = MonthKey(local);

        if (minute.Detectors.Count > 0)
        {
            using var appender = _detectors.Open(month).CreateAppender(DetectorTable);
            foreach (var d in minute.Detectors)
            {
                appender.CreateRow()
                    .AppendValue((DateTime?)local)
                    .AppendValue((int?)d.ZoneId)
                    .AppendValue((short?)d.Bay)
                    .AppendValue((short?)d.Level)
                    .AppendValue(d.WorstStatus.ToString())
                    .AppendValue(d.MaxTemperature is double t ? (short?)Math.Clamp(Math.Round(t * 10), short.MinValue, short.MaxValue) : null)
                    .AppendValue((short?)Math.Min(d.ReadingCount, short.MaxValue))
                    .EndRow();
            }
        }

        if (minute.Zones.Count > 0)
        {
            using var appender = _zones.Open(month).CreateAppender(ZoneTable);
            foreach (var z in minute.Zones)
            {
                appender.CreateRow()
                    .AppendValue((DateTime?)local)
                    .AppendValue((int?)z.ZoneId)
                    .AppendValue(z.ZoneName)
                    .AppendValue((int?)z.DetectorCount)
                    .AppendValue(z.AverageTemperature is double a ? Math.Round(a, 2) : (double?)null)
                    .AppendValue(z.MaxTemperature)
                    .AppendValue((int?)z.Normal)
                    .AppendValue((int?)z.Warning)
                    .AppendValue((int?)z.Alarm)
                    .AppendValue((int?)z.Fault)
                    .AppendValue((int?)z.Offline)
                    .AppendValue((int?)z.Unknown)
                    .EndRow();
            }
        }
    }

    /// <summary>열어 둔 파일을 닫습니다 (쓰기 실패 뒤 다시 열 때, 종료할 때).</summary>
    public void Close()
    {
        _detectors.Close();
        _zones.Close();
    }

    public void Dispose() => Close();

    /// <summary>한 종류의 월별 파일. 쓰는 달의 연결 하나를 열어 둔다.</summary>
    private sealed class MonthlyDatabase(string directory, string schema, string kind, TimeProvider timeProvider, ILogger logger)
    {
        private DuckDBConnection? _connection;

        public string? Month { get; private set; }

        public DuckDBConnection Open(string month)
        {
            if (_connection != null && Month == month) return _connection;

            Close();
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, month + ".duckdb");
            try
            {
                _connection = Connect(path);
            }
            catch (Exception ex) when (File.Exists(path))
            {
                // 다른 프로그램이 파일을 잡고 있으면 이름 바꾸기도 실패하므로 그대로 오류로 올라간다.
                string stamp = timeProvider.GetLocalNow().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
                string broken = Path.Combine(directory, $"{month}.broken-{stamp}.duckdb");
                File.Move(path, broken);
                if (File.Exists(path + ".wal")) File.Move(path + ".wal", broken + ".wal");
                logger.LogError(ex, "{Kind} 파일 {Path}을(를) 열 수 없어 {Broken}(으)로 옮기고 새로 만듭니다", kind, path, Path.GetFileName(broken));
                _connection = Connect(path);
            }

            Month = month;
            return _connection;
        }

        private DuckDBConnection Connect(string path)
        {
            var connection = new DuckDBConnection($"Data Source={path}");
            try
            {
                connection.Open();
                connection.Execute(schema);
                return connection;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }

        public void Close()
        {
            _connection?.Dispose();
            _connection = null;
            Month = null;
        }
    }
}
