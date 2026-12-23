using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Communication.Commands;
using FireDetectionTemplate.Services.Communication.Framing;

namespace FireDetectionTemplate.Services.Communication.Protocols.Crp;

/// <summary>
/// CRP 보드 (2종 연기·온도 감지기) 프로토콜입니다.
/// </summary>
public sealed class CrpProtocolHandler : IProtocolHandler
{
    public ProtocolKind Protocol => ProtocolKind.Crp;

    public IFrameParser Parser { get; } = new CrpFrameParser();

    public IFrameExtractor CreateExtractor() => new DelimitedFrameExtractor((byte)'(', (byte)')');

    public ILocationMapper CreateMapper(MonitoringConfig config) => new CrpLocationMapper(config);

    public DeviceCommand? CreateResetCommand(MonitoringConfig config, DetectorLocation location) => CrpCommands.ResetDetector(config, location);
}
