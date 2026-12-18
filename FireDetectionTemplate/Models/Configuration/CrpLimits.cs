namespace FireDetectionTemplate.Models.Configuration;

/// <summary>
/// CRP 보드 규격입니다 (보드 1개 = 최대 16연 × 16단).
/// </summary>
public static class CrpLimits
{
    /// <summary>보드 1개가 맡는 최대 연 수. 구역의 n번째 보드는 (n-1)×16+1 ~ n×16연을 맡는다.</summary>
    public const int BaysPerBoard = 16;

    /// <summary>보드 1개의 최대 단 수</summary>
    public const int MaxLevels = 16;

    /// <summary>보드 ID 자릿수 (CRP 헤더의 xxx)</summary>
    public const int BoardIdLength = 3;

    /// <summary>연 수에 필요한 보드 수</summary>
    public static int RequiredBoardCount(int bayCount)
        => bayCount <= 0 ? 0 : (bayCount + BaysPerBoard - 1) / BaysPerBoard;

    /// <summary>n번째(0부터) 보드가 맡는 연 범위 (1부터, 구역 연 수에서 잘림)</summary>
    public static (int FirstBay, int LastBay) BayRangeOfBoard(int boardIndex, int bayCount)
    {
        int first = boardIndex * BaysPerBoard + 1;
        int last = Math.Min((boardIndex + 1) * BaysPerBoard, bayCount);
        return (first, last);
    }
}
