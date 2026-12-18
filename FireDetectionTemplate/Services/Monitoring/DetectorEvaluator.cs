using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Reception;

namespace FireDetectionTemplate.Services.Monitoring;

/// <summary>판정 결과</summary>
public readonly record struct Evaluation(DetectorStatus Status, DetectorCause Cause);

/// <summary>
/// 수신값 하나를 감지기 상태로 판정합니다.
/// </summary>
/// <remarks>
/// 장비와 무관한 공통 상태(<see cref="ReportedCondition"/>)와 측정값만 봅니다. 장비 상태 코드는 파서가 이미 바꿔 둡니다 (AGENTS.md 2절).
/// 3종 감지기를 추가하면 연기·가스 값 판정을 이곳에 더합니다.
/// </remarks>
public interface IDetectorEvaluator
{
    /// <param name="previous">직전 판정 (해제 기준·리셋중 유지에 씀)</param>
    /// <param name="zoneAverage">구역 평균 온도. 표본이 부족하면 null (편차 판정 안 함)</param>
    Evaluation Evaluate(ReportedCondition condition, double? temperature, Evaluation previous, ThresholdSettings thresholds, double? zoneAverage);
}

/// <summary>
/// 기본 판정 규칙 (Docs/설계.md 4절). 위에서부터 처음 맞는 상태로 정합니다.
/// <list type="number">
/// <item>연기·가스 감지 또는 고온 화재 온도 이상 → 화재</item>
/// <item>감지기 두절 → 두절, 고장 → 고장</item>
/// <item>리셋중 → 직전 상태 유지 (새 경보 없음)</item>
/// <item>구역 평균 대비 편차 이상 또는 주의 온도 이상 → 주의</item>
/// <item>그 밖 → 정상</item>
/// </list>
/// 온도로 생긴 화재·주의는 기준보다 <see cref="ClearMargin"/>℃ 아래로 내려가야 해제합니다 (기준값 근처에서 4초마다 났다 풀렸다 하지 않게).
/// </summary>
public sealed class DetectorEvaluator : IDetectorEvaluator
{
    /// <summary>온도 기준 해제 여유 (℃)</summary>
    public const double ClearMargin = 1.0;

    public Evaluation Evaluate(ReportedCondition condition, double? temperature, Evaluation previous, ThresholdSettings thresholds, double? zoneAverage)
    {
        // 1. 화재
        var alarm = DetectorCause.None;
        if (condition == ReportedCondition.SmokeDetected) alarm |= DetectorCause.Smoke;
        if (condition == ReportedCondition.GasDetected) alarm |= DetectorCause.Gas;
        if (temperature is double t && Exceeds(t, thresholds.HighTemperature, previous, DetectorCause.HighTemperature, DetectorStatus.Alarm))
            alarm |= DetectorCause.HighTemperature;

        if (alarm != DetectorCause.None)
            return new Evaluation(DetectorStatus.Alarm, alarm);

        // 2. 두절·고장 (온도는 파서가 이미 버림)
        switch (condition)
        {
            case ReportedCondition.Offline:
                return new Evaluation(DetectorStatus.Offline, DetectorCause.None);
            case ReportedCondition.Fault:
                return new Evaluation(DetectorStatus.Fault, DetectorCause.None);
            case ReportedCondition.Transient:
                // 3. 리셋중: 직전 판정을 그대로 둔다 (수신 전이면 수신 전으로)
                return previous;
        }

        // 4. 주의
        var warning = DetectorCause.None;
        if (temperature is double value)
        {
            if (zoneAverage is double average
                && Exceeds(value - average, thresholds.DeltaTemperature, previous, DetectorCause.DeltaTemperature, DetectorStatus.Warning))
            {
                warning |= DetectorCause.DeltaTemperature;
            }

            if (Exceeds(value, thresholds.WarningTemperature, previous, DetectorCause.WarningTemperature, DetectorStatus.Warning))
                warning |= DetectorCause.WarningTemperature;
        }

        return warning != DetectorCause.None
            ? new Evaluation(DetectorStatus.Warning, warning)
            : new Evaluation(DetectorStatus.Normal, DetectorCause.None);
    }

    /// <summary>
    /// 기준 이상이면 true. 직전에 같은 원인으로 걸려 있었으면 기준 − 여유까지는 계속 걸린 것으로 본다.
    /// </summary>
    private static bool Exceeds(double value, double threshold, Evaluation previous, DetectorCause cause, DetectorStatus status)
    {
        if (value >= threshold) return true;
        bool wasActive = previous.Status == status && previous.Cause.HasFlag(cause);
        return wasActive && value >= threshold - ClearMargin;
    }
}
