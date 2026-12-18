using System.Net;
using FireDetectionTemplate.Models.Configuration;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Services.Communication.Transport;

/// <summary>
/// 채널 설정에 맞는 전송 계층을 만듭니다. 새 전송 방식을 구현하면 여기에 추가합니다.
/// </summary>
public sealed class ChannelTransportFactory(TimeProvider timeProvider, ILoggerFactory loggerFactory) : IChannelTransportFactory
{
    /// <summary>
    /// 무응답 연결을 닫는 시간. 통신 두절 판정 시간의 2배(최소 30초)로, 두절 판정보다 늦게 닫아
    /// 연결 정리가 두절 판정을 앞지르지 않게 합니다.
    /// </summary>
    public static TimeSpan SessionIdleTimeout(ChannelConfig channel)
        => TimeSpan.FromSeconds(Math.Max(channel.OfflineTimeoutSeconds * 2, 30));

    public bool Supports(TransportKind transport) => transport == TransportKind.TcpServer;

    public IChannelTransport Create(ChannelConfig channel) => channel.Transport switch
    {
        TransportKind.TcpServer => new TcpServerTransport(
            channel.Id,
            channel.Name,
            IPAddress.Any,
            channel.Port,
            SessionIdleTimeout(channel),
            timeProvider,
            loggerFactory.CreateLogger<TcpServerTransport>()),
        _ => throw new NotSupportedException($"아직 구현하지 않은 전송 방식입니다: {channel.Transport}"),
    };
}
