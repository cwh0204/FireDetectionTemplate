using FireDetectionTemplate.Models.Reception;

namespace FireDetectionTemplate.Services.Communication.Protocols;

/// <summary>
/// 장비 주소와 장비 안의 칸 위치를 감시 구역의 감지기 위치(구역·연·단)로 바꿉니다.
/// </summary>
/// <remarks>
/// 설정 하나로 만들어 쓰고, 설정이 바뀌면 새로 만듭니다 (불변, 여러 스레드에서 동시에 써도 됨).
/// </remarks>
public interface ILocationMapper
{
    MapResult Map(int channelId, DeviceMessage message);

    /// <summary>
    /// 설정에 등록된 장비와 그 장비가 맡는 감지기 범위. 장비 단위 통신 두절 감시에 씁니다
    /// (한 번도 보내지 않은 장비도 두절로 판정해야 하므로 수신값이 아니라 설정에서 만듭니다).
    /// </summary>
    IReadOnlyList<DeviceCoverage> Devices { get; }
}

/// <summary>
/// 장비 하나가 맡는 감지기 범위입니다 (구역 안의 연·단 직사각형).
/// </summary>
/// <param name="SourceId">수신값의 <see cref="ReceivedBatch.SourceId"/>와 같은 값 (CRP 보드 ID 등)</param>
/// <param name="FirstBay">맡는 첫 연 (1부터)</param>
/// <param name="FirstLevel">맡는 첫 단 (0부터)</param>
public sealed record DeviceCoverage(int ChannelId, string SourceId, int ZoneId, int FirstBay, int LastBay, int FirstLevel, int LastLevel);

/// <param name="ZoneId">장비가 속한 구역. 등록되지 않은 장비면 null</param>
/// <param name="Readings">구역 안에 들어오는 감지기 값</param>
/// <param name="OutsideCount">구역 연·단 범위 밖이라 버린 칸 수</param>
public sealed record MapResult(int? ZoneId, IReadOnlyList<DetectorReading> Readings, int OutsideCount)
{
    public static MapResult UnknownSource { get; } = new(null, [], 0);

    public bool IsKnownSource => ZoneId.HasValue;
}
