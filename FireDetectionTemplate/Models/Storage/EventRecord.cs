namespace FireDetectionTemplate.Models.Storage;

/// <summary>
/// <c>events</c> 테이블 한 줄입니다. 상태 변화(화재·주의·고장·두절의 발생·해제)와 사용자 조작(확인·부저 정지)을 같은 표에 남깁니다.
/// </summary>
/// <param name="Category">상태 변화는 <c>MonitoringEventCategory</c> 이름, 사용자 조작은 <see cref="OperatorCategory"/></param>
/// <param name="Change">상태 변화는 <c>MonitoringEventChange</c> 이름, 사용자 조작은 <c>OperatorActionKind</c> 이름</param>
/// <param name="Bay">감지기 하나에 대한 기록(화재·주의·화재 확인)일 때의 연</param>
/// <param name="Level">감지기 하나에 대한 기록일 때의 단</param>
/// <param name="LocationCount">관련 감지기 수 (장비 두절·부저 정지는 0)</param>
/// <param name="Locations">관련 감지기 전체 "연-단" 목록 (예: "3-0,4-1"). 없으면 null</param>
/// <param name="Cause">화재·주의 원인 (<c>DetectorCause</c> 이름)</param>
/// <param name="Message">사람이 읽는 한 줄 (조회 화면·로그와 같은 문구)</param>
public sealed record EventRecord(
    DateTimeOffset Time,
    string Category,
    string Change,
    int? ZoneId,
    string? ZoneName,
    string? SourceId,
    int? Bay,
    int? Level,
    int LocationCount,
    string? Locations,
    string? Cause,
    double? Temperature,
    double? ZoneAverage,
    string? Detail,
    string Message)
{
    /// <summary>사용자 조작 기록의 <see cref="Category"/></summary>
    public const string OperatorCategory = "Operator";
}
