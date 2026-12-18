using System.Text;

namespace FireDetectionTemplate.Tests.TestSupport;

/// <summary>
/// 테스트용 CRP 프레임을 만듭니다.
/// </summary>
/// <remarks>
/// <c>( 보드ID(3) 연(2) 단(2) 순번(1) , [온도 3자리 (+가스 2자리) + 상태 1자리] × 연×단 , 본체온도(3) 팬(1) 98 )</c>
/// </remarks>
public static class CrpFrames
{
    /// <param name="point">칸 번호(0부터) → (온도×10, 상태 코드). 기본은 23.5℃ 정상</param>
    /// <param name="width">칸 너비 4(실측) 또는 6(문서)</param>
    public static string Build(
        string boardId,
        int bays,
        int levels,
        Func<int, (int RawTemperature, int Code)>? point = null,
        int width = 4,
        string footer = "250098")
    {
        point ??= _ => (235, 0);

        var sb = new StringBuilder();
        sb.Append('(').Append(boardId).Append(bays.ToString("D2")).Append(levels.ToString("D2")).Append('1').Append(',');

        for (int i = 0; i < bays * levels; i++)
        {
            var (raw, code) = point(i);
            sb.Append(raw.ToString("D3"));
            if (width == 6) sb.Append("00");
            sb.Append(code);
        }

        sb.Append(footer).Append(')');
        return sb.ToString();
    }

    public static byte[] Bytes(string text) => Encoding.ASCII.GetBytes(text);
}
