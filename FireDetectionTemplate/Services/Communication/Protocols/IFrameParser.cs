using FireDetectionTemplate.Models.Reception;

namespace FireDetectionTemplate.Services.Communication.Protocols;

/// <summary>
/// 프레임 하나를 공통 수신 모델로 해석합니다. 장비 상태 코드의 의미는 이 안에서만 다룹니다.
/// </summary>
/// <remarks>구현은 상태를 갖지 않아야 합니다 (여러 연결에서 동시에 씁니다).</remarks>
public interface IFrameParser
{
    /// <summary>해석합니다. 규격에 맞지 않아도 예외를 던지지 않고 <see cref="FrameParseStatus.Invalid"/>를 돌려줍니다.</summary>
    FrameParseResult Parse(RawFrame frame);
}

public enum FrameParseStatus
{
    /// <summary>감지기 값이 들어 있는 프레임</summary>
    Data,

    /// <summary>규격에는 맞지만 감지기 값이 없는 프레임 (장비 명령 응답 등)</summary>
    Ignored,

    /// <summary>규격에 맞지 않아 버리는 프레임</summary>
    Invalid,
}

/// <param name="Message"><see cref="FrameParseStatus.Data"/>일 때만 값이 있음</param>
/// <param name="Reason">버리거나 무시한 이유 (로그용)</param>
/// <param name="CommandResponse">장비 명령 응답이면 그 내용 (보낸 명령과 짝을 맞추는 데 씀)</param>
public sealed record FrameParseResult(FrameParseStatus Status, DeviceMessage? Message, string? Reason, string? CommandResponse = null)
{
    public static FrameParseResult Data(DeviceMessage message) => new(FrameParseStatus.Data, message, null);
    public static FrameParseResult Ignored(string reason) => new(FrameParseStatus.Ignored, null, reason);
    public static FrameParseResult Response(string content) => new(FrameParseStatus.Ignored, null, "장비 명령 응답", content);
    public static FrameParseResult Invalid(string reason) => new(FrameParseStatus.Invalid, null, reason);
}
