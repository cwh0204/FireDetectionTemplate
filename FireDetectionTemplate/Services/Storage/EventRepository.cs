using System.Data.Common;
using Dapper;
using DuckDB.NET.Data;
using FireDetectionTemplate.Models.Alarms;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Models.Storage;
using FireDetectionTemplate.Services.Monitoring;

namespace FireDetectionTemplate.Services.Storage;

/// <summary>
/// <c>app.duckdb</c>의 이벤트·경보 정밀 기록·확인 안 한 화재를 읽고 씁니다. 큐·재시도는 <see cref="EventRecorder"/>가 맡습니다.
/// </summary>
/// <remarks>시각은 <paramref name="timeProvider"/>의 현지 시각으로 바꿔 저장합니다 (Docs/설계.md 6절).</remarks>
public sealed class EventRepository(IDbConnectionFactory connectionFactory, TimeProvider timeProvider)
{
    private TimeZoneInfo Zone => timeProvider.LocalTimeZone;

    /// <summary>이벤트를 넣고, <paramref name="pendingFires"/>가 있으면 확인 안 한 화재 목록을 통째로 바꿉니다 (한 트랜잭션).</summary>
    public void WriteEvents(IReadOnlyList<EventRecord> events, IReadOnlyList<FireAlarmEntry>? pendingFires)
    {
        if (events.Count == 0 && pendingFires == null) return;

        using var connection = connectionFactory.OpenConnection();
        using var transaction = connection.BeginTransaction();

        foreach (var e in events) InsertEvent(connection, transaction, e, Zone);

        if (pendingFires != null)
        {
            connection.Execute("DELETE FROM pending_fire_alarms", transaction: transaction);
            foreach (var f in pendingFires)
            {
                connection.Execute("""
                    INSERT INTO pending_fire_alarms (zone_id, zone_name, bay, level, source_id, cause, temperature, raised_at, cleared_at, occurrences)
                    VALUES ($zoneId, $zoneName, $bay, $level, $sourceId, $cause, $temperature, $raisedAt, $clearedAt, $occurrences)
                    """,
                    new
                    {
                        zoneId = f.ZoneId,
                        zoneName = f.ZoneName,
                        bay = f.Location.Bay,
                        level = f.Location.Level,
                        sourceId = f.SourceId,
                        cause = f.Cause.ToString(),
                        temperature = f.Temperature,
                        raisedAt = LocalTime.ToLocal(f.RaisedAt, Zone),
                        clearedAt = f.ClearedAt is DateTimeOffset c ? LocalTime.ToLocal(c, Zone) : (DateTime?)null,
                        occurrences = f.Occurrences,
                    },
                    transaction);
            }
        }

        transaction.Commit();
    }

    internal static void InsertEvent(DbConnection connection, DbTransaction transaction, EventRecord e, TimeZoneInfo zone)
        => connection.Execute("""
            INSERT INTO events (occurred_at, category, change_kind, zone_id, zone_name, source_id, bay, level,
                                location_count, locations, cause, temperature, zone_average, detail, message)
            VALUES ($time, $category, $change, $zoneId, $zoneName, $sourceId, $bay, $level,
                    $count, $locations, $cause, $temperature, $average, $detail, $message)
            """,
            new
            {
                time = LocalTime.ToLocal(e.Time, zone),
                category = e.Category,
                change = e.Change,
                zoneId = e.ZoneId,
                zoneName = e.ZoneName,
                sourceId = e.SourceId,
                bay = e.Bay,
                level = e.Level,
                count = e.LocationCount,
                locations = e.Locations,
                cause = e.Cause,
                temperature = e.Temperature,
                average = e.ZoneAverage,
                detail = e.Detail,
                message = e.Message,
            },
            transaction);

    /// <summary>경보 정밀 기록을 Appender로 한 번에 넣습니다.</summary>
    public void WriteSamples(IReadOnlyList<AlarmSample> samples)
    {
        if (samples.Count == 0) return;

        using var connection = connectionFactory.OpenConnection();
        using var appender = ((DuckDBConnection)connection).CreateAppender("alarm_samples");
        foreach (var s in samples)
        {
            appender.CreateRow()
                .AppendValue((DateTime?)LocalTime.ToLocal(s.Time, Zone))
                .AppendValue((int?)s.ZoneId)
                .AppendValue((int?)s.Bay)
                .AppendValue((int?)s.Level)
                .AppendValue(s.SourceId)
                .AppendValue(s.Status.ToString())
                .AppendValue(s.Cause.ToString())
                .AppendValue(s.Condition.ToString())
                .AppendValue(s.Temperature)
                .AppendValue(s.ZoneAverage)
                .EndRow();
        }
    }

    public IReadOnlyList<FireAlarmEntry> LoadPendingFires()
    {
        using var connection = connectionFactory.OpenConnection();
        return connection.Query<PendingRow>("""
                SELECT zone_id AS ZoneId, zone_name AS ZoneName, bay AS Bay, level AS Level, source_id AS SourceId,
                       cause AS Cause, temperature AS Temperature, raised_at AS RaisedAt, cleared_at AS ClearedAt, occurrences AS Occurrences
                FROM pending_fire_alarms
                ORDER BY raised_at
                """)
            .Select(r => new FireAlarmEntry(
                0, r.ZoneId, r.ZoneName, new DetectorLocation(r.ZoneId, r.Bay, r.Level), r.SourceId,
                Enum.TryParse<DetectorCause>(r.Cause, out var cause) ? cause : DetectorCause.None,
                r.Temperature,
                LocalTime.FromLocal(r.RaisedAt, Zone),
                r.ClearedAt is DateTime c ? LocalTime.FromLocal(c, Zone) : null,
                null,
                r.Occurrences,
                null))
            .ToList();
    }

    /// <summary>보관 기간이 지난 경보 정밀 기록을 지웁니다.</summary>
    /// <returns>지운 행 수</returns>
    public int DeleteSamplesBefore(DateTimeOffset cutoff)
    {
        using var connection = connectionFactory.OpenConnection();
        return connection.Execute("DELETE FROM alarm_samples WHERE sampled_at < $cutoff", new { cutoff = LocalTime.ToLocal(cutoff, Zone) });
    }

    // ------------------------------------------------------------------ 이벤트 → 저장 행

    public static EventRecord ToRecord(MonitoringEvent e)
    {
        bool single = e.Locations.Count == 1;
        return new EventRecord(
            e.Time,
            e.Category.ToString(),
            e.Change.ToString(),
            e.ZoneId,
            e.ZoneName,
            e.SourceId,
            single ? e.Locations[0].Bay : null,
            single ? e.Locations[0].Level : null,
            e.Locations.Count,
            e.Locations.Count > 0 ? string.Join(",", e.Locations.Select(l => $"{l.Bay}-{l.Level}")) : null,
            e.Cause == DetectorCause.None ? null : e.Cause.ToString(),
            e.Temperature,
            e.ZoneAverage,
            e.Detail,
            MonitoringEventLogger.Format(e));
    }

    public static EventRecord ToRecord(OperatorAction a)
        => new(
            a.Time,
            EventRecord.OperatorCategory,
            a.Kind.ToString(),
            a.ZoneId,
            a.ZoneName,
            null,
            a.Location?.Bay,
            a.Location?.Level,
            a.Location == null ? 0 : 1,
            a.Location is DetectorLocation l ? $"{l.Bay}-{l.Level}" : null,
            null,
            null,
            null,
            null,
            a.Message);

    private sealed class PendingRow
    {
        public int ZoneId { get; init; }
        public string ZoneName { get; init; } = "";
        public int Bay { get; init; }
        public int Level { get; init; }
        public string? SourceId { get; init; }
        public string Cause { get; init; } = "";
        public double? Temperature { get; init; }
        public DateTime RaisedAt { get; init; }
        public DateTime? ClearedAt { get; init; }
        public int Occurrences { get; init; }
    }
}

/// <summary>DB에는 현지 시각(TIMESTAMP, 시간대 없음)으로 저장합니다.</summary>
public static class LocalTime
{
    public static DateTime ToLocal(DateTimeOffset time, TimeZoneInfo zone)
        => DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(time, zone).DateTime, DateTimeKind.Unspecified);

    public static DateTimeOffset FromLocal(DateTime local, TimeZoneInfo zone)
    {
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        return new DateTimeOffset(unspecified, zone.GetUtcOffset(unspecified));
    }
}
