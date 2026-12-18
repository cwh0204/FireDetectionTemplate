using System.Collections.Concurrent;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Models.Storage;
using FireDetectionTemplate.Services.Communication.Protocols.Crp;
using FireDetectionTemplate.Services.Communication.Reception;
using FireDetectionTemplate.Services.Configuration;
using FireDetectionTemplate.Services.Monitoring;
using FireDetectionTemplate.Tests.TestSupport;
using Microsoft.Extensions.Logging;
using static FireDetectionTemplate.Tests.TestSupport.ConfigSamples;

namespace FireDetectionTemplate.Tests.Services.Monitoring;

/// <summary>
/// 처리 루프(큐 읽기·두절 확인·설정 반영·이벤트 전달)를 실제 시계로 확인합니다. 판정 규칙 자체는 엔진·판정 테스트에서 봅니다.
/// </summary>
public sealed class MonitoringStateServiceTests : IAsyncDisposable
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    private readonly ReceptionQueue _queue = new();
    private readonly RecordingHandler _recorder = new();
    private readonly RecordingTelemetry _telemetry = new();
    private readonly ListLogger _log = new();
    private FakeConfigService _config = new(Config(offlineSeconds: 60));
    private MonitoringStateService? _service;

    private static MonitoringConfig Config(int offlineSeconds, ThresholdSettings? thresholds = null)
        => new(
            [CrpChannel() with { OfflineTimeoutSeconds = offlineSeconds }],
            [Zone(1, "1라인", 16, 2, 1, "001")],
            thresholds ?? ThresholdSettings.Default);

    private async Task<MonitoringStateService> StartAsync(IDetectorEvaluator? evaluator = null, params IMonitoringEventHandler[] handlers)
    {
        _service = new MonitoringStateService(
            _config,
            [new CrpProtocolHandler()],
            _queue,
            new MonitoringStateEngine(evaluator ?? new DetectorEvaluator()),
            handlers.Length > 0 ? handlers : [_recorder],
            _telemetry,
            TimeProvider.System,
            new Logger<MonitoringStateService>(_log));
        await _service.StartAsync(CancellationToken.None);
        return _service;
    }

    public async ValueTask DisposeAsync()
    {
        if (_service != null)
        {
            await _service.StopAsync(CancellationToken.None);
            _service.Dispose();
        }
    }

    private static ReceivedBatch Batch(params (int Bay, int Level, ReportedCondition Condition, double? Temperature)[] overrides)
        => BatchAt(DateTimeOffset.UtcNow, overrides);

    private static ReceivedBatch BatchAt(DateTimeOffset now, params (int Bay, int Level, ReportedCondition Condition, double? Temperature)[] overrides)
    {
        var readings = new List<DetectorReading>();
        for (int bay = 1; bay <= 16; bay++)
        {
            for (int level = 0; level < 2; level++)
            {
                var o = overrides.FirstOrDefault(x => x.Bay == bay && x.Level == level);
                readings.Add(new DetectorReading(new DetectorLocation(1, bay, level),
                    o.Bay == 0 ? 25.0 : o.Temperature, null, null, o.Bay == 0 ? ReportedCondition.Normal : o.Condition));
            }
        }
        return new ReceivedBatch(1, "001", 1, now, readings, null, new RawFrame(1, "test", now, []));
    }

    [Fact]
    public async Task 큐에_넣은_연기_감지를_판정해_처리기에_넘긴다()
    {
        await StartAsync();

        await _queue.EnqueueAsync(Batch((3, 1, ReportedCondition.SmokeDetected, 25.0)), CancellationToken.None);

        var alarm = await _recorder.WaitForAsync(e => e.Category == MonitoringEventCategory.Alarm);
        Assert.Equal(MonitoringEventChange.Raised, alarm.Change);
        Assert.Equal(new DetectorLocation(1, 3, 1), alarm.Locations[0]);
    }

    [Fact]
    public async Task 처리기_하나가_예외를_던져도_다른_처리기는_받는다()
    {
        await StartAsync(null, new ThrowingHandler(), _recorder);

        await _queue.EnqueueAsync(Batch((3, 1, ReportedCondition.SmokeDetected, 25.0)), CancellationToken.None);

        await _recorder.WaitForAsync(e => e.Category == MonitoringEventCategory.Alarm);
        Assert.Contains(_log.At(LogLevel.Error), m => m.Contains("ThrowingHandler"));
    }

    [Fact]
    public async Task 프레임_하나의_판정_오류는_그_프레임만_건너뛰고_계속한다()
    {
        await StartAsync(new ThrowOnceEvaluator());

        await _queue.EnqueueAsync(Batch(), CancellationToken.None);
        await _queue.EnqueueAsync(Batch((5, 0, ReportedCondition.SmokeDetected, 25.0)), CancellationToken.None);

        await _recorder.WaitForAsync(e => e.Category == MonitoringEventCategory.Alarm);
        Assert.Contains(_log.At(LogLevel.Error), m => m.Contains("이 프레임만 건너뜁니다"));
    }

    [Fact]
    public async Task 두절_판정_시간이_지나면_장비_두절을_알리고_다시_받으면_복구를_알린다()
    {
        _config = new FakeConfigService(Config(offlineSeconds: 1));
        await StartAsync();
        await _queue.EnqueueAsync(Batch(), CancellationToken.None);

        var offline = await _recorder.WaitForAsync(e => e.Category == MonitoringEventCategory.DeviceOffline && e.Change == MonitoringEventChange.Raised);
        Assert.Equal("001", offline.SourceId);

        await _queue.EnqueueAsync(Batch(), CancellationToken.None);
        await _recorder.WaitForAsync(e => e.Category == MonitoringEventCategory.DeviceOffline && e.Change == MonitoringEventChange.Cleared);
    }

    [Fact]
    public async Task 저장한_임계치를_루프에서_반영해_다시_판정한다()
    {
        await StartAsync();
        await _queue.EnqueueAsync(Batch((3, 1, ReportedCondition.Normal, 50.0)), CancellationToken.None);
        await _recorder.WaitForAsync(e => e.Category == MonitoringEventCategory.Warning && e.Change == MonitoringEventChange.Raised);

        _config.Raise(Config(offlineSeconds: 60, new ThresholdSettings(48, 40, 10)));

        var alarm = await _recorder.WaitForAsync(e => e.Category == MonitoringEventCategory.Alarm);
        Assert.Equal(DetectorCause.HighTemperature, alarm.Cause);
    }

    [Fact]
    public async Task 종료하면_루프가_바로_끝난다()
    {
        var service = await StartAsync();

        var stop = service.StopAsync(CancellationToken.None);
        Assert.Same(stop, await Task.WhenAny(stop, Task.Delay(WaitLimit)));
        await stop;
        Assert.DoesNotContain(_log.At(LogLevel.Critical), _ => true);
    }

    [Fact]
    public async Task 분이_바뀐_값이_들어오면_지난_1분_측정값을_저장으로_넘긴다()
    {
        await StartAsync();
        var now = DateTimeOffset.UtcNow;
        await _queue.EnqueueAsync(BatchAt(now, (3, 1, ReportedCondition.Normal, 40.0)), CancellationToken.None);
        await _queue.EnqueueAsync(BatchAt(now.AddSeconds(1), (3, 1, ReportedCondition.Normal, 30.0)), CancellationToken.None);
        await _queue.EnqueueAsync(BatchAt(now.AddMinutes(2)), CancellationToken.None);

        var minute = await _telemetry.WaitForAsync(m => m.Detectors.Count > 0);
        Assert.Equal(32, minute.Detectors.Count);
        var cell = minute.Detectors.Single(d => d.Bay == 3 && d.Level == 1);
        Assert.Equal(40.0, cell.MaxTemperature); // 1분 안의 최고값 (마지막 값 30이 아님)
        Assert.Equal(DetectorStatus.Normal, cell.WorstStatus);
        Assert.Equal("1라인", Assert.Single(minute.Zones).ZoneName);
    }

    private sealed class RecordingTelemetry : ITelemetrySink
    {
        private readonly ConcurrentQueue<TelemetryMinute> _minutes = new();

        public void Enqueue(TelemetryMinute minute) => _minutes.Enqueue(minute);

        public async Task<TelemetryMinute> WaitForAsync(Func<TelemetryMinute, bool> predicate)
        {
            var limit = DateTime.UtcNow + WaitLimit;
            while (true)
            {
                var found = _minutes.FirstOrDefault(predicate);
                if (found != null) return found;
                if (DateTime.UtcNow > limit) throw new TimeoutException("1분 측정값이 오지 않았습니다");
                await Task.Delay(10);
            }
        }
    }

    private sealed class RecordingHandler : IMonitoringEventHandler
    {
        private readonly ConcurrentQueue<MonitoringEvent> _events = new();

        public void Handle(MonitoringEvent monitoringEvent) => _events.Enqueue(monitoringEvent);

        public async Task<MonitoringEvent> WaitForAsync(Func<MonitoringEvent, bool> predicate)
        {
            var limit = DateTime.UtcNow + WaitLimit;
            while (true)
            {
                var found = _events.FirstOrDefault(predicate);
                if (found != null) return found;
                if (DateTime.UtcNow > limit) throw new TimeoutException("기다린 이벤트가 오지 않았습니다");
                await Task.Delay(10);
            }
        }
    }

    private sealed class ThrowingHandler : IMonitoringEventHandler
    {
        public void Handle(MonitoringEvent monitoringEvent) => throw new InvalidOperationException("처리기 오류");
    }

    private sealed class ThrowOnceEvaluator : IDetectorEvaluator
    {
        private readonly DetectorEvaluator _inner = new();
        private int _calls;

        public Evaluation Evaluate(ReportedCondition condition, double? temperature, Evaluation previous, ThresholdSettings thresholds, double? zoneAverage)
        {
            if (Interlocked.Increment(ref _calls) == 1) throw new InvalidOperationException("판정 오류");
            return _inner.Evaluate(condition, temperature, previous, thresholds, zoneAverage);
        }
    }

    private sealed class FakeConfigService(MonitoringConfig initial) : IMonitoringConfigService
    {
        public MonitoringConfig Current { get; private set; } = initial;

        public event EventHandler<MonitoringConfigChangedEventArgs>? ConfigChanged;

        public void Load()
        {
        }

        public Task<MonitoringConfig> SaveAsync(MonitoringConfig config) => throw new NotSupportedException();

        public void Raise(MonitoringConfig config)
        {
            var previous = Current;
            Current = config;
            ConfigChanged?.Invoke(this, new MonitoringConfigChangedEventArgs(previous, config));
        }
    }
}
