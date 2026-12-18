namespace FireDetectionTemplate.Models.Configuration;

/// <summary>
/// 현재 구현된 감지기 종류·프로토콜·전송 방식의 조합입니다. 설정 화면의 선택지와 저장 전 검사가 이 목록을 따릅니다.
/// </summary>
/// <remarks>
/// 새 프로토콜이나 전송 방식을 구현하면 여기에 추가합니다. 구현되지 않은 조합을 고를 수 있게 하면 설정은 저장되는데
/// 아무것도 수신하지 않는 상태가 되므로, 구현한 것만 넣습니다.
/// </remarks>
public static class ProtocolCatalog
{
    /// <summary>설정 화면에서 고를 수 있는 감지기 종류</summary>
    public static IReadOnlyList<DetectorKind> SupportedDetectorKinds { get; } = [DetectorKind.SmokeTemperature];

    /// <summary>설정 화면에서 고를 수 있는 프로토콜</summary>
    public static IReadOnlyList<ProtocolKind> SupportedProtocols { get; } = [ProtocolKind.Crp];

    /// <summary>감지기 종류가 쓰는 프로토콜</summary>
    public static ProtocolKind ProtocolFor(DetectorKind kind) => kind switch
    {
        DetectorKind.SmokeTemperature => ProtocolKind.Crp,
        DetectorKind.SmokeTemperatureGas => ProtocolKind.Wiz550,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>프로토콜에서 쓸 수 있는 전송 방식 (구현된 것만)</summary>
    public static IReadOnlyList<TransportKind> TransportsFor(ProtocolKind protocol) => protocol switch
    {
        ProtocolKind.Crp => [TransportKind.TcpServer],
        _ => [],
    };

    public static bool IsSupported(ProtocolKind protocol, TransportKind transport)
        => SupportedProtocols.Contains(protocol) && TransportsFor(protocol).Contains(transport);

    /// <summary>전송 방식이 이 PC에서 포트를 열고 기다리는지 여부 (같은 포트를 두 채널이 열 수 없음)</summary>
    public static bool ListensOnLocalPort(TransportKind transport)
        => transport is TransportKind.TcpServer or TransportKind.UdpListener;

    /// <summary>전송 방식이 포트 번호를 쓰는지 여부</summary>
    public static bool UsesPort(TransportKind transport) => transport != TransportKind.Serial;
}
