using FireDetectionTemplate.Models.Alarms;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Storage;
using FireDetectionTemplate.Services.Alarms;
using FireDetectionTemplate.Services.Diagnostics;
using FireDetectionTemplate.Services.Monitoring;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Services.Storage;

/// <summary>
/// 이벤트·사용자 조작·경보 정밀 기록·확인 안 한 화재 목록을 <c>app.duckdb</c>에 저장합니다.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>받는 쪽(<see cref="Handle"/> 등)은 큐에 넣기만 해서 판정·경보를 붙잡지 않습니다. 1초마다 모아서 씁니다.</item>
/// <item>DB 쓰기가 실패하면 버리지 않고 다음에 다시 씁니다. 쌓인 양이 종류별 <see cref="MaxQueued"/>건을 넘으면
///       오래된 것부터 버리고 오류 로그를 남깁니다 (AGENTS.md 3절: 저장 실패가 판정·경보를 멈추게 하지 않음).</item>
/// <item>1시간마다(저장 설정을 바꾸면 바로) 보관 기간이 지난 경보 정밀 기록을 지웁니다. 이벤트는 지우지 않습니다.</item>
/// <item>종료할 때 남은 것을 마지막으로 씁니다. 처리 루프보다 먼저 등록해 처리 루프가 멈춘 뒤에 멈추게 합니다.</item>
/// </list>
/// </remarks>
public sealed class EventRecorder : BackgroundService, IMonitoringEventHandler, IAlarmStore, IAlarmSampleSink
{
    public const int MaxQueued = 10_000;
    public static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan CleanupInterval = TimeSpan.FromHours(1);

    private readonly EventRepository _repository;
    private readonly IStorageSettingsService _settings;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<EventRecorder> _logger;
    private readonly LogThrottle _failureLog;

    private readonly Lock _gate = new();
    private readonly Queue<EventRecord> _events = new();
    private readonly Queue<AlarmSample> _samples = new();
    private IReadOnlyList<FireAlarmEntry>? _pendingFires;
    private int _droppedEvents;
    private int _droppedSamples;

    // 쓰기 쪽 (한 번에 하나의 Flush만)
    private readonly Lock _flushGate = new();
    private readonly List<EventRecord> _unsentEvents = [];
    private readonly List<AlarmSample> _unsentSamples = [];
    private bool _failing;

    private volatile bool _cleanupRequested = true;

    public EventRecorder(EventRepository repository, IStorageSettingsService settings, TimeProvider timeProvider, ILogger<EventRecorder> logger)
    {
        _repository = repository;
        _settings = settings;
        _timeProvider = timeProvider;
        _logger = logger;
        _failureLog = new LogThrottle(timeProvider, TimeSpan.FromMinutes(1));
        _settings.Changed += OnSettingsChanged;
    }

    // ------------------------------------------------------------------ 받기 (큐에 넣기만)

    public void Handle(MonitoringEvent e) => EnqueueEvent(EventRepository.ToRecord(e));

    public void RecordOperatorAction(OperatorAction action)
    {
        try
        {
            EnqueueEvent(EventRepository.ToRecord(action));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "사용자 조작 기록을 저장 대기열에 넣지 못했습니다");
        }
    }

    public void Add(in AlarmSample sample)
    {
        lock (_gate)
        {
            if (_samples.Count >= MaxQueued)
            {
                _samples.Dequeue();
                _droppedSamples++;
            }
            _samples.Enqueue(sample);
        }
    }

    public void SavePendingFires(IReadOnlyList<FireAlarmEntry> pending)
    {
        lock (_gate) _pendingFires = pending;
    }

    public IReadOnlyList<FireAlarmEntry> LoadPendingFires() => _repository.LoadPendingFires();

    private void EnqueueEvent(EventRecord record)
    {
        lock (_gate)
        {
            if (_events.Count >= MaxQueued)
            {
                _events.Dequeue();
                _droppedEvents++;
            }
            _events.Enqueue(record);
        }
    }

    private void OnSettingsChanged(object? sender, EventArgs e) => _cleanupRequested = true;

    // ------------------------------------------------------------------ 쓰기

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
        => Task.Run(() => RunAsync(stoppingToken), CancellationToken.None);

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        long lastCleanup = _timeProvider.GetTimestamp();
        try
        {
            using var timer = new PeriodicTimer(FlushInterval, _timeProvider);
            do
            {
                Flush();

                if (_cleanupRequested || _timeProvider.GetElapsedTime(lastCleanup) >= CleanupInterval)
                {
                    _cleanupRequested = false;
                    lastCleanup = _timeProvider.GetTimestamp();
                    Cleanup();
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 종료
        }
        catch (Exception ex)
        {
            _logger.LogCritical(ex, "이벤트 저장 루프가 멈췄습니다 (감시·경보는 계속됨)");
        }
        finally
        {
            if (!Flush()) _logger.LogError("종료 전에 저장하지 못한 이벤트가 있습니다");
        }
    }

    /// <summary>대기 중인 것을 씁니다. 실패한 것은 남겨 두고 다음에 다시 씁니다.</summary>
    /// <returns>모두 썼으면 true</returns>
    public bool Flush()
    {
        lock (_flushGate)
        {
            IReadOnlyList<FireAlarmEntry>? pending;
            int droppedEvents, droppedSamples;
            lock (_gate)
            {
                _unsentEvents.AddRange(_events);
                _events.Clear();
                _unsentSamples.AddRange(_samples);
                _samples.Clear();
                pending = _pendingFires;
                _pendingFires = null;
                droppedEvents = _droppedEvents + Trim(_unsentEvents);
                droppedSamples = _droppedSamples + Trim(_unsentSamples);
                _droppedEvents = 0;
                _droppedSamples = 0;
            }

            if (droppedEvents > 0)
                _logger.LogError("이벤트 저장이 밀려 오래된 이벤트 {Count}건을 버렸습니다 (DB 쓰기 실패가 계속됨)", droppedEvents);
            if (droppedSamples > 0)
                _logger.LogError("경보 정밀 기록 저장이 밀려 오래된 기록 {Count}건을 버렸습니다", droppedSamples);

            bool ok = true;
            try
            {
                _repository.WriteEvents(_unsentEvents, pending);
                _unsentEvents.Clear();
            }
            catch (Exception ex)
            {
                ok = false;
                if (pending != null)
                {
                    lock (_gate) _pendingFires ??= pending; // 그사이 더 새 목록이 왔으면 그것을 쓴다
                }
                LogFailure(ex, "이벤트", _unsentEvents.Count);
            }

            try
            {
                _repository.WriteSamples(_unsentSamples);
                _unsentSamples.Clear();
            }
            catch (Exception ex)
            {
                ok = false;
                LogFailure(ex, "경보 정밀 기록", _unsentSamples.Count);
            }

            if (ok && _failing)
            {
                _failing = false;
                _logger.LogInformation("이벤트 저장이 다시 됩니다");
            }
            return ok;
        }
    }

    private static int Trim<T>(List<T> unsent)
    {
        int over = unsent.Count - MaxQueued;
        if (over <= 0) return 0;
        unsent.RemoveRange(0, over);
        return over;
    }

    private void LogFailure(Exception ex, string what, int waiting)
    {
        _failing = true;
        if (_failureLog.ShouldLog(out int suppressed))
            _logger.LogError(ex, "{What} 저장 실패, 대기 {Waiting}건은 다시 씁니다 (같은 오류 {Suppressed}건 생략)", what, waiting, suppressed);
    }

    /// <summary>보관 기간이 지난 경보 정밀 기록을 지웁니다.</summary>
    public void Cleanup()
    {
        try
        {
            int days = _settings.Current.SampleRetentionDays;
            int deleted = _repository.DeleteSamplesBefore(_timeProvider.GetUtcNow() - TimeSpan.FromDays(days));
            if (deleted > 0) _logger.LogInformation("보관 기간({Days}일)이 지난 경보 정밀 기록 {Count}건을 지웠습니다", days, deleted);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "경보 정밀 기록 정리 실패 (다음 정리 때 다시 시도)");
        }
    }

    public override void Dispose()
    {
        _settings.Changed -= OnSettingsChanged;
        base.Dispose();
    }
}
