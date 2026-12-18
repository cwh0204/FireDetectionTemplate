using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using FireDetectionTemplate.Services.Communication.Transport;
using FireDetectionTemplate.Tests.TestSupport;

namespace FireDetectionTemplate.Tests.Services.Communication;

/// <summary>
/// 이 PC 안(127.0.0.1)에서만 소켓을 열어 시험합니다. 실제 장비나 외부 네트워크는 쓰지 않습니다.
/// </summary>
public sealed class TcpServerTransportTests : IAsyncDisposable
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    private readonly CancellationTokenSource _cts = new();
    private readonly RecordingHandler _handler = new();
    private readonly ListLogger _logger = new();
    private Task? _run;

    private async Task<int> StartAsync(TimeSpan? idleTimeout = null, int maxSessions = TcpServerTransport.DefaultMaxSessions)
    {
        var transport = new TcpServerTransport(
            1, "시험 채널", IPAddress.Loopback, 0, idleTimeout ?? TimeSpan.FromMinutes(5), TimeProvider.System, _logger, maxSessions);
        _run = transport.RunAsync(_handler, _cts.Token);
        var endPoint = await _handler.Listening.Task.WaitAsync(WaitLimit);
        return ((IPEndPoint)endPoint).Port;
    }

    private static async Task<TcpClient> ConnectAsync(int port)
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        return client;
    }

    private static async Task WriteAsync(TcpClient client, string text)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(text);
        await client.GetStream().WriteAsync(bytes);
    }

    [Fact]
    public async Task 접속한_장비의_데이터를_받고_끊기면_수신기를_정리한다()
    {
        int port = await StartAsync();
        RecordingSession session;

        using (var client = await ConnectAsync(port))
        {
            await WriteAsync(client, "(abc");
            await WriteAsync(client, "def)");

            session = await _handler.NextSession.WaitAsync(WaitLimit);
            await session.WaitForTextAsync("(abcdef)");
        }

        await session.Disposed.Task.WaitAsync(WaitLimit);
        Assert.Contains(_logger.Entries, e => e.Message.Contains("장비가 연결을 닫음"));
    }

    [Fact]
    public async Task 여러_장비가_동시에_접속해도_연결마다_따로_받는다()
    {
        int port = await StartAsync();

        using var a = await ConnectAsync(port);
        await WriteAsync(a, "AAA");
        var first = await _handler.NextSession.WaitAsync(WaitLimit);
        await first.WaitForTextAsync("AAA");

        using var b = await ConnectAsync(port);
        await WriteAsync(b, "BBB");
        var second = await _handler.NextSession.WaitAsync(WaitLimit);
        await second.WaitForTextAsync("BBB");

        await WriteAsync(a, "A");
        await first.WaitForTextAsync("AAAA");
        Assert.Equal("BBB", second.Text);
    }

    [Fact]
    public async Task 아무것도_보내지_않는_연결은_수신_타임아웃_뒤_닫는다()
    {
        int port = await StartAsync(idleTimeout: TimeSpan.FromMilliseconds(400));

        using var client = await ConnectAsync(port);
        var session = await _handler.NextSession.WaitAsync(WaitLimit);

        await session.Disposed.Task.WaitAsync(WaitLimit);
        Assert.Contains(_logger.Entries, e => e.Message.Contains("수신 없음"));
    }

    [Fact]
    public async Task 수신_처리_오류가_나도_연결을_유지하고_다음_데이터를_받는다()
    {
        _handler.ThrowOnFirstData = true;
        int port = await StartAsync();

        using var client = await ConnectAsync(port);
        await WriteAsync(client, "first");
        var session = await _handler.NextSession.WaitAsync(WaitLimit);
        await session.FirstDataSeen.Task.WaitAsync(WaitLimit);

        await WriteAsync(client, "second");

        await session.WaitForTextAsync("second");
        Assert.False(session.Disposed.Task.IsCompleted);
    }

    [Fact]
    public async Task 세션의_Close를_부르면_그_연결만_닫는다()
    {
        int port = await StartAsync();

        using var a = await ConnectAsync(port);
        await WriteAsync(a, "a");
        var first = await _handler.NextSession.WaitAsync(WaitLimit);
        using var b = await ConnectAsync(port);
        await WriteAsync(b, "b");
        var second = await _handler.NextSession.WaitAsync(WaitLimit);

        first.Session.Close();

        await first.Disposed.Task.WaitAsync(WaitLimit);
        await WriteAsync(b, "c");
        await second.WaitForTextAsync("bc");
        Assert.False(second.Disposed.Task.IsCompleted);
    }

    [Fact]
    public async Task 동시_연결_상한을_넘으면_거부한다()
    {
        int port = await StartAsync(maxSessions: 1);

        using var a = await ConnectAsync(port);
        await _handler.NextSession.WaitAsync(WaitLimit);
        using var b = await ConnectAsync(port);

        // 거부된 연결은 서버가 닫으므로 읽기가 0바이트로 끝난다.
        var buffer = new byte[1];
        int read = await b.GetStream().ReadAsync(buffer).AsTask().WaitAsync(WaitLimit);

        Assert.Equal(0, read);
        Assert.Contains(_logger.Entries, e => e.Message.Contains("접속을 거부"));
    }

    [Fact]
    public async Task 중지하면_연결을_모두_닫고_취소로_끝난다()
    {
        int port = await StartAsync();
        using var client = await ConnectAsync(port);
        var session = await _handler.NextSession.WaitAsync(WaitLimit);

        _cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _run!.WaitAsync(WaitLimit));
        Assert.True(session.Disposed.Task.IsCompleted);
    }

    [Fact]
    public async Task 이미_쓰는_포트면_실패한다()
    {
        using var occupied = new TcpListener(IPAddress.Loopback, 0);
        occupied.Start();
        int port = ((IPEndPoint)occupied.LocalEndpoint).Port;

        var transport = new TcpServerTransport(1, "시험 채널", IPAddress.Loopback, port, TimeSpan.FromMinutes(1), TimeProvider.System, _logger);

        await Assert.ThrowsAsync<SocketException>(() => transport.RunAsync(_handler, _cts.Token));
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_run != null)
        {
            try
            {
                await _run.WaitAsync(WaitLimit);
            }
            catch (OperationCanceledException)
            {
            }
        }
        _cts.Dispose();
    }

    private sealed class RecordingHandler : ITransportHandler
    {
        private readonly System.Threading.Channels.Channel<RecordingSession> _sessions =
            System.Threading.Channels.Channel.CreateUnbounded<RecordingSession>();

        public TaskCompletionSource<EndPoint> Listening { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool ThrowOnFirstData { get; set; }

        /// <summary>연결이 생긴 순서대로 하나씩</summary>
        public Task<RecordingSession> NextSession => _sessions.Reader.ReadAsync().AsTask();

        public void OnListening(EndPoint localEndPoint) => Listening.TrySetResult(localEndPoint);

        public ISessionReceiver OpenSession(TransportSession session)
        {
            var recording = new RecordingSession(session, ThrowOnFirstData);
            _sessions.Writer.TryWrite(recording);
            return recording;
        }
    }

    private sealed class RecordingSession(TransportSession session, bool throwOnFirstData) : ISessionReceiver
    {
        private readonly ConcurrentQueue<byte> _received = new();
        private bool _thrown;

        public TransportSession Session { get; } = session;
        public TaskCompletionSource Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FirstDataSeen { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Text => Encoding.ASCII.GetString([.. _received]);

        public ValueTask OnReceivedAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            FirstDataSeen.TrySetResult();
            if (throwOnFirstData && !_thrown)
            {
                _thrown = true;
                throw new InvalidOperationException("수신 처리 오류 흉내");
            }

            foreach (byte b in data.Span) _received.Enqueue(b);
            return ValueTask.CompletedTask;
        }

        public async Task WaitForTextAsync(string expected)
        {
            var limit = DateTime.UtcNow + WaitLimit;
            while (Text != expected)
            {
                if (DateTime.UtcNow > limit) throw new TimeoutException($"받은 내용: '{Text}', 기대: '{expected}'");
                await Task.Delay(20);
            }
        }

        public void Dispose() => Disposed.TrySetResult();
    }
}
