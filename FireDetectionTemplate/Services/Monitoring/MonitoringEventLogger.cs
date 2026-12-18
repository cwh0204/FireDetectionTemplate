using System.Globalization;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Reception;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Services.Monitoring;

/// <summary>
/// 상태 변화 이벤트를 로그로 남깁니다. 화재는 Error, 주의·고장·두절 발생은 Warning, 해제·복구는 Information.
/// </summary>
public sealed class MonitoringEventLogger(ILogger<MonitoringEventLogger> logger) : IMonitoringEventHandler
{
    /// <summary>묶음 이벤트에서 위치를 몇 개까지 적을지</summary>
    private const int MaxListedLocations = 5;

    public void Handle(MonitoringEvent e)
    {
        var level = (e.Category, e.Change) switch
        {
            (_, MonitoringEventChange.Cleared) => LogLevel.Information,
            (MonitoringEventCategory.Alarm, _) => LogLevel.Error,
            _ => LogLevel.Warning,
        };

        logger.Log(level, "{Event}", Format(e));
    }

    public static string Format(MonitoringEvent e)
    {
        string what = (e.Category, e.Change) switch
        {
            (MonitoringEventCategory.Alarm, MonitoringEventChange.Raised) => "화재 발생",
            (MonitoringEventCategory.Alarm, MonitoringEventChange.Changed) => "화재 원인 변경",
            (MonitoringEventCategory.Alarm, MonitoringEventChange.Cleared) => "화재 해제",
            (MonitoringEventCategory.Warning, MonitoringEventChange.Raised) => "주의 발생",
            (MonitoringEventCategory.Warning, MonitoringEventChange.Changed) => "주의 원인 변경",
            (MonitoringEventCategory.Warning, MonitoringEventChange.Cleared) => "주의 해제",
            (MonitoringEventCategory.Fault, MonitoringEventChange.Cleared) => "감지기 고장 해제",
            (MonitoringEventCategory.Fault, _) => "감지기 고장",
            (MonitoringEventCategory.DetectorOffline, MonitoringEventChange.Cleared) => "감지기 두절 복구",
            (MonitoringEventCategory.DetectorOffline, _) => "감지기 두절",
            (MonitoringEventCategory.DeviceOffline, MonitoringEventChange.Cleared) => "장비 통신 복구",
            (MonitoringEventCategory.DeviceOffline, _) => "장비 통신 두절",
            _ => $"{e.Category} {e.Change}",
        };

        var parts = new List<string> { $"[{what}] {e.ZoneName}" };

        switch (e.Category)
        {
            case MonitoringEventCategory.Alarm or MonitoringEventCategory.Warning:
                parts.Add(LocationText(e.Locations[0]));
                parts.Add($"원인 {CauseText(e.Cause)}");
                if (e.Temperature is double t) parts.Add($"온도 {t.ToString("0.0", CultureInfo.InvariantCulture)}℃");
                if (e.ZoneAverage is double avg) parts.Add($"구역 평균 {avg.ToString("0.0", CultureInfo.InvariantCulture)}℃");
                break;

            case MonitoringEventCategory.Fault or MonitoringEventCategory.DetectorOffline:
                string listed = string.Join(", ", e.Locations.Take(MaxListedLocations).Select(LocationText));
                parts.Add(e.Locations.Count > MaxListedLocations
                    ? $"{e.Locations.Count}개 ({listed} 외 {e.Locations.Count - MaxListedLocations}개)"
                    : $"{e.Locations.Count}개 ({listed})");
                break;
        }

        if (e.SourceId != null) parts.Add($"장비 {e.SourceId}");
        if (!string.IsNullOrEmpty(e.Detail)) parts.Add(e.Detail);

        return string.Join(", ", parts);
    }

    private static string LocationText(DetectorLocation location) => $"{location.Bay}연 {location.Level}단";

    public static string CauseText(DetectorCause cause)
    {
        if (cause == DetectorCause.None) return "없음";

        var names = new List<string>();
        if (cause.HasFlag(DetectorCause.Smoke)) names.Add("연기");
        if (cause.HasFlag(DetectorCause.Gas)) names.Add("가스");
        if (cause.HasFlag(DetectorCause.HighTemperature)) names.Add("고온");
        if (cause.HasFlag(DetectorCause.WarningTemperature)) names.Add("주의 온도");
        if (cause.HasFlag(DetectorCause.DeltaTemperature)) names.Add("평균 대비 편차");
        return string.Join("+", names);
    }
}
