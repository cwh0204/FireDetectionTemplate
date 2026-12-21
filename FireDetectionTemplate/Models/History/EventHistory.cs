namespace FireDetectionTemplate.Models.History;

/// <summary>이벤트 조회의 종류 조건</summary>
public enum EventKind
{
    All,
    Alarm,
    Warning,
    Fault,

    /// <summary>감지기 두절 + 장비 통신 두절</summary>
    Offline,

    /// <summary>사용자 조작 (확인, 부저 정지, 이벤트 삭제)</summary>
    Operator,
}

/// <summary>이벤트 조회 조건입니다. 시각은 모두 현지 시각입니다 (DB 저장 기준과 같음).</summary>
/// <param name="From">이 시각부터 (포함)</param>
/// <param name="To">이 시각 전까지 (포함하지 않음)</param>
/// <param name="ZoneId">null이면 전체 구역</param>
public sealed record EventQuery(DateTime From, DateTime To, int? ZoneId, EventKind Kind);

/// <summary>"더 보기"가 이어서 읽을 위치 (마지막으로 읽은 줄)</summary>
public sealed record EventCursor(DateTime Time, long Id);

/// <summary>저장된 이벤트 한 줄 (현지 시각)</summary>
public sealed record StoredEvent(
    long Id,
    DateTime Time,
    string Category,
    string Change,
    int? ZoneId,
    string? ZoneName,
    int? Bay,
    int? Level,
    string Message);

/// <param name="Next">더 있으면 이어서 읽을 위치, 끝이면 null</param>
public sealed record EventPage(IReadOnlyList<StoredEvent> Events, EventCursor? Next);

/// <summary>이벤트에 나온 적 있는 구역 (설정에서 지운 구역 포함, 이름은 마지막 이벤트 기준)</summary>
public sealed record EventZone(int ZoneId, string Name);
