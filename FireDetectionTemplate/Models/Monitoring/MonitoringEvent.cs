using FireDetectionTemplate.Models.Reception;

namespace FireDetectionTemplate.Models.Monitoring;

/// <summary>이벤트 종류</summary>
public enum MonitoringEventCategory
{
    /// <summary>화재 (감지기마다 한 건)</summary>
    Alarm,

    /// <summary>주의·이상징후 (감지기마다 한 건)</summary>
    Warning,

    /// <summary>감지기 고장 (프레임 하나에서 장비별로 묶어 한 건)</summary>
    Fault,

    /// <summary>장비가 보낸 감지기 단위 두절 (프레임 하나에서 장비별로 묶어 한 건)</summary>
    DetectorOffline,

    /// <summary>장비 통신 두절 (CRP 보드 단위 한 건)</summary>
    DeviceOffline,
}

/// <summary>상태 변화 방향</summary>
public enum MonitoringEventChange
{
    /// <summary>발생</summary>
    Raised,

    /// <summary>같은 상태에서 원인만 바뀜 (예: 연기 화재에 고온이 더해짐)</summary>
    Changed,

    /// <summary>해제·복구</summary>
    Cleared,
}

/// <summary>
/// 감지기·장비 상태가 바뀔 때 한 번 만드는 이벤트입니다 (AGENTS.md 3절: 상태 변화 시에만 기록).
/// 경보 표시(7단계)·이벤트 저장(8단계)·로그가 같은 이벤트를 받습니다.
/// </summary>
/// <param name="SourceId">관련 장비 (CRP 보드 ID). 설정 변경으로 해제된 경우 등은 null</param>
/// <param name="Locations">관련 감지기. 화재·주의는 1개, 고장·감지기 두절은 묶은 전체, 장비 두절은 비어 있음</param>
/// <param name="Cause">화재·주의 원인 (해제 이벤트는 해제되기 전 원인)</param>
/// <param name="Temperature">판정에 쓴 온도 (화재·주의만)</param>
/// <param name="ZoneAverage">판정 당시 구역 평균 온도 (화재·주의만, 계산할 수 없으면 null)</param>
/// <param name="Detail">사람이 읽는 부가 설명 (예: "17~32연", "12초 동안 수신 없음", "설정 변경")</param>
public sealed record MonitoringEvent(
    DateTimeOffset Time,
    MonitoringEventCategory Category,
    MonitoringEventChange Change,
    int ZoneId,
    string ZoneName,
    string? SourceId,
    IReadOnlyList<DetectorLocation> Locations,
    DetectorCause Cause,
    double? Temperature,
    double? ZoneAverage,
    string? Detail);
