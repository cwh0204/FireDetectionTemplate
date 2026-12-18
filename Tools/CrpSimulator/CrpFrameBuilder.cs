using System.Text;

namespace CrpSimulator;

/// <summary>감지기 칸 하나의 값입니다.</summary>
/// <param name="Temperature">℃ (0.0~99.9로 잘라 0.1℃ 단위 3자리로 보냄)</param>
/// <param name="Code">CRP 상태 코드 (0 정상, 1 연기, 2 가스, 3·4 두절, 5 리셋중, 6~8 고장)</param>
public readonly record struct SimPoint(double Temperature, int Code);

/// <summary>
/// 실제 CRP 장비와 같은 형식(감지기 칸 4자리)의 프레임을 만듭니다.
/// </summary>
/// <remarks>
/// <c>( 보드ID 3 · 연 2 · 단 2 · 순번 1 , [온도 3 + 상태 1] × (연×단) , 본체 온도 3 · 팬 1 · 98 )</c>
/// 앱의 <c>CrpFrameParser</c>가 그대로 읽을 수 있어야 하며, 테스트에서 왕복으로 확인합니다.
/// </remarks>
public static class CrpFrameBuilder
{
    public const double MaxTemperature = 99.9;

    public static string Build(string boardId, int bays, int levels, int sequence, ReadOnlySpan<SimPoint> points, double moduleTemperature = 25.0, int fan = 0)
    {
        if (boardId.Length != 3 || !boardId.All(char.IsAsciiDigit))
            throw new ArgumentException("보드 ID는 숫자 3자리여야 합니다.", nameof(boardId));
        if (points.Length != bays * levels)
            throw new ArgumentException($"칸 수({points.Length})가 연×단({bays}×{levels})과 다릅니다.", nameof(points));

        var sb = new StringBuilder(16 + points.Length * 4);
        sb.Append('(')
          .Append(boardId)
          .Append(bays.ToString("D2"))
          .Append(levels.ToString("D2"))
          .Append(Math.Abs(sequence % 10))
          .Append(',');

        foreach (var point in points)
        {
            sb.Append(ToRaw(point.Temperature).ToString("D3"))
              .Append(Math.Clamp(point.Code, 0, 9));
        }

        sb.Append(ToRaw(moduleTemperature).ToString("D3"))
          .Append(Math.Clamp(fan, 0, 9))
          .Append("98")
          .Append(')');

        return sb.ToString();
    }

    private static int ToRaw(double temperature)
        => (int)Math.Round(Math.Clamp(temperature, 0.0, MaxTemperature) * 10, MidpointRounding.AwayFromZero);
}
