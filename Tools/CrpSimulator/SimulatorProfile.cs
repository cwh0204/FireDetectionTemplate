using FireDetectionTemplate.Models.Configuration;

namespace CrpSimulator;

/// <summary>
/// 시뮬레이터가 흉내 내는 구역 하나입니다.
/// </summary>
/// <param name="BoardIds">순서대로 1~16연, 17~32연 ... 을 맡는 보드 ID (앱 설정과 같은 규칙)</param>
public sealed record SimZone(string Name, int BayCount, int LevelCount, IReadOnlyList<string> BoardIds)
{
    public int DetectorCount => BayCount * LevelCount;
}

/// <summary>
/// 시뮬레이터 배치 프로필입니다. <c>seed-config</c>로 같은 배치를 앱 DB에 써 넣고, <c>run</c>은 이 배치대로 보드를 띄웁니다.
/// </summary>
public sealed record SimulatorProfile(string Name, string Description, IReadOnlyList<SimZone> Zones)
{
    /// <summary>앱에 써 넣는 채널 이름 (DB 기본 채널과 같음)</summary>
    public const string ChannelName = "CRP 수신";

    /// <summary>CRP 4초 송신 주기 기준 두절 판정 시간 (Docs/설계.md 2절 예시)</summary>
    public const int DefaultOfflineTimeoutSeconds = 12;

    public int DetectorCount => Zones.Sum(z => z.DetectorCount);

    public int BoardCount => Zones.Sum(z => z.BoardIds.Count);

    /// <summary>1구역 70연×13단, 보드 5대</summary>
    public static SimulatorProfile Small { get; } = new(
        "small",
        "1구역 70연×13단",
        [CreateZone(1, 70, 13)]);

    /// <summary>6구역 5,560개 (Docs/설계.md 6절 규모 기준): 70연×13단 4구역 + 60연×16단 2구역, 보드 28대</summary>
    public static SimulatorProfile Scale { get; } = new(
        "scale",
        "70연×13단 4구역 + 60연×16단 2구역",
        [
            CreateZone(1, 70, 13),
            CreateZone(2, 70, 13),
            CreateZone(3, 70, 13),
            CreateZone(4, 70, 13),
            CreateZone(5, 60, 16),
            CreateZone(6, 60, 16),
        ]);

    public static IReadOnlyList<SimulatorProfile> All { get; } = [Small, Scale];

    public static SimulatorProfile? Find(string name)
        => All.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 기존 설정의 임계치는 그대로 두고 채널·구역만 이 프로필로 바꾼 설정을 만듭니다.
    /// 기존에 CRP TCP 서버 채널이 있으면 그 채널(id)을 다시 써서, 앱이 실행 중일 때 저장해도 연결이 덜 흔들리게 합니다.
    /// </summary>
    public MonitoringConfig ToConfig(MonitoringConfig existing, int port)
    {
        var reused = existing.Channels.FirstOrDefault(c => c.Protocol == ProtocolKind.Crp && c.Transport == TransportKind.TcpServer);
        var channel = new ChannelConfig(
            Id: reused?.Id ?? 0,
            Name: ChannelName,
            Transport: TransportKind.TcpServer,
            Protocol: ProtocolKind.Crp,
            Port: port,
            RemoteHost: null,
            SerialPortName: null,
            BaudRate: null,
            OfflineTimeoutSeconds: reused?.OfflineTimeoutSeconds ?? DefaultOfflineTimeoutSeconds,
            IsEnabled: true);

        // 새 채널(id 0)도 구역이 참조할 수 있도록, 저장 전에는 임시 id -1을 쓴다 (저장소가 발급한 id로 바꿔 줌).
        if (channel.Id == 0) channel = channel with { Id = -1 };

        var zones = Zones
            .Select(z => new ZoneConfig(0, z.Name, DetectorKind.SmokeTemperature, z.BayCount, z.LevelCount, channel.Id, z.BoardIds))
            .ToList();

        return existing with { Channels = [channel], Zones = zones };
    }

    /// <summary>n번 구역의 보드 ID는 n01, n02, ... (예: 1구역 101~105, 6구역 601~604)</summary>
    private static SimZone CreateZone(int number, int bays, int levels)
    {
        int boards = CrpLimits.RequiredBoardCount(bays);
        var ids = Enumerable.Range(1, boards).Select(i => (number * 100 + i).ToString("D3")).ToList();
        return new SimZone($"구역 {number}", bays, levels, ids);
    }
}
