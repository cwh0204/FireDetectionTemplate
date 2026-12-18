namespace FireDetectionTemplate.Models.Monitoring;

/// <summary>
/// 감지기 상태의 화면 표시 이름입니다 (상태판·구역 상세·상단 요약 공용).
/// </summary>
public static class StatusNames
{
    public static string Of(DetectorStatus status) => status switch
    {
        DetectorStatus.Unknown => "수신 전",
        DetectorStatus.Normal => "정상",
        DetectorStatus.Warning => "주의",
        DetectorStatus.Alarm => "화재",
        DetectorStatus.Fault => "고장",
        DetectorStatus.Offline => "두절",
        _ => status.ToString(),
    };
}
