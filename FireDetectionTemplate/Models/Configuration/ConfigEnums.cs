namespace FireDetectionTemplate.Models.Configuration;

/// <summary>
/// 통신 채널의 전송 방식입니다. DB에는 이름 문자열로 저장하므로 항목 이름을 바꾸지 않습니다.
/// </summary>
public enum TransportKind
{
    /// <summary>UDP 수신 (지정 포트로 들어오는 데이터그램 수신)</summary>
    UdpListener,

    /// <summary>TCP 서버 (장비가 이 PC의 포트로 접속)</summary>
    TcpServer,

    /// <summary>TCP 클라이언트 (이 PC가 장비 IP·포트로 접속)</summary>
    TcpClient,

    /// <summary>시리얼 (RS-232 / RS-485)</summary>
    Serial,
}

/// <summary>
/// 장비 프로토콜(프레임 해석 방식)입니다. DB에는 이름 문자열로 저장하므로 항목 이름을 바꾸지 않습니다.
/// </summary>
public enum ProtocolKind
{
    /// <summary>CRP 보드 (보드당 최대 16연 × 16단, 2종 감지기)</summary>
    Crp,

    /// <summary>WIZ550 변환기 (3종 감지기, 보류 중 - Docs/설계.md 1절)</summary>
    Wiz550,
}

/// <summary>
/// 감지기 종류(측정값 구성)입니다. 구역 하나에는 한 종류만 들어갑니다. DB에는 이름 문자열로 저장합니다.
/// </summary>
public enum DetectorKind
{
    /// <summary>2종: 연기(감지 여부) + 온도</summary>
    SmokeTemperature,

    /// <summary>3종: 연기(값·레벨) + 온도 + 가스(값·레벨) - 보류 중</summary>
    SmokeTemperatureGas,
}
