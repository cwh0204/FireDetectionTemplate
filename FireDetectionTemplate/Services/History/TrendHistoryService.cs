using System.Data;
using System.Data.Common;
using System.IO;
using Dapper;
using DuckDB.NET.Data;
using FireDetectionTemplate.Models.History;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Services.Storage;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Services.History;

/// <summary>월별 측정값·구역 요약 파일에서 온도 추이를 읽습니다.</summary>
public interface ITrendHistoryService
{
    /// <summary>UI 스레드 밖에서 부릅니다. 취소하면 실행 중인 DB 조회도 멈춥니다.</summary>
    /// <exception cref="OperationCanceledException">취소된 경우</exception>
    TrendSeries Query(TrendQuery query, CancellationToken cancellationToken);
}

/// <remarks>
/// <list type="bullet">
/// <item>기간이 여러 달이면 달마다 파일을 열어 차례로 읽습니다. 없는 달과 읽지 못한 달은 건너뛰고 결과에 적습니다.</item>
/// <item>점이 <see cref="MaxPoints"/>개를 넘지 않게 시간을 묶고, 묶음의 <b>최고 온도</b>를 씁니다 (순간 고온이 사라지지 않게).</item>
/// <item>DuckDB 스레드를 <see cref="QueryThreads"/>개로 제한해 판정·수신이 CPU를 못 받는 일이 없게 합니다.</item>
/// <item>이번 달 파일은 저장 작업이 열어 두고 있습니다. 연결 문자열이 같으면 같은 DB 인스턴스를 나눠 쓰므로
///       <see cref="TelemetryFileStore"/>와 같은 형식으로 엽니다.</item>
/// </list>
/// </remarks>
public sealed class TrendHistoryService(
    string telemetryDirectory,
    string summaryDirectory,
    IDbConnectionFactory appDatabase,
    ILogger logger) : ITrendHistoryService
{
    public const int MaxPoints = 1500;
    public const int QueryThreads = 2;

    /// <summary>경보 정밀 기록을 같이 읽는 최대 기간</summary>
    public static readonly TimeSpan SampleRange = TimeSpan.FromHours(1);

    private static readonly int[] BucketMinutes = [1, 2, 5, 10, 30, 60, 180, 360, 720, 1440];

    public static TimeSpan ChooseBucket(TimeSpan range)
    {
        foreach (int minutes in BucketMinutes)
        {
            if (range.TotalMinutes / minutes <= MaxPoints) return TimeSpan.FromMinutes(minutes);
        }
        return TimeSpan.FromMinutes(BucketMinutes[^1]);
    }

    public TrendSeries Query(TrendQuery query, CancellationToken cancellationToken)
    {
        var bucket = ChooseBucket(query.To - query.From);
        string directory = query.IsDetector ? telemetryDirectory : summaryDirectory;

        var points = new List<TrendPoint>();
        var missing = new List<string>();
        var unreadable = new List<string>();

        for (var month = new DateTime(query.From.Year, query.From.Month, 1); month < query.To; month = month.AddMonths(1))
        {
            cancellationToken.ThrowIfCancellationRequested();

            string key = TelemetryFileStore.MonthKey(month);
            string path = Path.Combine(directory, key + ".duckdb");
            if (!File.Exists(path)) // 없는 파일을 열면 DuckDB가 빈 파일을 만들므로 먼저 확인
            {
                missing.Add(key);
                continue;
            }

            try
            {
                points.AddRange(ReadMonth(path, query, bucket, cancellationToken));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "추이 조회에서 {Path} 파일을 읽지 못해 건너뜁니다", path);
                unreadable.Add(key);
            }
        }

        var samples = query.IsDetector && query.To - query.From <= SampleRange
            ? ReadSamples(query)
            : [];
        cancellationToken.ThrowIfCancellationRequested();

        return new TrendSeries(query, bucket, points, samples, missing, unreadable);
    }

    private static List<TrendPoint> ReadMonth(string path, TrendQuery query, TimeSpan bucket, CancellationToken cancellationToken)
    {
        using var connection = new DuckDBConnection($"Data Source={path}");
        connection.Open();
        connection.Execute($"SET threads = {QueryThreads}");

        using var command = connection.CreateCommand();
        command.CommandText = query.IsDetector
            ? """
              SELECT time_bucket(to_minutes($bucket), minute_at) AS t, NULL::DOUBLE AS avg_temp, max(max_temp_x10) / 10.0::DOUBLE AS max_temp
              FROM detector_minutes
              WHERE zone_id = $zone AND bay = $bay AND level = $level AND minute_at >= $from AND minute_at < $to
              GROUP BY t ORDER BY t
              """
            : """
              SELECT time_bucket(to_minutes($bucket), minute_at) AS t, avg(avg_temp) AS avg_temp, max(max_temp) AS max_temp
              FROM zone_minutes
              WHERE zone_id = $zone AND minute_at >= $from AND minute_at < $to
              GROUP BY t ORDER BY t
              """;
        Add(command, "bucket", (long)bucket.TotalMinutes);
        Add(command, "zone", query.ZoneId);
        Add(command, "from", query.From);
        Add(command, "to", query.To);
        if (query.IsDetector)
        {
            Add(command, "bay", query.Bay!.Value);
            Add(command, "level", query.Level!.Value);
        }

        using var registration = cancellationToken.Register(command.Cancel);
        try
        {
            var points = new List<TrendPoint>();
            using var reader = command.ExecuteReader(CommandBehavior.Default);
            while (reader.Read())
            {
                points.Add(new TrendPoint(
                    reader.GetDateTime(0),
                    reader.IsDBNull(1) ? null : reader.GetDouble(1),
                    reader.IsDBNull(2) ? null : reader.GetDouble(2)));
            }
            return points;
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException("추이 조회 취소", ex, cancellationToken);
        }
    }

    private List<TrendSample> ReadSamples(TrendQuery query)
    {
        using var connection = appDatabase.OpenConnection();
        return connection.Query<SampleRow>("""
                SELECT sampled_at AS Time, temperature AS Temperature, status AS Status
                FROM alarm_samples
                WHERE zone_id = $zone AND bay = $bay AND level = $level
                  AND sampled_at >= $from AND sampled_at < $to AND temperature IS NOT NULL
                ORDER BY sampled_at
                """,
                new { zone = query.ZoneId, bay = query.Bay, level = query.Level, from = query.From, to = query.To })
            .Select(r => new TrendSample(r.Time, r.Temperature,
                Enum.TryParse<DetectorStatus>(r.Status, out var status) ? status : DetectorStatus.Unknown))
            .ToList();
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private sealed class SampleRow
    {
        public DateTime Time { get; init; }
        public double Temperature { get; init; }
        public string Status { get; init; } = "";
    }
}
