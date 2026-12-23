using System.Net;
using System.Net.Sockets;

namespace FireDetectionTemplate.Services.Communication.Modules;

public enum ModuleSettingGroup
{
    Network,
    Connection,

    /// <summary>잘못 바꾸면 보드와 통신이 끊겨 보기만 하는 항목</summary>
    ReadOnly,
}

/// <summary>모듈 설정 항목 하나</summary>
/// <param name="Code">명령 코드 두 글자</param>
/// <param name="Validate">값이 잘못됐으면 이유, 맞으면 null</param>
/// <param name="Choices">고르는 항목이면 선택지 이름 (값은 0부터의 순번)</param>
public sealed record ModuleSettingDefinition(
    ModuleSettingGroup Group, string Code, string Label, Func<string, string?> Validate, IReadOnlyList<string>? Choices = null);

/// <summary>모듈 설정 항목 목록과 입력값 검사</summary>
public static class ModuleSettings
{
    public const string IpMode = "IM";
    public const string Ip = "LI";
    public const string Mask = "SM";
    public const string Gateway = "GW";
    public const string Dns = "DS";
    public const string Mode = "OP";
    public const string RemoteHost = "RH";
    public const string RemotePort = "RP";

    public const string StaticIp = "0";
    public const string Dhcp = "1";
    public const string TcpClient = "0";

    /// <summary>IP를 자동으로 받으면 모듈이 스스로 바꾸는 항목</summary>
    public static IReadOnlySet<string> AddressCodes { get; } = new HashSet<string> { Ip, Mask, Gateway, Dns };

    public static IReadOnlyList<ModuleSettingDefinition> All { get; } =
    [
        Choice(ModuleSettingGroup.Network, IpMode, "IP 할당", "고정 IP", "자동 (DHCP)"),
        new(ModuleSettingGroup.Network, Ip, "모듈 IP", CheckHostIp),
        new(ModuleSettingGroup.Network, Mask, "서브넷 마스크", CheckMask),
        new(ModuleSettingGroup.Network, Gateway, "게이트웨이", CheckIp),
        new(ModuleSettingGroup.Network, Dns, "DNS 서버", CheckIp),
        Choice(ModuleSettingGroup.Connection, Mode, "동작 모드", "TCP 클라이언트", "TCP 서버", "TCP 혼합", "UDP"),
        new(ModuleSettingGroup.Connection, RemoteHost, "보낼 곳 (PC IP)", CheckHost),
        Number(ModuleSettingGroup.Connection, RemotePort, "보낼 포트", 1, 65535),
        Number(ModuleSettingGroup.Connection, "LP", "모듈 포트", 0, 65535),
        Number(ModuleSettingGroup.Connection, "RI", "재접속 간격 (ms)", 0, 65535),
        Choice(ModuleSettingGroup.Connection, "KA", "Keep-alive", "사용 안 함", "사용"),
        Number(ModuleSettingGroup.Connection, "KI", "Keep-alive 시작 (ms)", 0, 65535),
        Number(ModuleSettingGroup.Connection, "KE", "Keep-alive 재시도 (ms)", 0, 65535),
        Choice(ModuleSettingGroup.ReadOnly, "BR", "통신 속도", "300", "600", "1200", "1800", "2400", "4800", "9600", "14400",
            "19200", "28800", "38400", "57600", "115200", "230400"),
        Choice(ModuleSettingGroup.ReadOnly, "DB", "데이터 비트", "7", "8"),
        Choice(ModuleSettingGroup.ReadOnly, "PR", "패리티", "없음", "홀수", "짝수"),
        Choice(ModuleSettingGroup.ReadOnly, "SB", "정지 비트", "1", "2"),
        Choice(ModuleSettingGroup.ReadOnly, "FL", "흐름 제어", "없음", "XON/XOFF", "RTS/CTS"),
        Number(ModuleSettingGroup.ReadOnly, "IT", "무통신 종료 (초)", 0, 65535),
    ];

    /// <summary>항목끼리 맞지 않는 값을 찾습니다 (고정 IP일 때의 IP와 서브넷 마스크).</summary>
    public static string? CheckTogether(IReadOnlyDictionary<string, string> values)
    {
        if (values.GetValueOrDefault(IpMode) == Dhcp) return null;
        if (!TryIp(values.GetValueOrDefault(Ip), out uint ip) || !TryIp(values.GetValueOrDefault(Mask), out uint mask)) return null;

        uint host = ip & ~mask;
        return ~mask > 1 && (host == 0 || host == ~mask) ? "모듈 IP가 이 서브넷에서 쓸 수 없는 주소입니다 (맨 앞이나 맨 끝 주소)." : null;
    }

    public static bool SameSubnet(IPAddress a, IPAddress b, IPAddress mask)
        => TryIp(a.ToString(), out uint x) && TryIp(b.ToString(), out uint y) && TryIp(mask.ToString(), out uint m) && (x & m) == (y & m);

    private static ModuleSettingDefinition Choice(ModuleSettingGroup group, string code, string label, params string[] names)
        => new(group, code, label, _ => null, names);

    private static ModuleSettingDefinition Number(ModuleSettingGroup group, string code, string label, int min, int max)
        => new(group, code, label, v => v.Length is > 0 and <= 9 && v.All(char.IsAsciiDigit) && int.Parse(v) >= min && int.Parse(v) <= max
            ? null : $"{min}~{max} 사이의 숫자를 입력하세요.");

    // IPAddress.TryParse는 "192.168"이나 8진수 표기도 받으므로 되돌려 적어 같은지까지 본다.
    private static bool TryIp(string? text, out uint value)
    {
        value = 0;
        if (!IPAddress.TryParse(text, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork || ip.ToString() != text) return false;
        byte[] b = ip.GetAddressBytes();
        value = (uint)b[0] << 24 | (uint)b[1] << 16 | (uint)b[2] << 8 | b[3];
        return true;
    }

    private static string? CheckIp(string value) => TryIp(value, out _) ? null : "IP 주소를 확인하세요 (안 쓰면 0.0.0.0).";

    private static string? CheckHostIp(string value)
        => TryIp(value, out uint ip) && (ip >> 24) is > 0 and < 224 and not 127 ? null : "모듈에 쓸 수 있는 IP 주소가 아닙니다.";

    private static string? CheckMask(string value)
        => TryIp(value, out uint mask) && mask >> 24 != 0 && (~mask & (~mask + 1)) == 0 ? null : "서브넷 마스크를 확인하세요 (예: 255.255.255.0).";

    private static string? CheckHost(string value)
        => CheckHostIp(value) == null
            || (Uri.CheckHostName(value) == UriHostNameType.Dns && value.Any(char.IsAsciiLetter) && value.All(char.IsAscii))
            ? null : "이 PC의 IP 주소를 입력하세요.";
}
