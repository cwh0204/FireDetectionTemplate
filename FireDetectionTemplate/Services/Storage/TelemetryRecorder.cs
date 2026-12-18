using System.Threading.Channels;
using FireDetectionTemplate.Models.Storage;
using FireDetectionTemplate.Services.Diagnostics;
using FireDetectionTemplate.Services.Monitoring;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Services.Storage;

/// <summary>
/// 처리 루프가 1분마다 넘기는 측정값을 월별 파일에 쓰고, 1시간마다(저장 설정을 바꾸면 1분 안에) 오래된 파일을 정리합니다.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>쓰기가 밀리면 최근 <see cref="QueueCapacity"/>분만 남기고 오래된 1분부터 버립니다 (판정은 영향 없음).</item>
/// <item>쓰기가 실패하면 파일을 닫고 한 번 다시 열어 씁니다. 그래도 실패하면 그 1분은 버리고 오류 로그를 남깁니다.</item>
/// </list>
/// </remarks>
public sealed class TelemetryRecorder : BackgroundService, ITelemetrySink
{
    public const int QueueCapacity = 30;
    public static readonly TimeSpan MaintenanceInterval = TimeSpan.FromHours(1);
    private static readonly TimeSpan MaintenanceCheck = TimeSpan.FromMinutes(1);

    private readonly TelemetryFileStore _store;
    private readonly TelemetryMaintenance _maintenance;
    private readonly IStorageSettingsService _settings;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<TelemetryRecorder> _logger;
    private readonly LogThrottle _failureLog;
    private readonly Channel<TelemetryMinute> _queue;
    private readonly Lock _storeGate = new();
    private int _dropped;
    private volatile bool _maintenanceRequested = true;

    public TelemetryRecorder(TelemetryFileStore store, TelemetryMaintenance maintenance, IStorageSettingsService settings,
        TimeProvider timeProvider, ILogger<TelemetryRecorder> logger)
    {
        _store = store;
        _maintenance = maintenance;
        _settings = settings;
        _timeProvider = timeProvider;
        _logger = logger;
        _failureLog = new LogThrottle(timeProvider, TimeSpan.FromMinutes(10));
        _queue = Channel.CreateBounded<TelemetryMinute>(
            new BoundedChannelOptions(QueueCapacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true },
            _ => Interlocked.Increment(ref _dropped));
        _settings.Changed += OnSettingsChanged;
    }

    public void Enqueue(TelemetryMinute minute) => _queue.Writer.TryWrite(minute);

    private void OnSettingsChanged(object? sender, EventArgs e) => _maintenanceRequested = true;

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
        => Task.Run(() => Task.WhenAll(WriteLoopAsync(stoppingToken), MaintenanceLoopAsync(stoppingToken)), CancellationToken.None);

    private async Task WriteLoopAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var minute in _queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                Write(minute);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 종료
        }
        catch (Exception ex)
        {
            _logger.LogCritical(ex, "측정값 저장 루프가 멈췄습니다 (감시·경보는 계속됨)");
        }
        finally
        {
            while (_queue.Reader.TryRead(out var minute)) Write(minute);
            lock (_storeGate) _store.Close();
        }
    }

    /// <summary>1분 측정값 하나를 씁니다. 예외를 던지지 않습니다.</summary>
    public void Write(TelemetryMinute minute)
    {
        int dropped = Interlocked.Exchange(ref _dropped, 0);
        if (dropped > 0) _logger.LogError("측정값 저장이 밀려 오래된 1분 측정값 {Count}개를 버렸습니다", dropped);

        lock (_storeGate)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    _store.Write(minute);
                    return;
                }
                catch (Exception ex)
                {
                    _store.Close(); // 다음 쓰기 때 다시 연다
                    if (attempt < 2) continue;

                    if (_failureLog.ShouldLog(out int suppressed))
                        _logger.LogError(ex, "1분 측정값 저장 실패 ({Minute:yyyy-MM-dd HH:mm}), 이 1분은 저장하지 않습니다 (같은 오류 {Suppressed}건 생략)",
                            minute.Minute.ToLocalTime(), suppressed);
                    return;
                }
            }
        }
    }

    private async Task MaintenanceLoopAsync(CancellationToken stoppingToken)
    {
        long last = _timeProvider.GetTimestamp();
        try
        {
            using var timer = new PeriodicTimer(MaintenanceCheck, _timeProvider);
            do
            {
                if (_maintenanceRequested || _timeProvider.GetElapsedTime(last) >= MaintenanceInterval)
                {
                    _maintenanceRequested = false;
                    last = _timeProvider.GetTimestamp();
                    RunMaintenance();
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 종료
        }
    }

    /// <summary>보관 기간·여유 공간 정리. 예외를 던지지 않습니다.</summary>
    public void RunMaintenance()
    {
        try
        {
            IReadOnlyList<string> deleted;
            lock (_storeGate)
            {
                deleted = _maintenance.Run(_settings.Current, _store.OpenMonths.ToList());
            }
            if (deleted.Count > 0) _logger.LogInformation("측정값 정리: 파일 {Count}개 삭제", deleted.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "측정값 파일 정리 실패 (다음 정리 때 다시 시도)");
        }
    }

    public override void Dispose()
    {
        _settings.Changed -= OnSettingsChanged;
        _store.Dispose();
        base.Dispose();
    }
}
