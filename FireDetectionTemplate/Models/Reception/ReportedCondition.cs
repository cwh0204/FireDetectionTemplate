namespace FireDetectionTemplate.Models.Reception;

/// <summary>
/// 장비가 감지기 하나에 대해 알려 온 상태입니다. 장비 상태 코드는 파서가 이 값으로 바꾸며,
/// 그 뒤 단계(위치 매핑·판정·화면)는 장비 코드값을 직접 보지 않습니다.
/// </summary>
/// <remarks>
/// 최종 감지기 상태(정상/경고/화재/고장/두절)는 이 값과 측정값·임계치를 합쳐 판정 단계에서 정합니다.
/// </remarks>
public enum ReportedCondition
{
    /// <summary>장비 기준 정상 (온도 판정은 판정 단계에서)</summary>
    Normal,

    /// <summary>장비가 연기를 감지했다고 알림</summary>
    SmokeDetected,

    /// <summary>장비가 가스를 감지했다고 알림</summary>
    GasDetected,

    /// <summary>장비가 감지기와 통신하지 못한다고 알림 (감지기 단위 두절)</summary>
    Offline,

    /// <summary>센서·전압 오류, 또는 알 수 없는 상태 코드</summary>
    Fault,

    /// <summary>리셋 중 같은 일시 상태. 직전 상태를 유지하고 새 경보를 내지 않습니다.</summary>
    Transient,
}
