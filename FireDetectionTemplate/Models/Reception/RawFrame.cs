using System.Text;

namespace FireDetectionTemplate.Models.Reception;

/// <summary>
/// 수신한 프레임 원본입니다. 공통 모델에 넣지 않는 장비 고유 필드는 여기에서 다시 읽을 수 있습니다.
/// </summary>
/// <param name="ChannelId">받은 통신 채널</param>
/// <param name="RemoteEndPoint">보낸 곳 (IP:포트 등)</param>
/// <param name="ReceivedAt">프레임이 완성된 시각</param>
/// <param name="Bytes">시작·끝 구분자를 포함한 프레임 전체</param>
public sealed record RawFrame(int ChannelId, string RemoteEndPoint, DateTimeOffset ReceivedAt, byte[] Bytes)
{
    /// <summary>로그용 문자열. 길면 앞부분만 잘라 보여 줍니다.</summary>
    public string ToDisplayText(int maxLength = 120)
    {
        string text = Encoding.ASCII.GetString(Bytes);
        return text.Length <= maxLength ? text : $"{text[..maxLength]}… ({Bytes.Length}바이트)";
    }
}
