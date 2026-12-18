namespace FireDetectionTemplate.Models.Configuration;

/// <summary>
/// 통신 채널 설정입니다. 여러 구역이 채널 하나를 같이 쓸 수 있습니다.
/// </summary>
/// <param name="Id">DB에서 발급한 고유 번호. 새 채널은 0이며 저장할 때 발급됩니다. 지운 번호는 다시 쓰지 않습니다.</param>
/// <param name="RemoteHost">TCP 클라이언트일 때 장비 IP</param>
/// <param name="SerialPortName">시리얼일 때 COM 포트 이름</param>
/// <param name="BaudRate">시리얼일 때 통신 속도</param>
/// <param name="OfflineTimeoutSeconds">이 시간 동안 수신이 없으면 통신 두절로 판정 (장비 송신 주기에 맞춰 채널별로 설정)</param>
public sealed record ChannelConfig(
    int Id,
    string Name,
    TransportKind Transport,
    ProtocolKind Protocol,
    int Port,
    string? RemoteHost,
    string? SerialPortName,
    int? BaudRate,
    int OfflineTimeoutSeconds,
    bool IsEnabled);

/// <summary>
/// 감시 구역 설정입니다. 연 × 단 격자이며, 한 종류의 감지기만 들어갑니다.
/// </summary>
/// <param name="Id">DB에서 발급한 고유 번호. 새 구역은 0이며 저장할 때 발급됩니다. 지운 번호는 다시 쓰지 않습니다.</param>
/// <param name="BayCount">연 수 (1부터 셈)</param>
/// <param name="LevelCount">단 수 (0부터 셈, CRP는 최대 16)</param>
/// <param name="BoardIds">CRP 보드 ID (순서대로 1~16연, 17~32연 ... 담당)</param>
public sealed record ZoneConfig(
    int Id,
    string Name,
    DetectorKind DetectorKind,
    int BayCount,
    int LevelCount,
    int ChannelId,
    IReadOnlyList<string> BoardIds)
{
    public int DetectorCount => BayCount * LevelCount;
}

/// <summary>
/// 화재 판정 임계치입니다. 구역별이 아니라 전체에 하나로 적용됩니다 (Docs/설계.md 4절).
/// </summary>
/// <param name="HighTemperature">고온 화재 판정 온도 (℃)</param>
/// <param name="WarningTemperature">주의 온도 (℃)</param>
/// <param name="DeltaTemperature">구역 평균 대비 편차 경고 기준 (℃)</param>
public sealed record ThresholdSettings(
    double HighTemperature,
    double WarningTemperature,
    double DeltaTemperature)
{
    public static ThresholdSettings Default { get; } = new(60.0, 45.0, 10.0);
}

/// <summary>
/// 감시 설정 전체입니다. 저장할 때는 항상 전체를 한 번에 저장합니다.
/// </summary>
/// <param name="Channels">표시 순서대로</param>
/// <param name="Zones">표시 순서대로</param>
public sealed record MonitoringConfig(
    IReadOnlyList<ChannelConfig> Channels,
    IReadOnlyList<ZoneConfig> Zones,
    ThresholdSettings Thresholds)
{
    public static MonitoringConfig Empty { get; } = new([], [], ThresholdSettings.Default);

    public int TotalDetectorCount => Zones.Sum(z => z.DetectorCount);
}
