using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Reception;

namespace FireDetectionTemplate.Models.Storage;

/// <summary>
/// 감지기 하나의 1분 측정값입니다. 1분 동안 값을 한 번도 받지 못한 감지기는 만들지 않습니다.
/// </summary>
/// <param name="WorstStatus">1분 동안의 가장 나쁜 판정 (<see cref="StatusSeverity"/> 순서)</param>
/// <param name="MaxTemperature">1분 동안의 최고 온도 (장비가 온도를 보내지 않으면 null)</param>
/// <param name="ReadingCount">1분 동안 받은 횟수</param>
public readonly record struct DetectorMinute(
    int ZoneId,
    int Bay,
    int Level,
    DetectorStatus WorstStatus,
    double? MaxTemperature,
    int ReadingCount);

/// <summary>
/// 구역 하나의 1분 요약입니다. 상태 수와 평균 온도는 1분이 끝난 시점의 값, 최고 온도는 1분 동안의 최고값입니다.
/// </summary>
public sealed record ZoneMinute(
    int ZoneId,
    string ZoneName,
    int DetectorCount,
    double? AverageTemperature,
    double? MaxTemperature,
    int Normal,
    int Warning,
    int Alarm,
    int Fault,
    int Offline,
    int Unknown);

/// <summary>1분 동안 모은 측정값 전체 (처리 루프 → 측정값 저장)</summary>
/// <param name="Minute">1분의 시작 시각 (UTC, 초 이하 0)</param>
public sealed record TelemetryMinute(
    DateTimeOffset Minute,
    IReadOnlyList<DetectorMinute> Detectors,
    IReadOnlyList<ZoneMinute> Zones);

/// <summary>
/// 경보 정밀 기록 한 건: 화재·주의 중이거나 화재·주의에서 막 벗어난 감지기의 수신값 하나입니다.
/// </summary>
public readonly record struct AlarmSample(
    DateTimeOffset Time,
    int ZoneId,
    int Bay,
    int Level,
    string? SourceId,
    DetectorStatus Status,
    DetectorCause Cause,
    ReportedCondition Condition,
    double? Temperature,
    double? ZoneAverage);

/// <summary>
/// 1분 측정값의 "가장 나쁜 상태"를 고르는 순서입니다: 화재 → 주의 → 고장 → 두절 → 정상 → 수신 전.
/// </summary>
public static class StatusSeverity
{
    public static int Of(DetectorStatus status) => status switch
    {
        DetectorStatus.Alarm => 5,
        DetectorStatus.Warning => 4,
        DetectorStatus.Fault => 3,
        DetectorStatus.Offline => 2,
        DetectorStatus.Normal => 1,
        _ => 0,
    };

    public static DetectorStatus Worse(DetectorStatus a, DetectorStatus b) => Of(b) > Of(a) ? b : a;
}
