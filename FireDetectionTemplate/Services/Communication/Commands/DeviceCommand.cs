namespace FireDetectionTemplate.Services.Communication.Commands;

/// <summary>
/// 장비 하나로 보낼 명령입니다. 프로토콜 구현이 만들고, 전송하는 쪽은 내용을 해석하지 않습니다.
/// </summary>
/// <param name="SourceId">받을 장비 (CRP 보드 ID 등). 이 장비의 연결로만 보냅니다.</param>
/// <param name="Payload">보낼 바이트</param>
/// <param name="ExpectedResponse">장비 응답의 앞부분. 이 글자로 시작하는 명령 응답이 오면 받은 것으로 봅니다.</param>
public sealed record DeviceCommand(int ChannelId, string SourceId, byte[] Payload, string ExpectedResponse);

public enum DeviceCommandOutcome
{
    /// <summary>장비가 명령을 받았다고 응답함 (실행 결과까지 확인된 것은 아님)</summary>
    Acknowledged,

    /// <summary>보냈지만 시간 안에 응답이 없음. 장비가 받았는지 알 수 없음</summary>
    NoResponse,

    /// <summary>장비가 연결되어 있지 않아 보내지 않음</summary>
    NotConnected,

    /// <summary>보내는 중 오류가 났거나, 응답을 기다리는 중 연결이 끊김</summary>
    Failed,
}

/// <summary>
/// 연결된 장비 하나에 명령을 보내고 응답을 기다립니다.
/// </summary>
public interface IDeviceCommandSender
{
    /// <summary>
    /// 명령을 보냅니다. 장비를 찾지 못하면 다른 장비로 보내지 않고 <see cref="DeviceCommandOutcome.NotConnected"/>를 돌려줍니다.
    /// </summary>
    Task<DeviceCommandOutcome> SendAsync(DeviceCommand command, TimeSpan timeout, CancellationToken cancellationToken = default);
}
