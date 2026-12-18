using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Monitoring;
using FireDetectionTemplate.Tests.TestSupport;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Tests.Services.Monitoring;

public class MonitoringEventLoggerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    private static MonitoringEvent Event(MonitoringEventCategory category, MonitoringEventChange change, int locationCount = 1,
        DetectorCause cause = DetectorCause.None, double? temperature = null, double? average = null, string? detail = null)
        => new(T0, category, change, 1, "1라인", "001",
            Enumerable.Range(0, locationCount).Select(i => new DetectorLocation(1, i + 1, 0)).ToList(),
            cause, temperature, average, detail);

    [Fact]
    public void 화재는_위치_원인_온도를_적는다()
    {
        string text = MonitoringEventLogger.Format(Event(MonitoringEventCategory.Alarm, MonitoringEventChange.Raised,
            cause: DetectorCause.Smoke | DetectorCause.HighTemperature, temperature: 65.0, average: 25.3));

        Assert.Equal("[화재 발생] 1라인, 1연 0단, 원인 연기+고온, 온도 65.0℃, 구역 평균 25.3℃, 장비 001", text);
    }

    [Fact]
    public void 묶음_이벤트는_5개까지_적고_나머지는_개수로()
    {
        string text = MonitoringEventLogger.Format(Event(MonitoringEventCategory.Fault, MonitoringEventChange.Raised, locationCount: 7));

        Assert.Equal("[감지기 고장] 1라인, 7개 (1연 0단, 2연 0단, 3연 0단, 4연 0단, 5연 0단 외 2개), 장비 001", text);
    }

    [Fact]
    public void 장비_두절은_범위와_이유를_적는다()
    {
        string text = MonitoringEventLogger.Format(Event(MonitoringEventCategory.DeviceOffline, MonitoringEventChange.Raised,
            locationCount: 0, detail: "17~32연, 12초 넘게 수신 없음"));

        Assert.Equal("[장비 통신 두절] 1라인, 장비 001, 17~32연, 12초 넘게 수신 없음", text);
    }

    [Theory]
    [InlineData(MonitoringEventCategory.Alarm, MonitoringEventChange.Raised, LogLevel.Error)]
    [InlineData(MonitoringEventCategory.Alarm, MonitoringEventChange.Changed, LogLevel.Error)]
    [InlineData(MonitoringEventCategory.Alarm, MonitoringEventChange.Cleared, LogLevel.Information)]
    [InlineData(MonitoringEventCategory.Warning, MonitoringEventChange.Raised, LogLevel.Warning)]
    [InlineData(MonitoringEventCategory.DeviceOffline, MonitoringEventChange.Raised, LogLevel.Warning)]
    [InlineData(MonitoringEventCategory.DeviceOffline, MonitoringEventChange.Cleared, LogLevel.Information)]
    public void 로그_레벨(MonitoringEventCategory category, MonitoringEventChange change, LogLevel expected)
    {
        var logger = new ListLogger();
        new MonitoringEventLogger(new Logger<MonitoringEventLogger>(logger)).Handle(Event(category, change));

        Assert.Equal(expected, Assert.Single(logger.Entries).Level);
    }
}
