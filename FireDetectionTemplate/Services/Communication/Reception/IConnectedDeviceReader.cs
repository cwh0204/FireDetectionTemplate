using System.Net;

namespace FireDetectionTemplate.Services.Communication.Reception;

/// <summary>지금 연결되어 데이터를 보내고 있는 장비 (구역에 등록하지 않은 장비도 포함)</summary>
/// <param name="SourceId">장비 ID (CRP 보드 번호 등)</param>
/// <param name="Address">장비 쪽 IP. 알 수 없으면 null</param>
public sealed record ConnectedDevice(int ChannelId, string SourceId, IPAddress? Address);

public interface IConnectedDeviceReader
{
    IReadOnlyList<ConnectedDevice> GetConnectedDevices();
}
