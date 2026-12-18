using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Communication.Protocols;
using FireDetectionTemplate.Services.Communication.Reception;
using FireDetectionTemplate.Services.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Services.Monitoring;

/// <summary>
/// 수신 큐를 읽어 판정하고, 1초마다 장비 통신 두절을 확인하며, 상태 변화 이벤트를 처리기들에 넘깁니다.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>상태(<see cref="MonitoringStateEngine"/>)는 이 루프 하나에서만 바꿉니다. 설정 변경도 루프 안에서 반영합니다.</item>
/// <item>프레임 하나·처리기 하나의 예외는 잡아 로그를 남기고 계속합니다 (AGENTS.md 3절 경보 누락 방지).</item>
/// <item>1분마다 수신·상태 요약을 남깁니다.</item>
/// <item>분이 바뀌면 지난 1분의 측정값을 엔진에서 꺼내 <see cref="ITelemetrySink"/>로 넘깁니다 (수신 시각 기준).</item>
/// </list>
/// </remarks>
public sealed class MonitoringStateService : BackgroundService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan SummaryInterval = TimeSpan.FromMinutes(1);

    /// <summary>큐가 계속 차 있어도 두절 확인이 밀리지 않게, 이만큼 처리하면 한 번 확인하고 넘어간다.</summary>
    private const int MaxBatchesPerTurn = 500;

    private readonly IMonitoringConfigService _configService;
    private readonly IReadOnlyList<IProtocolHandler> _protocols;
    private readonly IReceptionQueue _queue;
    private readonly MonitoringStateEngine _engine;
    private readonly IReadOnlyList<IMonitoringEventHandler> _handlers;
    private readonly ITelemetrySink _telemetry;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MonitoringStateService> _logger;

    private volatile bool _configChanged;
    private DateTimeOffset _currentMinute;
    private int _frames;
    private int _readings;
    private readonly HashSet<(int ChannelId, string SourceId)> _sources = [];

    public MonitoringStateService(
        IMonitoringConfigService configService,
        IEnumerable<IProtocolHandler> protocols,
        IReceptionQueue queue,
        MonitoringStateEngine engine,
        IEnumerable<IMonitoringEventHandler> handlers,
        ITelemetrySink telemetry,
        TimeProvider timeProvider,
        ILogger<MonitoringStateService> logger)
    {
        _configService = configService;
        _protocols = [.. protocols];
        _queue = queue;
        _engine = engine;
        _handlers = [.. handlers];
        _telemetry = telemetry;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    // 호스트 시작은 UI 스레드에서 불리므로 스레드 풀에서 실행한다.
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
        => Task.Run(() => RunAsync(stoppingToken), CancellationToken.None);

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        _configService.ConfigChanged += OnConfigChanged;
        try
        {
            ApplyConfig();
            _currentMinute = FloorToMinute(_timeProvider.GetUtcNow());

            long lastCheck = _timeProvider.GetTimestamp();
            long summaryStart = lastCheck;
            Task<bool>? waitForData = null;

            while (!stoppingToken.IsCancellationRequested)
            {
                if (_configChanged)
                {
                    _configChanged = false;
                    ApplyConfig();
                }

                int processed = 0;
                while (processed < MaxBatchesPerTurn && _queue.Reader.TryRead(out var batch))
                {
                    ProcessBatch(batch);
                    processed++;
                }

                if (_timeProvider.GetElapsedTime(lastCheck) >= CheckInterval)
                {
                    lastCheck = _timeProvider.GetTimestamp();
                    CheckDevices();
                    RollMinute(_timeProvider.GetUtcNow());

                    if (_timeProvider.GetElapsedTime(summaryStart) >= SummaryInterval)
                    {
                        summaryStart = lastCheck;
                        LogSummary();
                    }
                }

                if (processed >= MaxBatchesPerTurn) continue; // 큐에 남은 것을 바로 이어서 처리

                // 다음 데이터 또는 다음 두절 확인 시각까지 기다린다.
                waitForData ??= _queue.Reader.WaitToReadAsync(stoppingToken).AsTask();
                var remaining = CheckInterval - _timeProvider.GetElapsedTime(lastCheck);
                if (remaining > TimeSpan.Zero)
                {
                    using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    var delay = Task.Delay(remaining, _timeProvider, delayCts.Token);
                    var finished = await Task.WhenAny(waitForData, delay).ConfigureAwait(false);
                    delayCts.Cancel();
                    if (finished != waitForData) continue;
                }

                if (!waitForData.IsCompleted) continue;
                if (waitForData.IsCanceled || stoppingToken.IsCancellationRequested) break;
                if (!await waitForData.ConfigureAwait(false)) break; // 큐가 닫힘
                waitForData = null;
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 종료
        }
        catch (Exception ex)
        {
            // 여기까지 오면 판정이 멈춘다. 반드시 남긴다.
            _logger.LogCritical(ex, "판정·상태 관리 루프가 멈췄습니다");
            throw;
        }
        finally
        {
            _configService.ConfigChanged -= OnConfigChanged;
        }
    }

    private void OnConfigChanged(object? sender, MonitoringConfigChangedEventArgs e) => _configChanged = true;

    private void ApplyConfig()
    {
        try
        {
            var config = _configService.Current;
            var devices = _protocols.SelectMany(p => p.CreateMapper(config).Devices).ToList();
            var events = _engine.ApplyConfig(config, devices, _timeProvider.GetUtcNow());
            Publish(events);

            _logger.LogInformation("판정 설정 반영: 구역 {Zones}개, 감시 장비 {Devices}개, 임계치 고온 {High}℃ / 주의 {Warning}℃ / 편차 {Delta}℃",
                config.Zones.Count, devices.Count, config.Thresholds.HighTemperature, config.Thresholds.WarningTemperature, config.Thresholds.DeltaTemperature);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "바뀐 설정을 판정에 반영하지 못했습니다 (이전 설정으로 계속 판정)");
        }
    }

    private void ProcessBatch(ReceivedBatch batch)
    {
        _frames++;
        _readings += batch.Readings.Count;
        _sources.Add((batch.ChannelId, batch.SourceId));

        try
        {
            RollMinute(batch.ReceivedAt); // 새 분의 값이면 지난 1분을 먼저 넘긴다
            Publish(_engine.Process(batch));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "수신값 판정 중 오류 (장비 {Source}, {Remote}). 이 프레임만 건너뜁니다", batch.SourceId, batch.Raw.RemoteEndPoint);
        }
    }

    private void CheckDevices()
    {
        try
        {
            Publish(_engine.CheckDevices(_timeProvider.GetUtcNow()));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "통신 두절 확인 중 오류");
        }
    }

    /// <summary><paramref name="time"/>이 지금 모으는 1분보다 뒤면 모은 측정값을 저장으로 넘기고 새 1분을 시작한다.</summary>
    private void RollMinute(DateTimeOffset time)
    {
        var minute = FloorToMinute(time);
        if (minute <= _currentMinute) return;

        var finished = _currentMinute;
        _currentMinute = minute;
        try
        {
            _telemetry.Enqueue(_engine.CollectMinute(finished));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "1분 측정값 넘기기 실패 ({Minute:HH:mm}). 이 1분은 저장되지 않습니다", finished.ToLocalTime());
        }
    }

    public static DateTimeOffset FloorToMinute(DateTimeOffset time)
        => new(time.UtcTicks - time.UtcTicks % TimeSpan.TicksPerMinute, TimeSpan.Zero);

    private void Publish(IReadOnlyList<MonitoringEvent> events)
    {
        foreach (var monitoringEvent in events)
        {
            foreach (var handler in _handlers)
            {
                try
                {
                    handler.Handle(monitoringEvent);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "이벤트 처리기 {Handler} 오류 ({Category} {Change})",
                        handler.GetType().Name, monitoringEvent.Category, monitoringEvent.Change);
                }
            }
        }
    }

    private void LogSummary()
    {
        var zones = _engine.GetZoneSummaries();
        var (devices, offlineDevices) = _engine.DeviceCounts;
        _logger.LogInformation(
            "최근 1분: 프레임 {Frames}건, 수신 장비 {Sources}대, 감지기 값 {Readings}개 / 감시 장비 {Devices}대 중 두절 {OfflineDevices}대 / 정상 {Normal} · 주의 {Warning} · 화재 {Alarm} · 고장 {Fault} · 두절 {Offline} · 수신 전 {Unknown}",
            _frames, _sources.Count, _readings, devices, offlineDevices,
            zones.Sum(z => z.Normal), zones.Sum(z => z.Warning), zones.Sum(z => z.Alarm),
            zones.Sum(z => z.Fault), zones.Sum(z => z.Offline), zones.Sum(z => z.Unknown));

        _frames = 0;
        _readings = 0;
        _sources.Clear();
    }
}
