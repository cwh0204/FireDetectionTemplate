using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Reception;

namespace FireDetectionTemplate.Services.Dialogs;

/// <summary>고를 수 있는 감지기 하나입니다 (목록을 만든 순간의 상태).</summary>
/// <param name="Place">구역 안 위치 (예: "5연 3단")</param>
/// <param name="Detail">원인이나 온도 (예: "연기", "46.2℃")</param>
/// <param name="Device">맡은 보드 번호</param>
public sealed record DetectorChoice(DetectorLocation Location, DetectorStatus Status, string Place, string Detail, string Device);

/// <summary>리셋할 감지기를 여러 개 고르는 창을 띄웁니다.</summary>
public interface IDetectorPickerService
{
    /// <returns>고른 감지기 (목록 순서대로). 취소하면 빈 목록</returns>
    Task<IReadOnlyList<DetectorChoice>> PickForResetAsync(string zoneName, IReadOnlyList<DetectorChoice> choices);
}