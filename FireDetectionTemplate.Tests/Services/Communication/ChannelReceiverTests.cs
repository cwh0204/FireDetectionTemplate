using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Communication.Framing;
using FireDetectionTemplate.Services.Communication.Protocols;
using FireDetectionTemplate.Services.Communication.Protocols.Crp;
using FireDetectionTemplate.Services.Communication.Reception;
using FireDetectionTemplate.Services.Communication.Transport;
using FireDetectionTemplate.Tests.TestSupport;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Tests.Services.Communication;

/// <summary>
/// 연결 하나에서 받은 바이트가 프레임 추출 → 파싱 → 위치 매핑을 거쳐 큐에 들어가는지 확인합니다.
/// 전송 계층 없이 수신기에 바이트를 직접 넣습니다.
/// </summary>
public class ChannelReceiverTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    private readonly FixedTimeProvider _time = new(Now);
    private readonly ReceptionQueue _queue = new();
    private readonly ListLogger _logger = new();

    private ChannelReceiver CreateReceiver(IProtocolHandler? protocol = null, MonitoringConfig? config = null)
    {
        protocol ??= new CrpProtocolHandler();
        config ??= ConfigSamples.TwoLines();
        return new ChannelReceiver(
            config.Channels[0],
            protocol,
            new UnusedTransport(),
            protocol.CreateMapper(config),
            _queue,
            _time,
            _logger);
    }

    private static async Task SendAsync(ISessionReceiver session, string text)
        => await session.OnReceivedAsync(CrpFrames.Bytes(text), CancellationToken.None);

    private List<ReceivedBatch> Drain()
    {
        var list = new List<ReceivedBatch>();
        while (_queue.Reader.TryRead(out var batch)) list.Add(batch);
        return list;
    }

    [Fact]
    public async Task 나눠_도착한_프레임이_구역_위치로_바뀌어_큐에_들어간다()
    {
        var receiver = CreateReceiver();
        using var session = receiver.OpenSession(new FakeSession("10.0.0.2:4000").Transport);
        string frame = CrpFrames.Build("002", 16, 13);

        await SendAsync(session, frame[..100]);
        Assert.Empty(Drain());
        await SendAsync(session, frame[100..]);

        var batch = Assert.Single(Drain());
        Assert.Equal(1, batch.ChannelId);
        Assert.Equal("002", batch.SourceId);
        Assert.Equal(1, batch.ZoneId);
        Assert.Equal(Now, batch.ReceivedAt);
        Assert.Equal(208, batch.Readings.Count);
        Assert.Equal(new DetectorLocation(1, 17, 0), batch.Readings[0].Location);
        Assert.Equal("10.0.0.2:4000", batch.Raw.RemoteEndPoint);
    }

    [Fact]
    public async Task 연결된_장비의_번호와_IP를_알려_주고_끊기면_뺀다()
    {
        var receiver = CreateReceiver();
        var session = receiver.OpenSession(new FakeSession("10.0.0.2:4000").Transport);
        using var unregistered = receiver.OpenSession(new FakeSession("알 수 없음").Transport);
        Assert.Empty(receiver.GetConnectedDevices());

        await SendAsync(session, CrpFrames.Build("002", 16, 13));
        await SendAsync(unregistered, CrpFrames.Build("999", 16, 13));

        Assert.Equal(
            [new ConnectedDevice(1, "002", System.Net.IPAddress.Parse("10.0.0.2")), new ConnectedDevice(1, "999", null)],
            receiver.GetConnectedDevices().OrderBy(d => d.SourceId));

        session.Dispose();
        Assert.Equal("999", Assert.Single(receiver.GetConnectedDevices()).SourceId);
    }

    [Fact]
    public async Task 여러_보드의_프레임이_한_번에_와도_각각_처리된다()
    {
        var receiver = CreateReceiver();
        using var session = receiver.OpenSession(new FakeSession("a").Transport);

        await SendAsync(session, CrpFrames.Build("001", 16, 13) + CrpFrames.Build("101", 16, 13));

        Assert.Equal(["001", "101"], Drain().Select(b => b.SourceId));
    }

    [Fact]
    public async Task 깨진_프레임은_버리고_앞뒤_정상_프레임은_처리한다()
    {
        var receiver = CreateReceiver();
        using var session = receiver.OpenSession(new FakeSession("a").Transport);

        await SendAsync(session, CrpFrames.Build("001", 1, 1) + "(00101011,23)" + "garbage" + CrpFrames.Build("002", 1, 1));

        Assert.Equal(["001", "002"], Drain().Select(b => b.SourceId));
        Assert.Contains(_logger.At(LogLevel.Warning), m => m.Contains("규격에 맞지 않는"));
        Assert.Contains(_logger.At(LogLevel.Warning), m => m.Contains("7바이트를 버림"));
    }

    [Fact]
    public async Task 깨진_프레임_로그는_1분에_한_번만_남긴다()
    {
        var receiver = CreateReceiver();
        using var session = receiver.OpenSession(new FakeSession("a").Transport);

        for (int i = 0; i < 10; i++) await SendAsync(session, "(bad)");
        _time.Advance(TimeSpan.FromMinutes(1));
        await SendAsync(session, "(bad)");

        var logs = _logger.At(LogLevel.Warning).Where(m => m.Contains("규격에 맞지 않는")).ToList();
        Assert.Equal(2, logs.Count);
        Assert.Contains("9건 생략", logs[1]);
    }

    [Fact]
    public async Task 프레임_처리_중_예외가_나도_다음_프레임은_처리한다()
    {
        var receiver = CreateReceiver(new ThrowingOnceProtocol());
        using var session = receiver.OpenSession(new FakeSession("a").Transport);

        await SendAsync(session, CrpFrames.Build("001", 1, 1) + CrpFrames.Build("002", 1, 1));

        Assert.Equal(["002"], Drain().Select(b => b.SourceId));
        Assert.Contains(_logger.At(LogLevel.Error), m => m.Contains("프레임 처리 중 오류"));
    }

    [Fact]
    public async Task 등록되지_않은_보드는_큐에_넣지_않고_한_번만_로그를_남긴다()
    {
        var receiver = CreateReceiver();
        using var session = receiver.OpenSession(new FakeSession("a").Transport);

        for (int i = 0; i < 3; i++) await SendAsync(session, CrpFrames.Build("999", 1, 1));

        Assert.Empty(Drain());
        Assert.Single(_logger.At(LogLevel.Warning), m => m.Contains("등록되지 않은 장비 999"));
    }

    [Fact]
    public async Task 구역_범위_밖_칸은_버리고_보드마다_한_번만_로그를_남긴다()
    {
        var receiver = CreateReceiver();
        using var session = receiver.OpenSession(new FakeSession("a").Transport);

        // 1라인은 13단인데 16단을 보냄
        for (int i = 0; i < 3; i++) await SendAsync(session, CrpFrames.Build("001", 16, 16));

        var batches = Drain();
        Assert.Equal(3, batches.Count);
        Assert.All(batches, b => Assert.Equal(16 * 13, b.Readings.Count));
        Assert.Single(_logger.At(LogLevel.Warning), m => m.Contains("범위 밖"));
    }

    [Fact]
    public async Task 설정이_바뀌면_새_보드_배치를_쓰고_같은_문제도_다시_알린다()
    {
        var receiver = CreateReceiver();
        using var session = receiver.OpenSession(new FakeSession("a").Transport);
        await SendAsync(session, CrpFrames.Build("999", 1, 1));

        var changed = ConfigSamples.TwoLines() with { Zones = [ConfigSamples.Zone(5, "새 구역", 16, 16, 1, "999")] };
        receiver.Update(changed.Channels[0], new CrpProtocolHandler().CreateMapper(changed));
        await SendAsync(session, CrpFrames.Build("999", 1, 1));
        await SendAsync(session, CrpFrames.Build("001", 1, 1));

        Assert.Equal([5], Drain().Select(b => b.ZoneId));
        Assert.Single(_logger.At(LogLevel.Warning), m => m.Contains("등록되지 않은 장비 999"));
        Assert.Single(_logger.At(LogLevel.Warning), m => m.Contains("등록되지 않은 장비 001"));
    }

    [Fact]
    public async Task 같은_보드가_새_연결로_들어오면_이전_연결을_닫는다()
    {
        var receiver = CreateReceiver();
        var oldSession = new FakeSession("10.0.0.2:4000");
        var newSession = new FakeSession("10.0.0.2:4001");
        using var oldReceiver = receiver.OpenSession(oldSession.Transport);
        using var newReceiver = receiver.OpenSession(newSession.Transport);

        await SendAsync(oldReceiver, CrpFrames.Build("001", 1, 1));
        await SendAsync(newReceiver, CrpFrames.Build("001", 1, 1));

        Assert.True(oldSession.Closed);
        Assert.False(newSession.Closed);
        Assert.Equal(2, Drain().Count);
    }

    [Fact]
    public async Task 이전_연결이_이미_끊겼으면_닫지_않는다()
    {
        var receiver = CreateReceiver();
        var oldSession = new FakeSession("old");
        var newSession = new FakeSession("new");

        var oldReceiver = receiver.OpenSession(oldSession.Transport);
        await SendAsync(oldReceiver, CrpFrames.Build("001", 1, 1));
        oldReceiver.Dispose();

        using var newReceiver = receiver.OpenSession(newSession.Transport);
        await SendAsync(newReceiver, CrpFrames.Build("001", 1, 1));

        Assert.False(oldSession.Closed);
        Assert.DoesNotContain(_logger.At(LogLevel.Information), m => m.Contains("이전 연결"));
    }

    [Fact]
    public async Task 한_연결에서_여러_보드가_와도_서로_닫지_않는다()
    {
        var receiver = CreateReceiver();
        var session = new FakeSession("gateway");
        using var sessionReceiver = receiver.OpenSession(session.Transport);

        await SendAsync(sessionReceiver, CrpFrames.Build("001", 1, 1) + CrpFrames.Build("002", 1, 1) + CrpFrames.Build("001", 1, 1));

        Assert.False(session.Closed);
        Assert.Equal(3, Drain().Count);
    }

    [Fact]
    public async Task 채널이_실패하면_다시_시도하고_오류는_처음_한_번만_남긴다()
    {
        var transport = new FailingTransport(failures: 3);
        var protocol = new CrpProtocolHandler();
        var config = ConfigSamples.TwoLines();
        var receiver = new ChannelReceiver(
            config.Channels[0], protocol, transport, protocol.CreateMapper(config), _queue,
            TimeProvider.System, _logger, retryDelay: TimeSpan.FromMilliseconds(10));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var listening = new TaskCompletionSource();
        receiver.Listening += (_, _) => listening.TrySetResult();

        var run = receiver.RunAsync(cts.Token);
        await listening.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        await run;

        Assert.Equal(4, transport.Attempts);
        Assert.Single(_logger.At(LogLevel.Error));
        Assert.Contains(_logger.At(LogLevel.Information), m => m.Contains("수신 다시 시작"));
    }

    private sealed class FakeSession
    {
        public FakeSession(string remote)
        {
            Transport = new TransportSession(1, remote, () => Closed = true);
        }

        public TransportSession Transport { get; }
        public bool Closed { get; private set; }
    }

    private sealed class UnusedTransport : IChannelTransport
    {
        public Task RunAsync(ITransportHandler handler, CancellationToken cancellationToken)
            => throw new InvalidOperationException("이 테스트에서는 쓰지 않습니다.");
    }

    /// <summary>처음 몇 번은 포트를 못 연 것처럼 실패하고, 그다음에는 취소될 때까지 수신한다.</summary>
    private sealed class FailingTransport(int failures) : IChannelTransport
    {
        public int Attempts { get; private set; }

        public async Task RunAsync(ITransportHandler handler, CancellationToken cancellationToken)
        {
            Attempts++;
            if (Attempts <= failures) throw new System.Net.Sockets.SocketException(10048); // 포트 사용 중

            handler.OnListening(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 5000));
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
    }

    /// <summary>첫 프레임을 파싱할 때 예외를 던지는 프로토콜</summary>
    private sealed class ThrowingOnceProtocol : IProtocolHandler
    {
        private readonly CrpProtocolHandler _inner = new();

        public ThrowingOnceProtocol()
        {
            Parser = new ThrowingOnceParser(_inner.Parser);
        }

        public ProtocolKind Protocol => ProtocolKind.Crp;
        public IFrameParser Parser { get; }
        public IFrameExtractor CreateExtractor() => _inner.CreateExtractor();
        public ILocationMapper CreateMapper(MonitoringConfig config) => _inner.CreateMapper(config);

        private sealed class ThrowingOnceParser(IFrameParser inner) : IFrameParser
        {
            private bool _thrown;

            public FrameParseResult Parse(RawFrame frame)
            {
                if (!_thrown)
                {
                    _thrown = true;
                    throw new InvalidOperationException("파서 오류 흉내");
                }
                return inner.Parse(frame);
            }
        }
    }
}
