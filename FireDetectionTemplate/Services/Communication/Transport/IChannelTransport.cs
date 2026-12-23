using System.Net;
using FireDetectionTemplate.Models.Configuration;

namespace FireDetectionTemplate.Services.Communication.Transport;

/// <summary>
/// 통신 채널 하나의 바이트 수신을 맡습니다 (TCP 서버, UDP 수신, 시리얼 등).
/// </summary>
public interface IChannelTransport
{
    /// <summary>
    /// 취소될 때까지 수신합니다. 연결이 생길 때마다 <see cref="ITransportHandler.OpenSession"/>을 호출합니다.
    /// </summary>
    /// <exception cref="OperationCanceledException">취소된 경우</exception>
    /// <exception cref="Exception">포트를 열지 못하는 등 채널 자체가 실패한 경우. 호출한 쪽에서 잠시 뒤 다시 시도합니다.</exception>
    Task RunAsync(ITransportHandler handler, CancellationToken cancellationToken);
}

/// <summary>
/// 전송 계층이 받은 데이터를 넘기는 곳입니다.
/// </summary>
public interface ITransportHandler
{
    /// <summary>수신 대기를 시작했습니다 (포트 열림 등).</summary>
    void OnListening(EndPoint localEndPoint);

    /// <summary>새 연결이 생겼습니다. 연결이 끝나면 돌려준 수신기를 Dispose합니다.</summary>
    ISessionReceiver OpenSession(TransportSession session);
}

/// <summary>
/// 연결 하나에서 받은 데이터를 처리합니다. 한 연결 안에서는 순서대로 한 번에 하나씩 호출됩니다.
/// </summary>
public interface ISessionReceiver : IDisposable
{
    /// <summary>받은 바이트입니다. <paramref name="data"/>는 호출이 끝나면 재사용되므로 보관하지 않습니다.</summary>
    ValueTask OnReceivedAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken);
}

/// <summary>
/// 전송 계층의 연결 하나입니다.
/// </summary>
/// <param name="send">데이터를 보내는 방법. 보내기를 지원하지 않는 전송 방식이면 null</param>
public sealed class TransportSession(
    int channelId, string remoteEndPoint, Action close, Func<ReadOnlyMemory<byte>, CancellationToken, Task>? send = null)
{
    public int ChannelId { get; } = channelId;

    /// <summary>상대 주소 (IP:포트 등)</summary>
    public string RemoteEndPoint { get; } = remoteEndPoint;

    /// <summary>이 연결을 닫습니다 (같은 장비가 새로 접속해 이전 연결을 정리할 때 등). 여러 번 불러도 됩니다.</summary>
    public void Close() => close();

    /// <summary>이 연결의 장비로 데이터를 보냅니다.</summary>
    /// <exception cref="NotSupportedException">보내기를 지원하지 않는 전송 방식</exception>
    /// <exception cref="Exception">연결이 끊긴 경우 등 전송 실패</exception>
    public Task SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        => send?.Invoke(data, cancellationToken) ?? throw new NotSupportedException("이 전송 방식은 보내기를 지원하지 않습니다.");

    public override string ToString() => RemoteEndPoint;
}

/// <summary>
/// 채널 설정으로 전송 계층을 만듭니다.
/// </summary>
public interface IChannelTransportFactory
{
    bool Supports(TransportKind transport);

    IChannelTransport Create(ChannelConfig channel);
}
