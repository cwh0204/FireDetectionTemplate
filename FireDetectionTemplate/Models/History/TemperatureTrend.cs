using FireDetectionTemplate.Models.Monitoring;

namespace FireDetectionTemplate.Models.History;

/// <summary>추이 조회 조건입니다. 시각은 현지 시각입니다.</summary>
/// <param name="Bay">감지기 하나를 볼 때의 연. 구역 전체면 null</param>
/// <param name="Level">감지기 하나를 볼 때의 단. 구역 전체면 null</param>
/// <param name="From">이 시각부터 (포함)</param>
/// <param name="To">이 시각 전까지 (포함하지 않음)</param>
public sealed record TrendQuery(int ZoneId, int? Bay, int? Level, DateTime From, DateTime To)
{
    public bool IsDetector => Bay != null && Level != null;
}

/// <summary>묶음 하나의 값</summary>
/// <param name="Time">묶음의 시작 시각</param>
/// <param name="Average">구역 평균 온도 (감지기 하나면 null)</param>
/// <param name="Max">묶음 동안의 최고 온도 (온도를 받지 못했으면 null)</param>
public readonly record struct TrendPoint(DateTime Time, double? Average, double? Max);

/// <summary>경보 정밀 기록의 실제 수신값 하나</summary>
public readonly record struct TrendSample(DateTime Time, double Temperature, DetectorStatus Status);

/// <summary>추이 조회 결과</summary>
/// <param name="Bucket">점 하나가 나타내는 시간</param>
/// <param name="Points">시간순. 기록이 없는 시간은 점이 없음</param>
/// <param name="Samples">감지기 하나를 1시간 이하로 볼 때의 경보 정밀 기록</param>
/// <param name="MissingMonths">파일이 없는 달 (yyyy-MM)</param>
/// <param name="UnreadableMonths">파일이 있지만 읽지 못한 달 (yyyy-MM)</param>
public sealed record TrendSeries(
    TrendQuery Query,
    TimeSpan Bucket,
    IReadOnlyList<TrendPoint> Points,
    IReadOnlyList<TrendSample> Samples,
    IReadOnlyList<string> MissingMonths,
    IReadOnlyList<string> UnreadableMonths);
