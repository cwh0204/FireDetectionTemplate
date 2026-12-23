using System.Text;

namespace FireDetectionTemplate.Services.Communication.Modules;

/// <summary>모듈이 보낸 응답</summary>
public sealed record WiznetReply(string Mac, IReadOnlyList<string> Lines)
{
    public string? Get(string code)
        => Lines.FirstOrDefault(l => l.StartsWith(code, StringComparison.Ordinal))?[code.Length..].Trim();

    public IReadOnlyList<string> Errors => Lines.Where(l => l.StartsWith("ER", StringComparison.Ordinal)).ToList();
}

/// <summary>
/// WIZ107SR·WIZ750SR의 설정 명령 규격입니다 (UDP 50001).
/// <c>MA(MAC 6바이트)CRLF PW(검색 ID)CRLF 명령[값]CRLF …</c> 형식이며, 값이 없으면 읽기, 있으면 쓰기입니다.
/// </summary>
public static class WiznetProtocol
{
    public const int CommandPort = 50001;
    public const int MaxSearchIdLength = 8;
    public const string BroadcastMac = "FFFFFFFFFFFF";
    private const int HeaderLength = 10; // "MA" + MAC 6 + CRLF

    public static byte[] BuildFrame(string mac, string searchId, IEnumerable<string> commands)
    {
        var body = new StringBuilder("\r\nPW").Append(searchId.Length == 0 ? " " : searchId).Append("\r\n");
        foreach (string command in commands)
        {
            // 값에 줄바꿈이나 한글이 섞이면 다른 명령으로 읽힐 수 있다.
            if (command.Any(c => c is < ' ' or > '~')) throw new ArgumentException($"보낼 수 없는 문자가 있습니다: {command}", nameof(commands));
            body.Append(command).Append("\r\n");
        }

        return [.. "MA"u8, .. Convert.FromHexString(mac), .. Encoding.ASCII.GetBytes(body.ToString())];
    }

    /// <returns>규격에 맞지 않으면 null</returns>
    public static WiznetReply? ParseReply(ReadOnlySpan<byte> data)
    {
        // MAC에 줄바꿈 값(0D 0A)이 들어갈 수 있어 앞부분은 줄바꿈이 아니라 길이로 자른다.
        if (data.Length < HeaderLength || !data.StartsWith("MA"u8)) return null;

        string[] lines = Encoding.ASCII.GetString(data[HeaderLength..]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0 || !lines[0].StartsWith("PW", StringComparison.Ordinal)) return null;

        return new WiznetReply(Convert.ToHexString(data.Slice(2, 6)), lines[1..]);
    }
}
