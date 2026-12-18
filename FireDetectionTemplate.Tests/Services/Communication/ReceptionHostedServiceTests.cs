using System.Collections.Concurrent;
using System.Net;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Services.Communication.Protocols.Crp;
using FireDetectionTemplate.Services.Communication.Reception;
using FireDetectionTemplate.Services.Communication.Transport;
using FireDetectionTemplate.Services.Configuration;
using FireDetectionTemplate.Tests.TestSupport;

namespace FireDetectionTemplate.Tests.Services.Communication;

/// <summary>
/// 설정을 저장했을 때 바뀐 채널만 다시 여는지 확인합니다. 실제 포트는 열지 않습니다.
/// </summary>
public sealed class ReceptionHostedServiceTests : IAsyncDisposable
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    private readonly FakeConfigService _config = new(ConfigSamples.TwoLines());
    private readonly FakeTransportFactory _transports = new();
    private readonly ReceptionHostedService _service;

    public ReceptionHostedServiceTests()
    {
        _service = new ReceptionHostedService(
            _config, [new CrpProtocolHandler()], _transports, new ReceptionQueue(), TimeProvider.System, new ListLogger());
    }

    private async Task StartAsync()
    {
        var applied = WaitForApplied();
        await _service.StartAsync(CancellationToken.None);
        await applied;
    }

    private Task WaitForApplied()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler? handler = null;
        handler = (_, _) =>
        {
            _service.Applied -= handler;
            tcs.TrySetResult();
        };
        _service.Applied += handler;
        return tcs.Task.WaitAsync(WaitLimit);
    }

    private async Task SaveAsync(MonitoringConfig config)
    {
        var applied = WaitForApplied();
        _config.Raise(config);
        await applied;
    }

    private static MonitoringConfig WithChannels(params ChannelConfig[] channels)
        => ConfigSamples.TwoLines() with { Channels = channels };

    [Fact]
    public async Task 시작하면_사용_중인_채널을_연다()
    {
        await StartAsync();

        Assert.Equal([1], _service.RunningChannelIds);
        await _transports.WaitListeningAsync(1, count: 1);
    }

    [Fact]
    public async Task 이름만_바뀌면_연결을_유지한다()
    {
        await StartAsync();

        await SaveAsync(WithChannels(ConfigSamples.CrpChannel(name: "새 이름")));

        Assert.Equal(1, _transports.CreatedCount(1));
        Assert.Equal(0, _transports.StoppedCount(1));
    }

    [Fact]
    public async Task 구역만_바뀌면_연결을_유지한다()
    {
        await StartAsync();

        await SaveAsync(ConfigSamples.TwoLines() with { Zones = [ConfigSamples.Zone(9, "새 구역", 16, 16, 1, "777")] });

        Assert.Equal(1, _transports.CreatedCount(1));
    }

    [Fact]
    public async Task 포트가_바뀌면_닫고_다시_연다()
    {
        await StartAsync();
        await _transports.WaitListeningAsync(1, count: 1);

        await SaveAsync(WithChannels(ConfigSamples.CrpChannel(port: 5001)));

        Assert.Equal(1, _transports.StoppedCount(1));
        Assert.Equal(2, _transports.CreatedCount(1));
        Assert.Equal(5001, _transports.LastPort(1));
        Assert.Equal([1], _service.RunningChannelIds);
    }

    [Fact]
    public async Task 사용_안_함으로_바꾸면_닫는다()
    {
        await StartAsync();
        await _transports.WaitListeningAsync(1, count: 1);

        await SaveAsync(WithChannels(ConfigSamples.CrpChannel(enabled: false)));

        Assert.Empty(_service.RunningChannelIds);
        Assert.Equal(1, _transports.StoppedCount(1));
    }

    [Fact]
    public async Task 채널을_추가하면_새_채널만_연다()
    {
        await StartAsync();

        await SaveAsync(WithChannels(ConfigSamples.CrpChannel(), ConfigSamples.CrpChannel(id: 2, name: "2번", port: 5002)));

        Assert.Equal([1, 2], _service.RunningChannelIds.Order());
        Assert.Equal(1, _transports.CreatedCount(1));
        Assert.Equal(1, _transports.CreatedCount(2));
    }

    [Fact]
    public async Task 구현하지_않은_전송_방식은_열지_않는다()
    {
        _config.Current = WithChannels(ConfigSamples.CrpChannel() with { Transport = TransportKind.Serial });

        await StartAsync();

        Assert.Empty(_service.RunningChannelIds);
    }

    [Fact]
    public async Task 종료하면_모든_채널을_닫는다()
    {
        await StartAsync();
        await _transports.WaitListeningAsync(1, count: 1);

        await _service.StopAsync(CancellationToken.None);

        Assert.Equal(1, _transports.StoppedCount(1));
    }

    public async ValueTask DisposeAsync()
    {
        await _service.StopAsync(CancellationToken.None);
        _service.Dispose();
    }

    private sealed class FakeConfigService(MonitoringConfig initial) : IMonitoringConfigService
    {
        public MonitoringConfig Current { get; set; } = initial;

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

    private sealed class FakeTransportFactory : IChannelTransportFactory
    {
        private readonly ConcurrentDictionary<int, ConcurrentQueue<FakeTransport>> _created = new();

        public bool Supports(TransportKind transport) => transport == TransportKind.TcpServer;

        public IChannelTransport Create(ChannelConfig channel)
        {
            var transport = new FakeTransport(channel.Port);
            _created.GetOrAdd(channel.Id, _ => new()).Enqueue(transport);
            return transport;
        }

        public int CreatedCount(int channelId) => _created.TryGetValue(channelId, out var q) ? q.Count : 0;

        public int StoppedCount(int channelId) => _created.TryGetValue(channelId, out var q) ? q.Count(t => t.Stopped) : 0;

        public int LastPort(int channelId) => _created[channelId].Last().Port;

        public async Task WaitListeningAsync(int channelId, int count)
        {
            var limit = DateTime.UtcNow + WaitLimit;
            while (!(_created.TryGetValue(channelId, out var q) && q.Count(t => t.Listening) >= count))
            {
                if (DateTime.UtcNow > limit) throw new TimeoutException();
                await Task.Delay(10);
            }
        }
    }

    private sealed class FakeTransport(int port) : IChannelTransport
    {
        public int Port { get; } = port;
        public volatile bool Listening;
        public volatile bool Stopped;

        public async Task RunAsync(ITransportHandler handler, CancellationToken cancellationToken)
        {
            handler.OnListening(new IPEndPoint(IPAddress.Loopback, Port));
            Listening = true;
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            finally
            {
                Stopped = true;
            }
        }
    }
}
