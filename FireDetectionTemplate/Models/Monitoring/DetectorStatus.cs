namespace FireDetectionTemplate.Models.Monitoring;

/// <summary>
/// 판정한 감지기 상태입니다 (AGENTS.md 2절). 장비 프로토콜과 무관합니다.
/// </summary>
public enum DetectorStatus
{
    /// <summary>프로그램 시작 후(또는 구역 설정 변경 후) 아직 값을 받지 못함</summary>
    Unknown,

    Normal,

    /// <summary>주의 (이상징후: 주의 온도 도달, 구역 평균 대비 편차)</summary>
    Warning,

    /// <summary>화재 (연기·가스 감지, 고온)</summary>
    Alarm,

    /// <summary>감지기 고장 (센서·전압 오류 등)</summary>
    Fault,

    /// <summary>통신 두절 (감지기 단위 또는 장비 단위)</summary>
    Offline,
}

/// <summary>
/// 화재·주의 판정 원인입니다. 여러 원인이 함께 걸릴 수 있습니다 (예: 연기 + 고온).
/// </summary>
[Flags]
public enum DetectorCause
{
    None = 0,

    /// <summary>장비가 연기 감지를 보냄 (화재)</summary>
    Smoke = 1 << 0,

    /// <summary>장비가 가스 감지를 보냄 (화재)</summary>
    Gas = 1 << 1,

    /// <summary>고온 화재 온도 이상 (화재)</summary>
    HighTemperature = 1 << 2,

    /// <summary>주의 온도 이상 (주의)</summary>
    WarningTemperature = 1 << 3,

    /// <summary>구역 평균보다 편차 기준 이상 높음 (주의)</summary>
    DeltaTemperature = 1 << 4,
}
