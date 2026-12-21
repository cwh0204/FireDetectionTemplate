using System.Globalization;
using Dapper;
using FireDetectionTemplate.Models.Alarms;
using FireDetectionTemplate.Models.History;
using FireDetectionTemplate.Services.Storage;

namespace FireDetectionTemplate.Services.History;

/// <summary>저장된 이벤트를 조회·삭제합니다. DB를 읽으므로 UI 스레드 밖에서 부릅니다.</summary>
public interface IEventHistoryService
{
    /// <summary>최신순으로 최대 <paramref name="limit"/>건을 읽습니다.</summary>
    /// <param name="after">이어서 읽을 위치 (null이면 처음부터)</param>
    EventPage Query(EventQuery query, EventCursor? after, int limit);

    IReadOnlyList<EventZone> GetZones();

    /// <summary><paramref name="before"/>(현지 시각) 전의 이벤트 수</summary>
    long CountBefore(DateTime before);

    /// <summary>
    /// <paramref name="before"/>(현지 시각) 전의 이벤트를 지우고, 지웠다는 기록을 같은 트랜잭션에 남깁니다.
    /// </summary>
    /// <returns>지운 이벤트 수</returns>
    int DeleteBefore(DateTime before);
}

public sealed class EventHistoryService(IDbConnectionFactory connectionFactory, TimeProvider timeProvider) : IEventHistoryService
{
    public EventPage Query(EventQuery query, EventCursor? after, int limit)
    {
        string kindFilter = query.Kind switch
        {
            EventKind.Alarm => "AND category = 'Alarm'",
            EventKind.Warning => "AND category = 'Warning'",
            EventKind.Fault => "AND category = 'Fault'",
            EventKind.Offline => "AND category IN ('DetectorOffline', 'DeviceOffline')",
            EventKind.Operator => "AND category = 'Operator'",
            _ => "",
        };

        var parameters = new DynamicParameters();
        parameters.Add("from", query.From);
        parameters.Add("to", query.To);
        parameters.Add("take", limit + 1); // 한 건 더 읽어 다음이 있는지 확인

        string zoneFilter = "";
        if (query.ZoneId is int zoneId)
        {
            zoneFilter = "AND zone_id = $zoneId";
            parameters.Add("zoneId", zoneId);
        }

        string cursorFilter = "";
        if (after != null)
        {
            cursorFilter = "AND (occurred_at < $cursorTime OR (occurred_at = $cursorTime AND id < $cursorId))";
            parameters.Add("cursorTime", after.Time);
            parameters.Add("cursorId", after.Id);
        }

        using var connection = connectionFactory.OpenConnection();
        var rows = connection.Query<Row>($"""
                SELECT id AS Id, occurred_at AS Time, category AS Category, change_kind AS Change, zone_id AS ZoneId,
                       zone_name AS ZoneName, bay AS Bay, level AS Level, message AS Message
                FROM events
                WHERE occurred_at >= $from AND occurred_at < $to {kindFilter} {zoneFilter} {cursorFilter}
                ORDER BY occurred_at DESC, id DESC
                LIMIT $take
                """, parameters)
            .Select(r => new StoredEvent(r.Id, r.Time, r.Category, r.Change, r.ZoneId, r.ZoneName, r.Bay, r.Level, r.Message))
            .ToList();

        if (rows.Count <= limit) return new EventPage(rows, null);

        rows.RemoveAt(rows.Count - 1);
        return new EventPage(rows, new EventCursor(rows[^1].Time, rows[^1].Id));
    }

    public IReadOnlyList<EventZone> GetZones()
    {
        using var connection = connectionFactory.OpenConnection();
        return connection.Query<ZoneRow>("""
                SELECT zone_id AS ZoneId, arg_max(zone_name, id) AS Name
                FROM events
                WHERE zone_id IS NOT NULL AND zone_name IS NOT NULL
                GROUP BY zone_id
                ORDER BY zone_id
                """)
            .Select(r => new EventZone(r.ZoneId, r.Name))
            .ToList();
    }

    public long CountBefore(DateTime before)
    {
        using var connection = connectionFactory.OpenConnection();
        return connection.ExecuteScalar<long>("SELECT count(*) FROM events WHERE occurred_at < $before", new { before });
    }

    public int DeleteBefore(DateTime before)
    {
        using var connection = connectionFactory.OpenConnection();
        using var transaction = connection.BeginTransaction();

        int deleted = connection.Execute("DELETE FROM events WHERE occurred_at < $before", new { before }, transaction);
        if (deleted > 0)
        {
            string day = before.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var action = new OperatorAction(timeProvider.GetUtcNow(), OperatorActionKind.EventsDeleted, null, null, null,
                $"[이벤트 삭제] {day} 전의 이벤트 {deleted:N0}건을 지움");
            EventRepository.InsertEvent(connection, transaction, EventRepository.ToRecord(action), timeProvider.LocalTimeZone);
        }

        transaction.Commit();
        return deleted;
    }

    private sealed class Row
    {
        public long Id { get; init; }
        public DateTime Time { get; init; }
        public string Category { get; init; } = "";
        public string Change { get; init; } = "";
        public int? ZoneId { get; init; }
        public string? ZoneName { get; init; }
        public int? Bay { get; init; }
        public int? Level { get; init; }
        public string Message { get; init; } = "";
    }

    private sealed class ZoneRow
    {
        public int ZoneId { get; init; }
        public string Name { get; init; } = "";
    }
}
