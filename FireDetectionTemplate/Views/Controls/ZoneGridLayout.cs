using System.Windows;

namespace FireDetectionTemplate.Views.Controls;

/// <summary>
/// 구역 격자의 칸 크기·위치 계산입니다 (그리기와 클릭 위치 계산이 같은 값을 쓰도록 분리).
/// </summary>
/// <remarks>
/// 가로가 연(왼쪽 1연), 세로가 단(맨 아래 0단, 실제 랙 모양)입니다. 칸은 정사각형입니다.
/// </remarks>
public readonly record struct ZoneGridLayout(int Bays, int Levels, double Cell, double Left, double Bottom)
{
    /// <summary>칸 사이 간격 (칸 크기에 포함)</summary>
    public double Gap => Cell >= 8 ? 2 : Cell >= 4 ? 1 : 0;

    public double GridWidth => Bays * Cell;

    public double GridHeight => Levels * Cell;

    public Size TotalSize => new(Left + GridWidth, GridHeight + Bottom);

    /// <summary>
    /// 주어진 공간에 맞는 칸 크기를 정합니다.
    /// </summary>
    /// <param name="width">쓸 수 있는 너비 (무한대면 높이로만 맞춤)</param>
    /// <param name="height">쓸 수 있는 높이 (무한대면 너비로만 맞춤)</param>
    /// <param name="minCell">이보다 작아지면 공간을 넘쳐 스크롤되게 함</param>
    /// <param name="maxCell">칸이 지나치게 커지지 않게 하는 상한</param>
    /// <param name="left">왼쪽 단 번호 자리</param>
    /// <param name="bottom">아래쪽 연 번호 자리</param>
    public static ZoneGridLayout Fit(int bays, int levels, double width, double height, double minCell, double maxCell, double left = 0, double bottom = 0)
    {
        if (bays < 1 || levels < 1) return new ZoneGridLayout(Math.Max(bays, 0), Math.Max(levels, 0), 0, left, bottom);

        double byWidth = double.IsInfinity(width) || double.IsNaN(width) ? double.PositiveInfinity : (width - left) / bays;
        double byHeight = double.IsInfinity(height) || double.IsNaN(height) ? double.PositiveInfinity : (height - bottom) / levels;
        double cell = Math.Min(byWidth, byHeight);
        if (double.IsInfinity(cell)) cell = maxCell;

        cell = Math.Clamp(cell, minCell, maxCell);
        cell = Math.Floor(cell * 2) / 2; // 0.5px 단위로 맞춰 칸 경계가 흐려지지 않게
        return new ZoneGridLayout(bays, levels, cell, left, bottom);
    }

    /// <summary>칸이 그려질 사각형 (간격 제외)</summary>
    public Rect CellRect(int bay, int level)
    {
        double x = Left + (bay - 1) * Cell;
        double y = (Levels - 1 - level) * Cell;
        double size = Math.Max(Cell - Gap, 0.5);
        return new Rect(x, y, size, size);
    }

    /// <summary>
    /// 위치에 있는 칸을 찾습니다. 칸 사이 간격은 왼쪽·위 칸으로 봅니다.
    /// </summary>
    /// <returns>칸 인덱스 ((연-1) × 단 수 + 단). 격자 밖이면 -1.</returns>
    public int HitTest(Point point)
    {
        if (Cell <= 0) return -1;
        double x = point.X - Left;
        double y = point.Y;
        if (x < 0 || y < 0 || x >= GridWidth || y >= GridHeight) return -1;

        int bay = (int)(x / Cell) + 1;
        int level = Levels - 1 - (int)(y / Cell);
        return (bay - 1) * Levels + level;
    }

    /// <summary>연 번호를 몇 연마다 쓸지 (번호끼리 <paramref name="minSpacing"/> 이상 떨어지게 1·5·10·20… 중에서). 1연 번호는 항상 씁니다.</summary>
    public int BayLabelStep(double minSpacing)
    {
        if (Cell <= 0) return int.MaxValue;
        foreach (int step in (ReadOnlySpan<int>)[1, 5, 10, 20, 50, 100, 200, 500])
        {
            if (step * Cell >= minSpacing) return step;
        }
        return 1000;
    }
}
