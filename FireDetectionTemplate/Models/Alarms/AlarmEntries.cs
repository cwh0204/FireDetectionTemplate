using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Reception;

namespace FireDetectionTemplate.Models.Alarms;

/// <summary>
/// 화재 경보 목록의 한 줄 (감지기 하나)입니다.
/// </summary>
/// <param name="Id">목록 안에서의 고유 번호 (확인 버튼이 가리키는 대상)</param>
/// <param name="Cause">발생한 뒤 걸린 원인 전부 (원인이 늘면 더함)</param>
/// <param name="Temperature">마지막으로 알린 온도</param>
/// <param name="ClearedAt">정상으로 돌아온 시각 (null이면 발생 중)</param>
/// <param name="AcknowledgedAt">사용자가 확인한 시각</param>
/// <param name="Occurrences">확인 전에 복귀했다가 다시 발생한 횟수를 포함한 발생 횟수</param>
/// <param name="ClearDetail">설정 변경 등으로 해제된 경우 그 사유</param>
public sealed record FireAlarmEntry(
    long Id,
    int ZoneId,
    string ZoneName,
    DetectorLocation Location,
    string? SourceId,
    DetectorCause Cause,
    double? Temperature,
    DateTimeOffset RaisedAt,
    DateTimeOffset? ClearedAt,
    DateTimeOffset? AcknowledgedAt,
    int Occurrences,
    string? ClearDetail)
{
    public bool IsActive => ClearedAt == null;

    public bool IsAcknowledged => AcknowledgedAt != null;

    /// <summary>
    /// 프로그램 재시작 전에 발생해 확인하지 않은 채 남아 있던 줄 (DB에서 되살림). 지금 상태는 아직 모르므로 복귀된 줄로 두고,
    /// 같은 감지기에서 화재가 다시 들어오면 발생 중으로 돌아갑니다.
    /// </summary>
    public bool IsRestored { get; init; }
}

/// <summary>이벤트로 남기는 사용자 조작</summary>
public enum OperatorActionKind
{
    FireAcknowledged,
    NoticeAcknowledged,
    BuzzerSilenced,

    /// <summary>조회 화면에서 지난 이벤트를 삭제</summary>
    EventsDeleted,

    /// <summary>구역 상세에서 감지기 하나에 리셋 명령을 보냄</summary>
    DetectorReset,
}

/// <summary>
/// 경보에 대한 사용자 조작 기록입니다 (이벤트 저장으로 넘김).
/// </summary>
/// <param name="Location">화재 확인이면 그 감지기</param>
/// <param name="Message">사람이 읽는 한 줄 (예: "[화재 확인] 1라인, 3연 1단, 발생 중")</param>
public sealed record OperatorAction(
    DateTimeOffset Time,
    OperatorActionKind Kind,
    int? ZoneId,
    string? ZoneName,
    DetectorLocation? Location,
    string Message);

/// <summary>화재 외 이상 알림의 종류</summary>
public enum NoticeKind
{
    /// <summary>장비 통신 두절 (채널별로 묶음)</summary>
    DeviceOffline,

    /// <summary>감지기 고장 (장비별로 묶음)</summary>
    Fault,

    /// <summary>감지기 두절 (장비별로 묶음)</summary>
    DetectorOffline,

    /// <summary>주의 (감지기마다)</summary>
    Warning,
}

/// <summary>
/// 상단 "알림" 목록의 한 줄입니다.
/// </summary>
/// <param name="Title">예: "CRP 수신 · 장비 통신 두절 3대"</param>
/// <param name="Detail">예: "101, 102, 103" / "1연 0단, 2연 0단"</param>
/// <param name="ActiveCount">아직 정상으로 돌아오지 않은 장비·감지기 수 (0이면 복구됨)</param>
/// <param name="ZoneId">구역 보기 대상 (채널 묶음이면 첫 장비의 구역)</param>
/// <param name="Location">구역 보기에서 선택할 칸 (없으면 구역만 엶)</param>
public sealed record NoticeEntry(
    long Id,
    NoticeKind Kind,
    string Title,
    string Detail,
    int ActiveCount,
    int? ZoneId,
    DetectorLocation? Location,
    DateTimeOffset RaisedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ClearedAt,
    bool IsAcknowledged)
{
    public bool IsActive => ClearedAt == null;
}

/// <summary>
/// 경보 상태 전체 (화면이 한 번에 읽는 불변 스냅샷)입니다.
/// </summary>
/// <param name="Fires">발생 순서대로</param>
/// <param name="Notices">최근에 바뀐 순서대로</param>
/// <param name="BuzzerOn">부저가 울리는 중</param>
/// <param name="BuzzerSilenced">"부저 정지"를 눌러 소리만 꺼 둔 상태 (새 화재가 나면 풀림)</param>
/// <param name="Muted">실행 옵션 --mute로 부저를 끈 상태 (개발용)</param>
/// <param name="FireRaiseCount">화재가 새로 발생할 때마다 오르는 번호 (화면이 팝업을 다시 펼칠 때 씀)</param>
public sealed record AlarmSnapshot(
    IReadOnlyList<FireAlarmEntry> Fires,
    IReadOnlyList<NoticeEntry> Notices,
    bool BuzzerOn,
    bool BuzzerSilenced,
    bool Muted,
    long FireRaiseCount)
{
    public static AlarmSnapshot Empty { get; } = new([], [], false, false, false, 0);
}
