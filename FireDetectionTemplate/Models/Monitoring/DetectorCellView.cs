namespace FireDetectionTemplate.Models.Monitoring;

/// <summary>
/// 화면에 보여 줄 감지기 칸 하나의 상태입니다.
/// </summary>
/// <param name="Bay">연 (1부터)</param>
/// <param name="Level">단 (0부터)</param>
/// <param name="Status">
/// 화면에 보일 상태. 장비 통신이 끊기면 <see cref="DetectorStatus.Offline"/>이지만, 화재였던 칸은 화재로 남깁니다
/// (통신이 끊겼다고 불이 꺼진 것은 아니므로).
/// </param>
/// <param name="Temperature">마지막으로 받은 온도 (받지 못했거나 믿을 수 없는 값이면 null)</param>
/// <param name="DeviceOffline">이 칸을 맡은 장비의 통신이 끊김 (값이 오래된 것)</param>
public readonly record struct DetectorCellView(
    int Bay,
    int Level,
    DetectorStatus Status,
    DetectorCause Cause,
    double? Temperature,
    DateTimeOffset? LastReceivedAt,
    bool DeviceOffline);

/// <summary>구역 하나의 상태별 감지기 수 (상단 요약 표시용)</summary>
public sealed record ZoneStatusSummary(
    int ZoneId,
    string ZoneName,
    int Unknown,
    int Normal,
    int Warning,
    int Alarm,
    int Fault,
    int Offline,
    double? AverageTemperature)
{
    public int Total => Unknown + Normal + Warning + Alarm + Fault + Offline;
}
