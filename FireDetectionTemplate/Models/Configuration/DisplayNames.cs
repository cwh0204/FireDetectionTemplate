namespace FireDetectionTemplate.Models.Configuration;

/// <summary>
/// 설정 값의 화면 표시 이름입니다.
/// </summary>
public static class DisplayNames
{
    public static string Of(TransportKind kind) => kind switch
    {
        TransportKind.UdpListener => "UDP 수신",
        TransportKind.TcpServer => "TCP 서버 (장비가 접속)",
        TransportKind.TcpClient => "TCP 클라이언트 (장비로 접속)",
        TransportKind.Serial => "시리얼 (RS-232/485)",
        _ => kind.ToString(),
    };

    public static string Of(ProtocolKind kind) => kind switch
    {
        ProtocolKind.Crp => "CRP",
        ProtocolKind.Wiz550 => "WIZ550",
        _ => kind.ToString(),
    };

    public static string Of(DetectorKind kind) => kind switch
    {
        DetectorKind.SmokeTemperature => "2종 (연기·온도)",
        DetectorKind.SmokeTemperatureGas => "3종 (연기·온도·가스)",
        _ => kind.ToString(),
    };
}
