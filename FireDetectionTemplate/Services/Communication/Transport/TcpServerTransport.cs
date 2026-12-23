using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Services.Communication.Transport;

/// <summary>
/// 포트를 열고 장비 접속을 받는 TCP 서버입니다. 접속한 연결마다 따로 수신합니다.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>연결 하나의 오류가 다른 연결이나 접속 대기를 멈추지 않습니다.</item>
/// <item>TCP keepalive를 켜서 응답 없이 사라진 상대를 운영체제가 감지하게 합니다.</item>
/// <item>그와 별도로 <c>idleTimeout</c> 동안 아무것도 받지 못한 연결은 닫습니다. 장비가 다시 접속하면 이어서 받습니다.</item>
/// <item>동시 연결 수에 상한을 둡니다 (잘못된 접속이 몰려 자원이 고갈되지 않게).</item>
/// </list>
/// </remarks>
public sealed class TcpServerTransport : IChannelTransport
{
    public const int DefaultMaxSessions = 256;
    private const int ReceiveBufferSize = 8 * 1024;
    private const int ListenBacklog = 64;

    // keepalive: 10초 동안 아무것도 오가지 않으면 3초 간격으로 3번 확인한다.
    private const int KeepAliveTimeSeconds = 10;
    private const int KeepAliveIntervalSeconds = 3;
    private const int KeepAliveRetryCount = 3;

    private readonly int _channelId;
    private readonly string _channelName;
    private readonly IPAddress _bindAddress;
    private readonly int _port;
    private readonly TimeSpan _idleTimeout;
    private readonly int _maxSessions;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private int _activeSessions;

    /// <param name="port">0이면 운영체제가 빈 포트를 고릅니다 (테스트용). 실제 포트는 <see cref="ITransportHandler.OnListening"/>으로 알립니다.</param>
    /// <param name="idleTimeout">이 시간 동안 받은 것이 없으면 연결을 닫습니다.</param>
    public TcpServerTransport(
        int channelId,
        string channelName,
        IPAddress bindAddress,
        int port,
        TimeSpan idleTimeout,
        TimeProvider timeProvider,
        ILogger logger,
        int maxSessions = DefaultMaxSessions)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(idleTimeout, TimeSpan.Zero);

        _channelId = channelId;
        _channelName = channelName;
        _bindAddress = bindAddress;
        _port = port;
        _idleTimeout = idleTimeout;
        _maxSessions = maxSessions;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public int ActiveSessionCount => Volatile.Read(ref _activeSessions);

    public async Task RunAsync(ITransportHandler handler, CancellationToken cancellationToken)
    {
        var listener = new TcpListener(_bindAddress, _port);
        // 다른 프로그램이 같은 포트를 가로채 열지 못하게 한다 (Windows).
        listener.ExclusiveAddressUse = true;
        listener.Start(ListenBacklog); // 포트가 이미 쓰이면 SocketException → 호출한 쪽이 다시 시도

        // 이 실행이 끝나면(취소·오류) 모든 연결도 함께 닫는다.
        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var sessions = new ConcurrentDictionary<int, Task>();
        int sessionSeq = 0;

        try
        {
            handler.OnListening(listener.LocalEndpoint);

            while (true)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync(runCts.Token).ConfigureAwait(false);
                }
                catch (SocketException ex) when (!runCts.IsCancellationRequested)
                {
                    // 접속 도중 상대가 끊은 경우 등. 대기는 계속한다.
                    _logger.LogDebug("[{Channel}] 접속 수락 실패: {Message}", _channelName, ex.Message);
                    await Task.Delay(TimeSpan.FromMilliseconds(100), _timeProvider, runCts.Token).ConfigureAwait(false);
                    continue;
                }

                if (Interlocked.Increment(ref _activeSessions) > _maxSessions)
                {
                    Interlocked.Decrement(ref _activeSessions);
                    _logger.LogWarning("[{Channel}] 동시 연결이 {Max}개를 넘어 {Remote} 접속을 거부합니다",
                        _channelName, _maxSessions, client.Client.RemoteEndPoint);
                    client.Dispose();
                    continue;
                }

                int id = Interlocked.Increment(ref sessionSeq);
                sessions[id] = Task.Run(async () =>
                {
                    try
                    {
                        await HandleClientAsync(client, handler, runCts.Token).ConfigureAwait(false);
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _activeSessions);
                        sessions.TryRemove(id, out _);
                    }
                }, CancellationToken.None);
            }
        }
        finally
        {
            runCts.Cancel();
            listener.Stop();

            try
            {
                await Task.WhenAll(sessions.Values).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[{Channel}] 연결 정리 중 오류", _channelName);
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, ITransportHandler handler, CancellationToken runToken)
    {
        string remote = client.Client.RemoteEndPoint?.ToString() ?? "알 수 없음";
        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(runToken);
        var state = new SessionState(_timeProvider.GetTimestamp());

        using (client)
        {
            ConfigureKeepAlive(client.Client, remote);

            var session = new TransportSession(_channelId, remote, () => TryCancel(sessionCts),
                (data, token) => client.GetStream().WriteAsync(data, token).AsTask());

            ISessionReceiver receiver;
            try
            {
                receiver = handler.OpenSession(session);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "[{Channel}] {Remote} 연결 준비 실패, 연결을 닫습니다", _channelName, remote);
                return;
            }

            _logger.LogInformation("[{Channel}] 장비 접속: {Remote} (연결 {Count}개)", _channelName, remote, ActiveSessionCount);

            // 무응답 연결 감시: 수신 타임아웃의 1/4 간격으로 마지막 수신 시각을 확인한다.
            TimeSpan checkPeriod = _idleTimeout / 4;
            using var idleTimer = _timeProvider.CreateTimer(_ =>
            {
                if (_timeProvider.GetElapsedTime(Volatile.Read(ref state.LastReceivedTimestamp)) >= _idleTimeout)
                {
                    state.IdleExpired = true;
                    TryCancel(sessionCts);
                }
            }, null, checkPeriod, checkPeriod);

            string reason = "알 수 없음";
            try
            {
                NetworkStream stream = client.GetStream();
                var buffer = new byte[ReceiveBufferSize];

                while (true)
                {
                    int read = await stream.ReadAsync(buffer, sessionCts.Token).ConfigureAwait(false);
                    if (read == 0)
                    {
                        reason = "장비가 연결을 닫음";
                        break;
                    }

                    Volatile.Write(ref state.LastReceivedTimestamp, _timeProvider.GetTimestamp());

                    try
                    {
                        await receiver.OnReceivedAsync(buffer.AsMemory(0, read), sessionCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (sessionCts.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        // 수신 처리 쪽 오류로 연결을 끊지 않는다 (다음 데이터는 계속 받음).
                        _logger.LogError(ex, "[{Channel}] {Remote} 수신 데이터 처리 중 오류 (연결 유지)", _channelName, remote);
                    }
                }
            }
            catch (OperationCanceledException) when (sessionCts.IsCancellationRequested)
            {
                reason = runToken.IsCancellationRequested ? "수신 중지"
                    : state.IdleExpired ? $"{_idleTimeout.TotalSeconds:0.#}초 동안 수신 없음"
                    : "이전 연결 정리";
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                reason = $"연결 끊김 ({(ex.InnerException ?? ex).Message})";
            }
            finally
            {
                try
                {
                    receiver.Dispose();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "[{Channel}] {Remote} 연결 정리 중 오류", _channelName, remote);
                }
            }

            _logger.LogInformation("[{Channel}] 장비 연결 종료: {Remote} - {Reason}", _channelName, remote, reason);
        }
    }

    private void ConfigureKeepAlive(Socket socket, string remote)
    {
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, KeepAliveTimeSeconds);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, KeepAliveIntervalSeconds);
            socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, KeepAliveRetryCount);
        }
        catch (Exception ex) when (ex is SocketException or PlatformNotSupportedException)
        {
            // 세부 keepalive 값을 지원하지 않는 OS. 수신 타임아웃으로 정리되므로 계속 진행한다.
            _logger.LogDebug("[{Channel}] {Remote} keepalive 설정 실패: {Message}", _channelName, remote, ex.Message);
        }
    }

    private static void TryCancel(CancellationTokenSource cts)
    {
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 이미 끝난 연결
        }
    }

    private sealed class SessionState(long lastReceivedTimestamp)
    {
        public long LastReceivedTimestamp = lastReceivedTimestamp;
        public volatile bool IdleExpired;
    }
}
