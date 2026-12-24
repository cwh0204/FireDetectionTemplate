using System.Collections.Concurrent;
using System.Net;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Communication.Commands;
using FireDetectionTemplate.Services.Communication.Framing;
using FireDetectionTemplate.Services.Communication.Protocols;
using FireDetectionTemplate.Services.Communication.Transport;
using FireDetectionTemplate.Services.Diagnostics;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Services.Communication.Reception;

/// <summary>
/// 통신 채널 하나의 수신 처리입니다: 전송 → 프레임 추출 → 파싱 → 위치 매핑 → 큐.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>프레임 하나의 처리 오류는 그 프레임만 버리고 다음 프레임을 계속 처리합니다.</item>
/// <item>채널이 실패하면(포트 사용 중 등) 잠시 뒤 다시 엽니다. 같은 오류는 처음 한 번만 Error로 남깁니다.</item>
/// <item>같은 장비 ID가 새 연결로 들어오면 이전 연결을 닫습니다 (장비 재부팅 후 남은 연결 정리).</item>
/// <item>등록되지 않은 장비, 구역 범위 밖 칸은 장비마다 한 번만 로그를 남깁니다 (설정이 바뀌면 다시 남김).</item>
/// </list>
/// </remarks>
public sealed class ChannelReceiver : ITransportHandler
{
    public static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LogInterval = TimeSpan.FromMinutes(1);

    private readonly IProtocolHandler _protocol;
    private readonly IChannelTransport _transport;
    private readonly IReceptionQueue _queue;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly TimeSpan _retryDelay;

    private readonly ConcurrentDictionary<string, Session> _sessionBySource = new();
    private readonly ConcurrentDictionary<(string SourceId, string Issue), byte> _reportedIssues = new();
    private readonly LogThrottle _processingErrorThrottle;

    private volatile ChannelConfig _channel;
    private volatile ILocationMapper _mapper;
    private bool _lastRunFailed;

    public ChannelReceiver(
        ChannelConfig channel,
        IProtocolHandler protocol,
        IChannelTransport transport,
        ILocationMapper mapper,
        IReceptionQueue queue,
        TimeProvider timeProvider,
        ILogger logger,
        TimeSpan? retryDelay = null)
    {
        _channel = channel;
        _protocol = protocol;
        _transport = transport;
        _mapper = mapper;
        _queue = queue;
        _timeProvider = timeProvider;
        _logger = logger;
        _retryDelay = retryDelay ?? DefaultRetryDelay;
        _processingErrorThrottle = new LogThrottle(timeProvider, LogInterval);
    }

    public ChannelConfig Channel => _channel;

    private string Name => _channel.Name;

    /// <summary>
    /// 연결을 끊지 않고 바꿀 수 있는 설정(채널 이름, 구역·보드 배치)을 반영합니다.
    /// </summary>
    public void Update(ChannelConfig channel, ILocationMapper mapper)
    {
        _channel = channel;
        _mapper = mapper;
        _reportedIssues.Clear();
    }

    /// <summary>취소될 때까지 수신합니다. 채널이 실패하면 잠시 뒤 다시 엽니다.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await _transport.RunAsync(this, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                if (!_lastRunFailed)
                {
                    _logger.LogError(ex, "[{Channel}] 수신을 시작하지 못했거나 중단됐습니다. {Delay}초마다 다시 시도합니다",
                        Name, _retryDelay.TotalSeconds);
                }
                else
                {
                    _logger.LogDebug("[{Channel}] 다시 시도 실패: {Message}", Name, ex.Message);
                }
                _lastRunFailed = true;
            }

            try
            {
                await Task.Delay(_retryDelay, _timeProvider, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        _logger.LogInformation("[{Channel}] 수신 중지", Name);
    }

    void ITransportHandler.OnListening(EndPoint localEndPoint)
    {
        if (_lastRunFailed)
        {
            _logger.LogInformation("[{Channel}] 수신 다시 시작 ({EndPoint})", Name, localEndPoint);
        }
        else
        {
            _logger.LogInformation("[{Channel}] 수신 시작 ({EndPoint})", Name, localEndPoint);
        }
        _lastRunFailed = false;
        Listening?.Invoke(this, localEndPoint);
    }

    /// <summary>수신 대기를 시작하면 발생합니다 (테스트·진단용).</summary>
    public event EventHandler<EndPoint>? Listening;

    ISessionReceiver ITransportHandler.OpenSession(TransportSession session) => OpenSession(session);

    /// <summary>새 연결의 수신기를 만듭니다.</summary>
    public ISessionReceiver OpenSession(TransportSession session)
        => new Session(this, session, _protocol.CreateExtractor(), _timeProvider);

    /// <summary>
    /// 연결된 장비에 명령을 보내고 응답을 기다립니다. 그 장비의 연결이 없으면 보내지 않습니다.
    /// </summary>
    public async Task<DeviceCommandOutcome> SendCommandAsync(DeviceCommand command, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (!_sessionBySource.TryGetValue(command.SourceId, out var session) || session.IsClosed)
            return DeviceCommandOutcome.NotConnected;

        // 응답이 전송 완료보다 먼저 처리될 수 있으므로 보내기 전에 기다릴 준비를 한다.
        var pending = new PendingCommand(command.ExpectedResponse);
        session.AddPending(pending);
        using var limit = new CancellationTokenSource(timeout, _timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, cancellationToken);
        try
        {
            await session.Transport.SendAsync(command.Payload, linked.Token).ConfigureAwait(false);
            _logger.LogInformation("[{Channel}] 장비 {Source}({Remote})에 명령 전송: {Command}",
                Name, command.SourceId, session.Transport.RemoteEndPoint, System.Text.Encoding.ASCII.GetString(command.Payload));

            bool answered = await pending.Completion.Task.WaitAsync(linked.Token).ConfigureAwait(false);
            return answered ? DeviceCommandOutcome.Acknowledged : DeviceCommandOutcome.Failed;
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("[{Channel}] 장비 {Source}: {Seconds}초 안에 명령 응답이 없음", Name, command.SourceId, timeout.TotalSeconds);
            return DeviceCommandOutcome.NoResponse;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "[{Channel}] 장비 {Source}: 명령 전송 실패", Name, command.SourceId);
            return DeviceCommandOutcome.Failed;
        }
        finally
        {
            session.RemovePending(pending);
        }
    }

    /// <summary>지금 연결되어 데이터를 보낸 적이 있는 장비</summary>
    public IReadOnlyList<ConnectedDevice> GetConnectedDevices()
        => _sessionBySource
            .Where(s => !s.Value.IsClosed)
            .Select(s => new ConnectedDevice(_channel.Id, s.Key,
                IPEndPoint.TryParse(s.Value.Transport.RemoteEndPoint, out var remote) ? remote.Address.MapToIPv4() : null))
            .ToList();

    private async ValueTask ProcessFrameAsync(Session session, byte[] bytes, CancellationToken cancellationToken)
    {
        var raw = new RawFrame(_channel.Id, session.Transport.RemoteEndPoint, _timeProvider.GetUtcNow(), bytes);

        if (_logger.IsEnabled(LogLevel.Trace))
        {
            _logger.LogTrace("[{Channel}] 수신 {Remote}: {Frame}", Name, raw.RemoteEndPoint, raw.ToDisplayText(int.MaxValue));
        }

        FrameParseResult result = _protocol.Parser.Parse(raw);

        switch (result.Status)
        {
            case FrameParseStatus.Ignored:
                // 명령을 보내고 기다리는 중이면 예상과 다른 응답도 확인할 수 있게 Information으로 남긴다.
                bool awaited = result.CommandResponse is { } response && session.CompletePending(response);
                _logger.Log(awaited ? LogLevel.Information : LogLevel.Debug,
                    "[{Channel}] {Remote} {Reason}: {Frame}", Name, raw.RemoteEndPoint, result.Reason, raw.ToDisplayText());
                return;

            case FrameParseStatus.Invalid:
                if (session.InvalidFrameThrottle.ShouldLog(out int suppressed))
                {
                    _logger.LogWarning("[{Channel}] {Remote} 규격에 맞지 않는 프레임을 버립니다: {Reason} | {Frame}{Suppressed}",
                        Name, raw.RemoteEndPoint, result.Reason, raw.ToDisplayText(), SuppressedText(suppressed));
                }
                return;
        }

        DeviceMessage message = result.Message!;
        ClaimSource(session, message.SourceId);

        if (message.SkippedPoints > 0 && session.SkippedPointThrottle.ShouldLog(out int skippedSuppressed))
        {
            _logger.LogWarning("[{Channel}] 장비 {Source}: 값이 깨진 감지기 {Count}칸을 건너뜀{Suppressed}",
                Name, message.SourceId, message.SkippedPoints, SuppressedText(skippedSuppressed));
        }

        MapResult mapped = _mapper.Map(_channel.Id, message);

        if (!mapped.IsKnownSource)
        {
            if (FirstReport(message.SourceId, "unknown"))
            {
                _logger.LogWarning("[{Channel}] 구역에 등록되지 않은 장비 {Source}({Remote})의 데이터를 버립니다. 설정 화면의 CRP 배치를 확인하세요",
                    Name, message.SourceId, raw.RemoteEndPoint);
            }
            return;
        }

        if (mapped.OutsideCount > 0 && FirstReport(message.SourceId, "outside"))
        {
            _logger.LogWarning("[{Channel}] 장비 {Source}: 보낸 {Bays}연×{Levels}단 중 {Count}칸이 구역 {ZoneId} 범위 밖이라 버립니다. 구역의 연·단 설정을 확인하세요",
                Name, message.SourceId, message.ReportedBays, message.ReportedLevels, mapped.OutsideCount, mapped.ZoneId);
        }

        await _queue.EnqueueAsync(
            new ReceivedBatch(
                _channel.Id,
                message.SourceId,
                mapped.ZoneId!.Value,
                raw.ReceivedAt,
                mapped.Readings,
                message.ModuleTemperature,
                raw),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>장비 ID의 현재 연결을 기록하고, 다른 연결이 갖고 있었다면 그 연결을 닫는다.</summary>
    private void ClaimSource(Session session, string sourceId)
    {
        if (!session.Sources.Add(sourceId)) return; // 이미 이 연결의 장비

        Session? previous = null;
        _sessionBySource.AddOrUpdate(
            sourceId,
            session,
            (_, existing) =>
            {
                if (!ReferenceEquals(existing, session)) previous = existing;
                return session;
            });

        if (previous != null && !previous.IsClosed)
        {
            _logger.LogInformation("[{Channel}] 장비 {Source}: 새 연결({New})로 다시 접속해 이전 연결({Old})을 닫습니다",
                Name, sourceId, session.Transport.RemoteEndPoint, previous.Transport.RemoteEndPoint);
            previous.Sources.Remove(sourceId);
            previous.Transport.Close();
        }
    }

    private void OnSessionClosed(Session session)
    {
        foreach (string source in session.Sources.ToArray())
        {
            _sessionBySource.TryRemove(new KeyValuePair<string, Session>(source, session));
        }
    }

    private bool FirstReport(string sourceId, string issue) => _reportedIssues.TryAdd((sourceId, issue), 0);

    private void ReportProcessingError(Session session, Exception ex)
    {
        if (_processingErrorThrottle.ShouldLog(out int suppressed))
        {
            _logger.LogError(ex, "[{Channel}] {Remote} 프레임 처리 중 오류, 이 프레임만 버리고 계속합니다{Suppressed}",
                Name, session.Transport.RemoteEndPoint, SuppressedText(suppressed));
        }
    }

    private void ReportDiscarded(Session session, FrameExtractStats stats)
    {
        if (session.DiscardThrottle.ShouldLog(out int suppressed))
        {
            _logger.LogWarning("[{Channel}] {Remote} 프레임 밖 데이터 {Bytes}바이트를 버림{Overflow}{Suppressed}",
                Name, session.Transport.RemoteEndPoint, stats.DiscardedBytes,
                stats.Overflows > 0 ? $" (최대 길이 초과 {stats.Overflows}건)" : "",
                SuppressedText(suppressed));
        }
    }

    private static string SuppressedText(int suppressed)
        => suppressed > 0 ? $" (직전 로그 뒤 같은 내용 {suppressed}건 생략)" : "";

    /// <summary>응답을 기다리는 명령 하나. 응답이 오면 true, 연결이 끊기면 false로 끝난다.</summary>
    private sealed record PendingCommand(string ExpectedResponse)
    {
        public TaskCompletionSource<bool> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>연결 하나의 수신 상태 (미완성 프레임, 로그 제한, 이 연결로 들어온 장비 ID).</summary>
    private sealed class Session(ChannelReceiver owner, TransportSession transport, IFrameExtractor extractor, TimeProvider timeProvider)
        : ISessionReceiver
    {
        private readonly List<byte[]> _frames = [];
        private readonly List<PendingCommand> _pending = [];
        private int _closed;

        public TransportSession Transport { get; } = transport;

        /// <summary>이 연결로 데이터를 보낸 장비 ID (같은 장비가 새로 접속하면 다른 연결에서 지우므로 잠금을 둔다)</summary>
        public SynchronizedSet Sources { get; } = new();

        public LogThrottle InvalidFrameThrottle { get; } = new(timeProvider, LogInterval);
        public LogThrottle DiscardThrottle { get; } = new(timeProvider, LogInterval);
        public LogThrottle SkippedPointThrottle { get; } = new(timeProvider, LogInterval);

        public bool IsClosed => Volatile.Read(ref _closed) == 1;

        public void AddPending(PendingCommand command)
        {
            lock (_pending)
            {
                if (IsClosed) command.Completion.TrySetResult(false);
                else _pending.Add(command);
            }
        }

        public void RemovePending(PendingCommand command)
        {
            lock (_pending) _pending.RemoveAll(p => ReferenceEquals(p, command));
        }

        /// <summary>응답과 짝이 맞는 명령을 끝낸다.</summary>
        /// <returns>기다리던 명령이 하나라도 있었으면 true (짝이 맞지 않아도)</returns>
        public bool CompletePending(string response)
        {
            lock (_pending)
            {
                _pending.Find(p => !p.Completion.Task.IsCompleted && response.StartsWith(p.ExpectedResponse, StringComparison.Ordinal))
                    ?.Completion.TrySetResult(true);
                return _pending.Count > 0;
            }
        }

        public async ValueTask OnReceivedAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            _frames.Clear();
            FrameExtractStats stats = extractor.Push(data.Span, _frames);
            if (stats.HasDiscarded)
            {
                owner.ReportDiscarded(this, stats);
            }

            foreach (byte[] frame in _frames)
            {
                try
                {
                    await owner.ProcessFrameAsync(this, frame, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    owner.ReportProcessingError(this, ex);
                }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 1) return;
            lock (_pending)
            {
                foreach (var command in _pending) command.Completion.TrySetResult(false);
            }
            owner.OnSessionClosed(this);
        }
    }

    private sealed class SynchronizedSet
    {
        private readonly HashSet<string> _items = [];

        public bool Add(string item)
        {
            lock (_items) return _items.Add(item);
        }

        public void Remove(string item)
        {
            lock (_items) _items.Remove(item);
        }

        public string[] ToArray()
        {
            lock (_items) return [.. _items];
        }
    }
}
