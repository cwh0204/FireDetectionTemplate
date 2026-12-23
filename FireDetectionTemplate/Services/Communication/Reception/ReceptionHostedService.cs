using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Services.Communication.Commands;
using FireDetectionTemplate.Services.Communication.Protocols;
using FireDetectionTemplate.Services.Communication.Transport;
using FireDetectionTemplate.Services.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Services.Communication.Reception;

/// <summary>
/// 설정에 있는 통신 채널을 열어 수신하고, 설정이 바뀌면 재시작 없이 반영합니다.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>바뀐 채널만 닫았다 다시 엽니다. 포트·전송 방식·두절 시간이 같으면 이름이나 구역 배치가 바뀌어도 연결을 유지합니다.</item>
/// <item>사용 안 함으로 바꾸거나 지운 채널은 닫습니다.</item>
/// <item>채널마다 따로 실행되므로 한 채널의 실패가 다른 채널을 멈추지 않습니다.</item>
/// </list>
/// </remarks>
public sealed class ReceptionHostedService : BackgroundService, IDeviceCommandSender, IConnectedDeviceReader
{
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

    private readonly IMonitoringConfigService _configService;
    private readonly IReadOnlyDictionary<ProtocolKind, IProtocolHandler> _protocols;
    private readonly IChannelTransportFactory _transportFactory;
    private readonly IReceptionQueue _queue;
    private readonly TimeProvider _timeProvider;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<ReceptionHostedService> _logger;

    private readonly SemaphoreSlim _applyLock = new(1, 1);
    private readonly Dictionary<int, RunningChannel> _running = [];
    private CancellationToken _stoppingToken;

    public ReceptionHostedService(
        IMonitoringConfigService configService,
        IEnumerable<IProtocolHandler> protocols,
        IChannelTransportFactory transportFactory,
        IReceptionQueue queue,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory)
    {
        _configService = configService;
        _protocols = protocols.ToDictionary(p => p.Protocol);
        _transportFactory = transportFactory;
        _queue = queue;
        _timeProvider = timeProvider;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<ReceptionHostedService>();
    }

    /// <summary>지금 열려 있는 채널 id (테스트·진단용)</summary>
    public IReadOnlyCollection<int> RunningChannelIds
    {
        get
        {
            lock (_running) return [.. _running.Keys];
        }
    }

    /// <summary>설정 반영이 끝날 때마다 발생합니다 (테스트·진단용).</summary>
    public event EventHandler? Applied;

    public Task<DeviceCommandOutcome> SendAsync(DeviceCommand command, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        RunningChannel? running;
        lock (_running) _running.TryGetValue(command.ChannelId, out running);
        return running == null
            ? Task.FromResult(DeviceCommandOutcome.NotConnected)
            : running.Receiver.SendCommandAsync(command, timeout, cancellationToken);
    }

    public IReadOnlyList<ConnectedDevice> GetConnectedDevices()
    {
        lock (_running) return _running.Values.SelectMany(r => r.Receiver.GetConnectedDevices()).ToList();
    }

    // 호스트 시작은 UI 스레드에서 불리므로, 이후 작업이 UI 스레드로 돌아오지 않게 스레드 풀에서 실행한다.
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
        => Task.Run(() => RunAsync(stoppingToken), CancellationToken.None);

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        _stoppingToken = stoppingToken;
        _configService.ConfigChanged += OnConfigChanged;

        try
        {
            await ApplyAsync().ConfigureAwait(false);
            await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 종료
        }
        finally
        {
            _configService.ConfigChanged -= OnConfigChanged;
            await StopAllAsync().ConfigureAwait(false);
        }
    }

    private void OnConfigChanged(object? sender, MonitoringConfigChangedEventArgs e)
    {
        // 저장한 스레드(UI)를 붙잡지 않도록 따로 실행한다. 항상 최신 설정을 반영하므로 저장이 연달아 일어나도 순서가 꼬이지 않는다.
        _ = Task.Run(async () =>
        {
            try
            {
                await ApplyAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException && _stoppingToken.IsCancellationRequested)
            {
                // 종료 중
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "바뀐 통신 설정을 반영하지 못했습니다");
            }
        });
    }

    /// <summary>현재 설정에 맞게 채널을 열고 닫습니다.</summary>
    public async Task ApplyAsync()
    {
        await _applyLock.WaitAsync(_stoppingToken).ConfigureAwait(false);
        try
        {
            if (_stoppingToken.IsCancellationRequested) return;

            MonitoringConfig config = _configService.Current;
            var mappers = new Dictionary<ProtocolKind, ILocationMapper>();
            foreach (var (kind, protocol) in _protocols)
            {
                mappers[kind] = protocol.CreateMapper(config);
            }

            var desired = new Dictionary<int, ChannelConfig>();
            foreach (var channel in config.Channels.Where(c => c.IsEnabled))
            {
                if (!_protocols.ContainsKey(channel.Protocol) || !_transportFactory.Supports(channel.Transport))
                {
                    _logger.LogWarning("[{Channel}] 아직 구현하지 않은 프로토콜·전송 방식이라 열지 않습니다 ({Protocol}, {Transport})",
                        channel.Name, channel.Protocol, channel.Transport);
                    continue;
                }
                desired[channel.Id] = channel;
            }

            // 1. 지웠거나, 끄거나, 연결 설정이 바뀐 채널을 닫는다 (같은 포트를 다시 열 수 있게 먼저 닫음).
            List<RunningChannel> toStop;
            lock (_running)
            {
                toStop = _running.Values
                    .Where(r => !desired.TryGetValue(r.Receiver.Channel.Id, out var next) || NeedsRestart(r.Receiver.Channel, next))
                    .ToList();
                foreach (var r in toStop) _running.Remove(r.Receiver.Channel.Id);
            }
            await StopAsync(toStop).ConfigureAwait(false);

            // 2. 그대로인 채널은 이름·구역 배치만 바꾸고, 새 채널을 연다.
            int started = 0;
            lock (_running)
            {
                foreach (var channel in desired.Values)
                {
                    var mapper = mappers[channel.Protocol];
                    if (_running.TryGetValue(channel.Id, out var running))
                    {
                        running.Receiver.Update(channel, mapper);
                        continue;
                    }

                    _running[channel.Id] = Start(channel, mapper);
                    started++;
                }
            }

            int restarted = toStop.Count(r => desired.ContainsKey(r.Receiver.Channel.Id));
            _logger.LogInformation("통신 채널 반영: 수신 중 {Running}개 (새로 열기 {Started}개, 그중 다시 열기 {Restarted}개, 닫기 {Stopped}개)",
                desired.Count, started, restarted, toStop.Count - restarted);
        }
        finally
        {
            _applyLock.Release();
        }

        Applied?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>연결을 다시 맺어야 하는 변경인지. 이름만 바뀐 경우는 연결을 유지한다.</summary>
    private static bool NeedsRestart(ChannelConfig current, ChannelConfig next)
        => current with { Name = "" } != next with { Name = "" };

    private RunningChannel Start(ChannelConfig channel, ILocationMapper mapper)
    {
        var receiver = new ChannelReceiver(
            channel,
            _protocols[channel.Protocol],
            _transportFactory.Create(channel),
            mapper,
            _queue,
            _timeProvider,
            _loggerFactory.CreateLogger<ChannelReceiver>());

        var cts = CancellationTokenSource.CreateLinkedTokenSource(_stoppingToken);
        var task = Task.Run(() => receiver.RunAsync(cts.Token), CancellationToken.None);
        return new RunningChannel(receiver, cts, task);
    }

    private async Task StopAllAsync()
    {
        List<RunningChannel> all;
        lock (_running)
        {
            all = [.. _running.Values];
            _running.Clear();
        }
        await StopAsync(all).ConfigureAwait(false);
    }

    private async Task StopAsync(IReadOnlyCollection<RunningChannel> channels)
    {
        if (channels.Count == 0) return;

        foreach (var channel in channels)
        {
            channel.Cts.Cancel();
        }

        try
        {
            await Task.WhenAll(channels.Select(c => c.Task)).WaitAsync(StopTimeout, _timeProvider).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _logger.LogWarning("통신 채널을 닫는 데 {Seconds}초 넘게 걸리고 있습니다", StopTimeout.TotalSeconds);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "통신 채널을 닫는 중 오류");
        }
        finally
        {
            // 아직 끝나지 않은 채널의 토큰은 계속 쓰이므로, 끝난 채널만 정리한다.
            foreach (var channel in channels.Where(c => c.Task.IsCompleted))
            {
                channel.Cts.Dispose();
            }
        }
    }

    public override void Dispose()
    {
        _applyLock.Dispose();
        base.Dispose();
    }

    private sealed record RunningChannel(ChannelReceiver Receiver, CancellationTokenSource Cts, Task Task);
}
