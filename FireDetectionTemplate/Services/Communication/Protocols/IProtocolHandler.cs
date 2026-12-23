using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Communication.Commands;
using FireDetectionTemplate.Services.Communication.Framing;

namespace FireDetectionTemplate.Services.Communication.Protocols;

/// <summary>
/// 프로토콜 하나의 프레임 추출·파싱·위치 매핑 구현을 묶습니다. 새 장비는 이것을 구현해 DI에 등록합니다.
/// </summary>
public interface IProtocolHandler
{
    ProtocolKind Protocol { get; }

    /// <summary>연결마다 새로 만듭니다 (미완성 프레임을 기억하므로 연결끼리 같이 쓰면 안 됨).</summary>
    IFrameExtractor CreateExtractor();

    /// <summary>상태가 없어 모든 연결에서 같이 씁니다.</summary>
    IFrameParser Parser { get; }

    /// <summary>설정으로 위치 매핑을 만듭니다. 설정이 바뀔 때마다 다시 호출됩니다.</summary>
    ILocationMapper CreateMapper(MonitoringConfig config);

    /// <summary>감지기 하나를 리셋하는 명령. 이 프로토콜의 감지기가 아니거나 리셋을 지원하지 않으면 null</summary>
    DeviceCommand? CreateResetCommand(MonitoringConfig config, DetectorLocation location) => null;
}
