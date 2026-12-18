using FireDetectionTemplate.Models.Configuration;

namespace FireDetectionTemplate.Tests.TestSupport;

/// <summary>
/// 테스트용 설정 예시입니다. VBMS 현장과 비슷한 구성(라인 2개, 70연·54연 × 13단)을 씁니다.
/// </summary>
public static class ConfigSamples
{
    public static ChannelConfig CrpChannel(int id = 1, string name = "CRP 수신", int port = 5000, bool enabled = true)
        => new(id, name, TransportKind.TcpServer, ProtocolKind.Crp, port, null, null, null, 12, enabled);

    public static ZoneConfig Zone(int id, string name, int bays, int levels, int channelId, params string[] boards)
        => new(id, name, DetectorKind.SmokeTemperature, bays, levels, channelId, boards);

    public static MonitoringConfig TwoLines() => new(
        [CrpChannel()],
        [
            Zone(1, "1라인", 70, 13, 1, "001", "002", "003", "004", "005"),
            Zone(2, "2라인", 54, 13, 1, "101", "102", "103", "104"),
        ],
        ThresholdSettings.Default);
}
