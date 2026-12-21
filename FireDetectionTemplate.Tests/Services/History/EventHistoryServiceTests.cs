using FireDetectionTemplate.Models.History;
using FireDetectionTemplate.Models.Storage;
using FireDetectionTemplate.Services.History;
using FireDetectionTemplate.Services.Storage;
using FireDetectionTemplate.Tests.TestSupport;

namespace FireDetectionTemplate.Tests.Services.History;

/// <summary>이벤트 조회·삭제를 실제 DuckDB 파일(임시 폴더)로 봅니다. 고정 시계: 현지 = UTC.</summary>
public sealed class EventHistoryServiceTests : IDisposable
{
    private static readonly DateTime Day = new(2026, 12, 18);

    private readonly TestDatabase _database = new();
    private readonly FixedTimeProvider _time = new(new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero));
    private readonly EventRepository _repository;
    private readonly EventHistoryService _history;

    public EventHistoryServiceTests()
    {
        _repository = new EventRepository(_database.Factory, _time);
        _history = new EventHistoryService(_database.Factory, _time);
    }

    public void Dispose() => _database.Dispose();

    private static EventRecord Event(DateTime at, string category = "Alarm", int? zoneId = 1, string? zoneName = "1라인", string message = "[화재 발생] 1라인")
        => new(new DateTimeOffset(at, TimeSpan.Zero), category, "Raised", zoneId, zoneName, "001", 3, 1, 1, "3-1", null, null, null, null, message);

    private void Write(params EventRecord[] events) => _repository.WriteEvents(events, null);

    private static EventQuery Whole(int? zoneId = null, EventKind kind = EventKind.All) => new(Day, Day.AddDays(1), zoneId, kind);

    [Fact]
    public void 최신순으로_읽고_기간의_시작은_포함_끝은_제외한다()
    {
        Write(Event(Day.AddSeconds(-1)), Event(Day, message: "처음"), Event(Day.AddHours(5), message: "나중"), Event(Day.AddDays(1)));

        var page = _history.Query(Whole(), null, 10);

        Assert.Equal(["나중", "처음"], page.Events.Select(e => e.Message));
        Assert.Null(page.Next);
        Assert.Equal((3, 1, 1, "1라인"), (page.Events[0].Bay, page.Events[0].Level, page.Events[0].ZoneId, page.Events[0].ZoneName));
    }

    [Fact]
    public void 같은_시각의_이벤트도_더_보기에서_빠지거나_겹치지_않는다()
    {
        Write(Enumerable.Range(0, 7).Select(i => Event(Day.AddHours(1), message: $"{i}")).ToArray());

        var read = new List<string>();
        EventCursor? cursor = null;
        int pages = 0;
        do
        {
            var page = _history.Query(Whole(), cursor, 3);
            read.AddRange(page.Events.Select(e => e.Message));
            cursor = page.Next;
            pages++;
        }
        while (cursor != null);

        Assert.Equal(["6", "5", "4", "3", "2", "1", "0"], read);
        Assert.Equal(3, pages);
    }

    [Fact]
    public void 딱_한_쪽만큼이면_다음이_없다()
    {
        Write(Event(Day), Event(Day), Event(Day));

        Assert.Null(_history.Query(Whole(), null, 3).Next);
    }

    [Theory]
    [InlineData(EventKind.All, 6)]
    [InlineData(EventKind.Alarm, 1)]
    [InlineData(EventKind.Warning, 1)]
    [InlineData(EventKind.Fault, 1)]
    [InlineData(EventKind.Offline, 2)]
    [InlineData(EventKind.Operator, 1)]
    public void 종류로_거른다(EventKind kind, int expected)
    {
        Write(new[] { "Alarm", "Warning", "Fault", "DetectorOffline", "DeviceOffline", "Operator" }.Select(c => Event(Day, c)).ToArray());

        Assert.Equal(expected, _history.Query(Whole(kind: kind), null, 10).Events.Count);
    }

    [Fact]
    public void 구역으로_거른다()
    {
        Write(Event(Day, zoneId: 1), Event(Day, zoneId: 2), Event(Day, zoneId: null, zoneName: null));

        Assert.Equal(2, Assert.Single(_history.Query(Whole(zoneId: 2), null, 10).Events).ZoneId);
    }

    [Fact]
    public void 구역_목록은_마지막_이름으로_하나씩_나온다()
    {
        Write(Event(Day, zoneId: 2, zoneName: "옛 이름"), Event(Day, zoneId: 1), Event(Day, zoneId: 2, zoneName: "새 이름"), Event(Day, zoneId: null, zoneName: null));

        Assert.Equal([new EventZone(1, "1라인"), new EventZone(2, "새 이름")], _history.GetZones());
    }

    [Fact]
    public void 날짜_전만_지우고_지운_사실을_남긴다()
    {
        Write(Event(Day.AddDays(-2)), Event(Day.AddSeconds(-1)), Event(Day, message: "남음"));

        Assert.Equal(2, _history.CountBefore(Day));
        Assert.Equal(2, _history.DeleteBefore(Day));

        var left = _history.Query(new EventQuery(Day.AddYears(-1), Day.AddDays(1), null, EventKind.All), null, 10).Events;
        Assert.Equal(["[이벤트 삭제] 2026-12-18 전의 이벤트 2건을 지움", "남음"], left.Select(e => e.Message));
        Assert.Equal(("Operator", "EventsDeleted"), (left[0].Category, left[0].Change));
    }

    [Fact]
    public void 지울_것이_없으면_기록도_남기지_않는다()
    {
        Write(Event(Day));

        Assert.Equal(0, _history.DeleteBefore(Day));
        Assert.Single(_history.Query(Whole(), null, 10).Events);
    }
}
