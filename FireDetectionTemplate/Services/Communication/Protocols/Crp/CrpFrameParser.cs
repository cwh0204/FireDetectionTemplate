using System.Text;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Reception;

namespace FireDetectionTemplate.Services.Communication.Protocols.Crp;

/// <summary>
/// CRP 보드 프레임을 해석합니다.
/// </summary>
/// <remarks>
/// <code>
/// ( xxx yy dd c , [감지기 칸 × (연×단)] , fff s SS )
///   │   │  │  └ 순번 1자리        │            │   │ └ 고정값 (보통 "98")
///   │   │  └ 단 수 2자리         │            │   └ 팬 상태 1자리
///   │   └ 연 수 2자리            │            └ 보드 본체 온도 3자리 (0.1℃)
///   └ 보드 ID 3자리             └ 칸: 온도 ttt(0.1℃) [+ 가스 hh] + 상태 d
/// </code>
/// <para>
/// 감지기 칸은 공식 문서상 6자리(ttt hh d)지만 실제 장비는 가스 없이 4자리(ttt d)를 보냅니다 (VBMS 실측).
/// 칸 너비를 "본문 길이 ÷ (연×단)"으로 계산해 4나 6일 때만 받고, 아니면 프레임 전체를 버립니다.
/// 정렬이 어긋난 채로 읽으면 엉뚱한 위치에 허위 경보가 나기 때문입니다.
/// </para>
/// <para>2종(연기·온도) 감지기이므로 6자리 칸의 가스 값도 쓰지 않습니다 (<see cref="PointReading.Gas"/> = null).</para>
/// <para>팬 상태는 코드 의미가 확인되지 않아 해석하지 않고 원본 프레임에만 남깁니다.</para>
/// </remarks>
public sealed class CrpFrameParser : IFrameParser
{
    private const byte FrameStart = (byte)'(';
    private const byte FrameEnd = (byte)')';
    private const byte FieldSeparator = (byte)',';

    /// <summary>헤더 최소 길이: 보드 ID 3 + 연 2 + 단 2 + 순번 1</summary>
    private const int HeaderLength = 8;

    /// <summary>끝 영역: 본체 온도 3 + 팬 1 + 고정값 2</summary>
    private const int FooterLength = 6;

    private const int TemperatureDigits = 3;
    private const double TemperatureScale = 10.0;

    /// <summary>허용하는 감지기 칸 너비 (실측 4자리, 문서 6자리)</summary>
    private static readonly int[] SupportedPointWidths = [4, 6];

    public FrameParseResult Parse(RawFrame frame)
    {
        ReadOnlySpan<byte> bytes = frame.Bytes;
        if (bytes.Length < 2 || bytes[0] != FrameStart || bytes[^1] != FrameEnd)
            return FrameParseResult.Invalid("( ) 로 감싸이지 않은 프레임");

        ReadOnlySpan<byte> content = bytes[1..^1];

        int comma = content.IndexOf(FieldSeparator);
        if (comma < 0)
        {
            return IsCommandResponse(content)
                ? FrameParseResult.Response(Encoding.ASCII.GetString(content))
                : FrameParseResult.Invalid("헤더 구분자(,)가 없음");
        }

        // ---- 헤더
        ReadOnlySpan<byte> header = content[..comma];
        if (header.Length < HeaderLength)
            return FrameParseResult.Invalid($"헤더가 {header.Length}자 (8자 이상이어야 함)");

        if (!TryParseDigits(header[..3], out _))
            return FrameParseResult.Invalid("CRP ID가 숫자 3자리가 아님");

        if (!TryParseDigits(header.Slice(3, 2), out int bays) || bays < 1 || bays > CrpLimits.BaysPerBoard)
            return FrameParseResult.Invalid($"헤더의 연 수가 1~{CrpLimits.BaysPerBoard} 범위가 아님");

        if (!TryParseDigits(header.Slice(5, 2), out int levels) || levels < 1 || levels > CrpLimits.MaxLevels)
            return FrameParseResult.Invalid($"헤더의 단 수가 1~{CrpLimits.MaxLevels} 범위가 아님");

        string boardId = Encoding.ASCII.GetString(header[..3]);

        // ---- 본문 / 끝 영역
        ReadOnlySpan<byte> rest = content[(comma + 1)..];
        if (rest.Length < FooterLength)
            return FrameParseResult.Invalid("끝 영역(본체 온도·팬)이 없음");

        ReadOnlySpan<byte> body = rest[..^FooterLength];
        ReadOnlySpan<byte> footer = rest[^FooterLength..];

        int pointCount = bays * levels;
        int width = body.Length / pointCount;
        if (body.Length % pointCount != 0 || Array.IndexOf(SupportedPointWidths, width) < 0)
        {
            return FrameParseResult.Invalid(
                $"감지기 칸 길이가 맞지 않음 (본문 {body.Length}자, 감지기 {bays}연×{levels}단={pointCount}개, 칸 너비는 4 또는 6이어야 함)");
        }

        var points = new List<PointReading>(pointCount);
        int skipped = 0;

        for (int i = 0; i < pointCount; i++)
        {
            ReadOnlySpan<byte> block = body.Slice(i * width, width);

            // 정렬은 길이로 확인했으므로, 숫자가 아닌 칸은 그 칸만 건너뛴다 (뒤 칸 위치는 밀리지 않음).
            if (!TryParseDigits(block[..TemperatureDigits], out int rawTemperature) || !IsDigit(block[^1]))
            {
                skipped++;
                continue;
            }

            var condition = ToCondition(block[^1] - '0');
            double? temperature = HasReliableTemperature(condition) ? rawTemperature / TemperatureScale : null;

            points.Add(new PointReading(
                Index: i,
                LocalBay: i / levels + 1,
                LocalLevel: i % levels,
                Temperature: temperature,
                Smoke: null,
                Gas: null,
                Condition: condition));
        }

        if (points.Count == 0)
            return FrameParseResult.Invalid($"감지기 {pointCount}칸을 하나도 읽지 못함");

        double? moduleTemperature = TryParseDigits(footer[..TemperatureDigits], out int rawModule)
            ? rawModule / TemperatureScale
            : null;

        return FrameParseResult.Data(new DeviceMessage(
            boardId, bays, levels, points, skipped, moduleTemperature, frame));
    }

    /// <summary>
    /// CRP 감지기 상태 코드 → 공통 상태 (Docs/설계.md 3단계 결정).
    /// </summary>
    /// <remarks>
    /// 0 정상, 1 연기 화재, 2 가스(CRP에는 가스 센서가 없지만 놓치지 않도록 화재로 처리), 3 통신오류·4 연결안됨,
    /// 5 리셋중, 6 연기센서오류·7 가스센서오류·8 저/고전압오류. 그 밖의 코드는 고장으로 처리합니다.
    /// </remarks>
    public static ReportedCondition ToCondition(int code) => code switch
    {
        0 => ReportedCondition.Normal,
        1 => ReportedCondition.SmokeDetected,
        2 => ReportedCondition.GasDetected,
        3 or 4 => ReportedCondition.Offline,
        5 => ReportedCondition.Transient,
        _ => ReportedCondition.Fault,
    };

    /// <summary>두절·고장·리셋 중인 감지기의 온도는 믿을 수 없으므로 쓰지 않는다 (보통 0이 옴).</summary>
    private static bool HasReliableTemperature(ReportedCondition condition)
        => condition is ReportedCondition.Normal or ReportedCondition.SmokeDetected or ReportedCondition.GasDetected;

    private static bool IsCommandResponse(ReadOnlySpan<byte> content)
        => content.IndexOf("RSR"u8) >= 0
        || content.IndexOf("VER"u8) >= 0
        || content.IndexOf("RST"u8) >= 0
        || content.IndexOf("FAN"u8) >= 0;

    private static bool IsDigit(byte b) => b is >= (byte)'0' and <= (byte)'9';

    private static bool TryParseDigits(ReadOnlySpan<byte> digits, out int value)
    {
        value = 0;
        if (digits.IsEmpty) return false;

        foreach (byte b in digits)
        {
            if (!IsDigit(b)) return false;
            value = value * 10 + (b - '0');
        }
        return true;
    }
}
