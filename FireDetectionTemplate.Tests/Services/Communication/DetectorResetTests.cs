using System.Net;
using System.Text;
using CrpSimulator;
using FireDetectionTemplate.Models.Alarms;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Alarms;
using FireDetectionTemplate.Services.Communication.Commands;
using FireDetectionTemplate.Services.Communication.Protocols.Crp;
using FireDetectionTemplate.Services.Communication.Reception;
using FireDetectionTemplate.Services.Communication.Transport;
using FireDetectionTemplate.Services.Configuration;
using FireDetectionTemplate.Tests.TestSupport;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Tests.Services.Communication;

/// <summary>
/// 감지기 리셋 명령을 만들고, 맡은 보드의 연결로만 보내고, 응답과 짝을 맞추는지 봅니다.
/// </summary>
public class DetectorResetTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ShortTimeout = TimeSpan.FromMilliseconds(100);

    private readonly ListLogger _logger = new();
    private readonly ReceptionQueue _queue = new();

    // ------------------------------------------------------------------ 명령 만들기

    [Theory]
    [InlineData(1, 1, 0, "001", "[001RSR0100]")]
    [InlineData(1, 16, 12, "001", "[001RSR1612]")]
    [InlineData(1, 17, 3, "002", "[002RSR0103]")] // 두 번째 보드의 1연
    [InlineData(1, 70, 12, "005", "[005RSR0612]")]
    [InlineData(2, 5, 9, "101", "[101RSR0509]")]
    public void 구역_위치를_보드_기준_연으로_바꿔_명령을_만든다(int zone, int bay, int level, string board, string expected)
    {
        var command = CrpCommands.ResetDetector(ConfigSamples.TwoLines(), new DetectorLocation(zone, bay, level))!;

        Assert.Equal((1, board, expected), (command.ChannelId, command.SourceId, Encoding.ASCII.GetString(command.Payload)));
        Assert.Equal(expected[1..^1], command.ExpectedResponse);
    }

    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(1, 71, 0)]
    [InlineData(1, 1, -1)]
    [InlineData(1, 1, 13)]
    [InlineData(9, 1, 0)]
    public void 구역_밖이면_명령을_만들지_않는다(int zone, int bay, int level)
        => Assert.Null(CrpCommands.ResetDetector(ConfigSamples.TwoLines(), new DetectorLocation(zone, bay, level)));

    // ------------------------------------------------------------------ 보내기와 응답

    private ChannelReceiver CreateReceiver(IChannelTransport? transport = null)
    {
        var config = ConfigSamples.TwoLines();
        var protocol = new CrpProtocolHandler();
        return new ChannelReceiver(config.Channels[0], protocol, transport ?? new UnusedTransport(), protocol.CreateMapper(config),
            _queue, TimeProvider.System, _logger);
    }

    private static DeviceCommand Reset(int bay, int level)
        => CrpCommands.ResetDetector(ConfigSamples.TwoLines(), new DetectorLocation(1, bay, level))!;

    private static async Task ReceiveAsync(ISessionReceiver session, string text)
        => await session.OnReceivedAsync(CrpFrames.Bytes(text), CancellationToken.None);

    [Fact]
    public async Task 맡은_보드의_연결로만_보내고_나눠_온_응답도_알아본다()
    {
        var receiver = CreateReceiver();
        var first = new FakeSession();
        var second = new FakeSession();
        using var a = receiver.OpenSession(first.Transport);
        using var b = receiver.OpenSession(second.Transport);
        await ReceiveAsync(a, CrpFrames.Build("001", 1, 1));
        await ReceiveAsync(b, CrpFrames.Build("002", 1, 1));

        var sending = receiver.SendCommandAsync(Reset(17, 3), WaitLimit, CancellationToken.None);
        await ReceiveAsync(b, CrpFrames.Build("002", 1, 1) + "(002RSR");
        Assert.False(sending.IsCompleted);
        await ReceiveAsync(b, "0103)\r");

        Assert.Equal(DeviceCommandOutcome.Acknowledged, await sending.WaitAsync(WaitLimit));
        Assert.Empty(first.Sent);
        Assert.Equal(["[002RSR0103]"], second.Sent);
        Assert.Empty(_logger.At(LogLevel.Warning));
    }

    [Fact]
    public async Task 보드가_연결되어_있지_않으면_아무_곳에도_보내지_않는다()
    {
        var receiver = CreateReceiver();
        var other = new FakeSession();
        using var session = receiver.OpenSession(other.Transport);
        await ReceiveAsync(session, CrpFrames.Build("001", 1, 1));

        Assert.Equal(DeviceCommandOutcome.NotConnected, await receiver.SendCommandAsync(Reset(17, 3), WaitLimit, CancellationToken.None));
        Assert.Empty(other.Sent);
    }

    [Fact]
    public async Task 다른_감지기의_응답은_받은_것으로_보지_않는다()
    {
        var receiver = CreateReceiver();
        using var session = receiver.OpenSession(new FakeSession().Transport);
        await ReceiveAsync(session, CrpFrames.Build("001", 1, 1));

        var sending = receiver.SendCommandAsync(Reset(1, 3), ShortTimeout, CancellationToken.None);
        await ReceiveAsync(session, "(001RSR0104)");

        Assert.Equal(DeviceCommandOutcome.NoResponse, await sending.WaitAsync(WaitLimit));
    }

    [Fact]
    public async Task 응답을_기다리는_중_연결이_끊기면_실패로_끝난다()
    {
        var receiver = CreateReceiver();
        var session = receiver.OpenSession(new FakeSession().Transport);
        await ReceiveAsync(session, CrpFrames.Build("001", 1, 1));

        var sending = receiver.SendCommandAsync(Reset(1, 3), WaitLimit * 6, CancellationToken.None);
        session.Dispose();

        Assert.Equal(DeviceCommandOutcome.Failed, await sending.WaitAsync(WaitLimit));
    }

    [Fact]
    public async Task 전송_중_오류가_나도_수신은_계속된다()
    {
        var receiver = CreateReceiver();
        using var session = receiver.OpenSession(new FakeSession { Error = new IOException("끊김 흉내") }.Transport);
        await ReceiveAsync(session, CrpFrames.Build("001", 1, 1));

        Assert.Equal(DeviceCommandOutcome.Failed, await receiver.SendCommandAsync(Reset(1, 3), WaitLimit, CancellationToken.None));

        await ReceiveAsync(session, CrpFrames.Build("001", 1, 1));
        Assert.True(_queue.Reader.TryRead(out _));
        Assert.True(_queue.Reader.TryRead(out _));
    }

    /// <summary>이 PC 안(127.0.0.1)에서 실제 TCP 서버와 가짜 보드로 전체 경로를 확인합니다.</summary>
    [Fact]
    public async Task 실제_소켓에서_가짜_보드가_명령을_받고_응답한다()
    {
        var transport = new TcpServerTransport(1, "시험", IPAddress.Loopback, 0, TimeSpan.FromMinutes(1), TimeProvider.System, _logger);
        var receiver = CreateReceiver(transport);
        var listening = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        receiver.Listening += (_, endPoint) => listening.TrySetResult(((IPEndPoint)endPoint).Port);

        using var cts = new CancellationTokenSource();
        var run = receiver.RunAsync(cts.Token);
        int port = await listening.Task.WaitAsync(WaitLimit);

        var board = new FakeCrpBoard(new SimBoard("002", 1, 1, 17, 16, 13), "127.0.0.1", port, TimeSpan.FromMilliseconds(50), fragmented: true, seed: 1);
        board.SetPoint(3, code: 1, temperature: null);
        var boardRun = board.RunAsync(cts.Token);
        try
        {
            await _queue.Reader.ReadAsync(cts.Token).AsTask().WaitAsync(WaitLimit); // 앱이 보드 번호를 알게 됨

            Assert.Equal(DeviceCommandOutcome.Acknowledged, await receiver.SendCommandAsync(Reset(17, 3), WaitLimit, cts.Token));
            Assert.Equal(0, board.OverrideCount);
        }
        finally
        {
            cts.Cancel();
            await Task.WhenAll(run, boardRun).WaitAsync(WaitLimit);
        }
    }

    // ------------------------------------------------------------------ 기록

    [Theory]
    [InlineData(DeviceCommandOutcome.Acknowledged, "[감지기 리셋] 1라인, 17연 3단, CRP 002, 명령 받음")]
    [InlineData(DeviceCommandOutcome.NoResponse, "[감지기 리셋] 1라인, 17연 3단, CRP 002, 응답 없음")]
    [InlineData(DeviceCommandOutcome.NotConnected, "[감지기 리셋] 1라인, 17연 3단, CRP 002, 연결 안 됨 (보내지 않음)")]
    public async Task 결과를_이벤트로_남긴다(DeviceCommandOutcome outcome, string expected)
    {
        var store = new FakeStore();
        var service = CreateService(new FakeSender(() => outcome), store);

        Assert.Equal(outcome, await service.ResetAsync(new DetectorLocation(1, 17, 3)));

        var action = Assert.Single(store.Actions);
        Assert.Equal((OperatorActionKind.DetectorReset, expected, Now), (action.Kind, action.Message, action.Time));
        Assert.Equal(new DetectorLocation(1, 17, 3), action.Location);
    }

    [Fact]
    public async Task 예외가_나거나_명령을_만들_수_없으면_실패로_기록한다()
    {
        var store = new FakeStore();
        var service = CreateService(new FakeSender(() => throw new InvalidOperationException("오류 흉내")), store);

        Assert.Equal(DeviceCommandOutcome.Failed, await service.ResetAsync(new DetectorLocation(1, 17, 3)));
        Assert.Equal(DeviceCommandOutcome.Failed, await service.ResetAsync(new DetectorLocation(9, 1, 0)));

        Assert.All(store.Actions, a => Assert.EndsWith("전송 실패", a.Message));
        Assert.Equal(2, store.Actions.Count);
    }

    private DetectorResetService CreateService(IDeviceCommandSender sender, IAlarmStore store)
        => new(new FakeConfigService(), [new CrpProtocolHandler()], sender, store, new FixedTimeProvider(Now), new Logger<DetectorResetService>(_logger));

    private sealed class FakeSession
    {
        public FakeSession()
        {
            Transport = new TransportSession(1, "10.0.0.2:4000", () => { }, (data, _) =>
            {
                if (Error != null) throw Error;
                Sent.Add(Encoding.ASCII.GetString(data.Span));
                return Task.CompletedTask;
            });
        }

        public TransportSession Transport { get; }
        public List<string> Sent { get; } = [];
        public Exception? Error { get; init; }
    }

    private sealed class UnusedTransport : IChannelTransport
    {
        public Task RunAsync(ITransportHandler handler, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeSender(Func<DeviceCommandOutcome> outcome) : IDeviceCommandSender
    {
        public Task<DeviceCommandOutcome> SendAsync(DeviceCommand command, TimeSpan timeout, CancellationToken cancellationToken = default)
            => Task.FromResult(outcome());
    }

    private sealed class FakeStore : IAlarmStore
    {
        public List<OperatorAction> Actions { get; } = [];
        public IReadOnlyList<FireAlarmEntry> LoadPendingFires() => [];
        public void SavePendingFires(IReadOnlyList<FireAlarmEntry> pending) { }
        public void RecordOperatorAction(OperatorAction action) => Actions.Add(action);
    }

    private sealed class FakeConfigService : IMonitoringConfigService
    {
        public MonitoringConfig Current { get; } = ConfigSamples.TwoLines();
        public event EventHandler<MonitoringConfigChangedEventArgs>? ConfigChanged { add { } remove { } }
        public void Load() { }
        public Task<MonitoringConfig> SaveAsync(MonitoringConfig config) => throw new NotSupportedException();
    }
}
