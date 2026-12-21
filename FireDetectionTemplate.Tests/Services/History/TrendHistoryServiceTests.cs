using FireDetectionTemplate.Models.History;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Models.Storage;
using FireDetectionTemplate.Services.History;
using FireDetectionTemplate.Services.Storage;
using FireDetectionTemplate.Tests.TestSupport;

namespace FireDetectionTemplate.Tests.Services.History;

/// <summary>실제 저장 코드로 쓴 월별 파일을, 저장 쪽이 파일을 열어 둔 채로 읽습니다. 고정 시계: 현지 = UTC.</summary>
public sealed class TrendHistoryServiceTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 12, 18, 9, 0, 0);

    private readonly TempDirectory _directory = new();
    private readonly TestDatabase _database = new();
    private readonly FixedTimeProvider _time = new(new DateTimeOffset(T0, TimeSpan.Zero));
    private readonly ListLogger _log = new();
    private readonly TelemetryFileStore _store;
    private readonly TrendHistoryService _history;

    public TrendHistoryServiceTests()
    {
        _store = new TelemetryFileStore(TelemetryDir, SummaryDir, _time, _log);
        _history = new TrendHistoryService(TelemetryDir, SummaryDir, _database.Factory, _log);
    }

    public void Dispose()
    {
        _store.Dispose();
        _database.Dispose();
        _directory.Dispose();
    }

    private string TelemetryDir => _directory.Combine("telemetry");
    private string SummaryDir => _directory.Combine("summary");

    private void Write(DateTime at, double? max, double? average = 25, int bay = 3)
        => _store.Write(new TelemetryMinute(new DateTimeOffset(at, TimeSpan.Zero),
            [new DetectorMinute(1, bay, 1, DetectorStatus.Normal, max, 12)],
            [new ZoneMinute(1, "1라인", 128, average, max, 128, 0, 0, 0, 0, 0)]));

    private TrendSeries Query(DateTime from, DateTime to, bool detector = true)
        => _history.Query(new TrendQuery(1, detector ? 3 : null, detector ? 1 : null, from, to), CancellationToken.None);

    [Theory]
    [InlineData(1, 1)]
    [InlineData(24, 1)]
    [InlineData(25, 1)] // 1500분: 한도와 같음
    [InlineData(26, 2)]
    [InlineData(24 * 7, 10)]
    [InlineData(24 * 30, 30)]
    [InlineData(24 * 365, 360)]
    public void 점이_한도를_넘지_않는_묶음_시간을_고른다(int hours, int expectedMinutes)
        => Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), TrendHistoryService.ChooseBucket(TimeSpan.FromHours(hours)));

    [Fact]
    public void 감지기_하나의_1분_최고_온도를_시간순으로_읽는다()
    {
        Write(T0, 25.1);
        Write(T0.AddMinutes(1), 41.3);
        Write(T0.AddMinutes(1), 99.9, bay: 4); // 다른 감지기
        Write(T0.AddMinutes(2), null);

        var series = Query(T0, T0.AddHours(1));

        Assert.Equal(TimeSpan.FromMinutes(1), series.Bucket);
        Assert.Equal([new TrendPoint(T0, null, 25.1), new TrendPoint(T0.AddMinutes(1), null, 41.3), new TrendPoint(T0.AddMinutes(2), null, null)], series.Points);
        Assert.Empty(series.MissingMonths);
        Assert.Empty(series.UnreadableMonths);
    }

    [Fact]
    public void 긴_기간은_묶어도_순간_고온이_남는다()
    {
        for (int i = 0; i < 10; i++) Write(T0.AddMinutes(i), i == 4 ? 88.0 : 25.0);

        var series = Query(T0.AddDays(-3), T0.AddDays(4));

        Assert.Equal(TimeSpan.FromMinutes(10), series.Bucket);
        Assert.Equal(new TrendPoint(T0, null, 88.0), Assert.Single(series.Points));
    }

    [Fact]
    public void 구역_전체는_평균과_최고를_읽는다()
    {
        Write(T0, 40.0, 25.5);

        var series = Query(T0, T0.AddHours(1), detector: false);

        Assert.Equal(new TrendPoint(T0, 25.5, 40.0), Assert.Single(series.Points));
    }

    [Fact]
    public void 여러_달을_이어_읽고_없는_달은_알리고_파일을_만들지_않는다()
    {
        Write(new DateTime(2026, 10, 31, 23, 0, 0), 21.0);
        Write(new DateTime(2026, 12, 1, 1, 0, 0), 22.0);

        var series = Query(new DateTime(2026, 10, 1), new DateTime(2027, 1, 1));

        Assert.Equal([21.0, 22.0], series.Points.Select(p => p.Max!.Value));
        Assert.Equal(["2026-11"], series.MissingMonths); // 끝 시각이 1월 1일 0시면 1월은 보지 않음
        Assert.False(File.Exists(Path.Combine(TelemetryDir, "2026-11.duckdb")));
    }

    [Fact]
    public void 손상된_달은_건너뛰고_나머지를_읽는다()
    {
        Write(T0, 25.0);
        File.WriteAllText(Path.Combine(TelemetryDir, "2026-11.duckdb"), "DuckDB 파일이 아님");

        var series = Query(new DateTime(2026, 11, 1), new DateTime(2027, 1, 1));

        Assert.Equal(["2026-11"], series.UnreadableMonths);
        Assert.Equal(25.0, Assert.Single(series.Points).Max);
    }

    [Fact]
    public void 조회한_뒤에도_저장이_계속된다()
    {
        Write(T0, 25.0);
        Query(T0, T0.AddHours(1));
        Write(T0.AddMinutes(1), 26.0);

        Assert.Equal(2, Query(T0, T0.AddHours(1)).Points.Count);
    }

    [Fact]
    public void 한_시간_이하면_경보_정밀_기록을_같이_읽는다()
    {
        Write(T0, 25.0);
        AlarmSample Sample(double seconds, double? temperature, int bay = 3) => new(new DateTimeOffset(T0, TimeSpan.Zero).AddSeconds(seconds), 1, bay, 1, "001",
            DetectorStatus.Alarm, DetectorCause.HighTemperature, ReportedCondition.Normal, temperature, 25.0);
        new EventRepository(_database.Factory, _time).WriteSamples([Sample(5, 61.5), Sample(10, 62.0), Sample(15, null), Sample(20, 70, bay: 9)]);

        var hour = Query(T0, T0.AddHours(1));
        var longer = Query(T0, T0.AddHours(1).AddSeconds(1));

        Assert.Equal([new TrendSample(T0.AddSeconds(5), 61.5, DetectorStatus.Alarm), new TrendSample(T0.AddSeconds(10), 62.0, DetectorStatus.Alarm)], hour.Samples);
        Assert.Empty(longer.Samples);
        Assert.Empty(Query(T0, T0.AddHours(1), detector: false).Samples);
    }

    [Fact]
    public void 이미_취소된_조회는_OperationCanceledException을_낸다()
    {
        Write(T0, 25.0);

        Assert.ThrowsAny<OperationCanceledException>(() =>
            _history.Query(new TrendQuery(1, 3, 1, T0, T0.AddHours(1)), new CancellationToken(canceled: true)));
    }
}
