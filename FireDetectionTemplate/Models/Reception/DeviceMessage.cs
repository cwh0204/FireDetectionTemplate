namespace FireDetectionTemplate.Models.Reception;

/// <summary>
/// 장비 안에서의 감지기 한 칸의 수신값입니다 (위치 매핑 전).
/// </summary>
/// <param name="Index">프레임 안에서 몇 번째 칸인지 (0부터)</param>
/// <param name="LocalBay">장비 기준 연 (1부터). 장비가 격자 위치를 주지 않으면 null</param>
/// <param name="LocalLevel">장비 기준 단 (0부터). 장비가 격자 위치를 주지 않으면 null</param>
/// <param name="Temperature">온도 (℃). 보내지 않거나 믿을 수 없는 상태면 null</param>
/// <param name="Smoke">연기 측정값. 감지 여부만 보내는 장비는 null (<see cref="Condition"/>으로 알림)</param>
/// <param name="Gas">가스 측정값. 보내지 않으면 null</param>
public readonly record struct PointReading(
    int Index,
    int? LocalBay,
    int? LocalLevel,
    double? Temperature,
    double? Smoke,
    double? Gas,
    ReportedCondition Condition);

/// <summary>
/// 프레임 하나를 해석한 결과입니다. 장비 종류와 관계없는 공통 형태입니다.
/// </summary>
/// <param name="SourceId">보낸 장비의 주소 (CRP 보드 ID 등). 위치 매핑과 장비별 두절 판정에 씁니다.</param>
/// <param name="ReportedBays">장비가 알려 온 연 수 (없으면 null)</param>
/// <param name="ReportedLevels">장비가 알려 온 단 수 (없으면 null)</param>
/// <param name="Points">읽은 감지기 칸. 읽지 못한 칸은 빠지며 <see cref="SkippedPoints"/>에 셉니다.</param>
/// <param name="SkippedPoints">값이 깨져 건너뛴 칸 수</param>
/// <param name="ModuleTemperature">장비 본체 온도 (보내지 않으면 null)</param>
/// <param name="Raw">원본 프레임</param>
public sealed record DeviceMessage(
    string SourceId,
    int? ReportedBays,
    int? ReportedLevels,
    IReadOnlyList<PointReading> Points,
    int SkippedPoints,
    double? ModuleTemperature,
    RawFrame Raw);
