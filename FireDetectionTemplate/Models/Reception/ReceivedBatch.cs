namespace FireDetectionTemplate.Models.Reception;

/// <summary>
/// 감시 구역 안의 감지기 위치입니다.
/// </summary>
/// <param name="Bay">연 (1부터)</param>
/// <param name="Level">단 (0부터)</param>
public readonly record struct DetectorLocation(int ZoneId, int Bay, int Level)
{
    public override string ToString() => $"구역 {ZoneId} {Bay}연 {Level}단";
}

/// <summary>
/// 위치를 찾은 감지기 하나의 수신값입니다.
/// </summary>
public readonly record struct DetectorReading(
    DetectorLocation Location,
    double? Temperature,
    double? Smoke,
    double? Gas,
    ReportedCondition Condition);

/// <summary>
/// 프레임 하나에서 나온, 위치 매핑까지 끝난 수신값 묶음입니다. 판정·상태 관리 단계로 넘어갑니다.
/// </summary>
/// <param name="SourceId">보낸 장비 (CRP 보드 ID 등). 장비 단위 통신 두절 판정에 씁니다.</param>
/// <param name="ZoneId">장비가 속한 구역</param>
/// <param name="Readings">구역 안에 들어오는 감지기 값만</param>
/// <param name="ModuleTemperature">장비 본체 온도 (보내지 않으면 null)</param>
public sealed record ReceivedBatch(
    int ChannelId,
    string SourceId,
    int ZoneId,
    DateTimeOffset ReceivedAt,
    IReadOnlyList<DetectorReading> Readings,
    double? ModuleTemperature,
    RawFrame Raw);
