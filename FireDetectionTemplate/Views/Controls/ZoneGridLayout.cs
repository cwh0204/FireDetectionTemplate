using System.Windows;
using FireDetectionTemplate.Models.Monitoring;

namespace FireDetectionTemplate.Views.Controls;

/// <summary>
/// 상태판 카드에서 연이 아주 많은 구역을 여러 줄로 접는 기준입니다 (구역 상세는 접지 않음, <see cref="ZoneGridLayout.FitRow"/>).
/// </summary>
/// <param name="BoardBays">보드 하나가 맡는 연 수. 이 경계에서만 접고, 경계마다 간격을 띄웁니다.</param>
/// <param name="BoardGap">보드 사이 간격</param>
/// <param name="BandGap">줄 사이 간격</param>
/// <param name="GoodWidth">칸이 이 너비 이상이면 더 접지 않음</param>
/// <param name="MaxTall">칸 높이는 너비의 이 배수까지만 늘림</param>
public readonly record struct ZoneGridFold(int BoardBays, double BoardGap, double BandGap, double GoodWidth, double MaxTall)
{
    /// <summary>연이 이어져 보이게 한 줄로 두고, 칸 너비가 4px도 안 될 때만 접는다. 칸은 정사각형에 가깝게 둔다.</summary>
    public static ZoneGridFold Card(int boardBays) => new(boardBays, 3, 10, 4, 1.3);
}

/// <summary>
/// 구역 격자의 칸 크기·위치 계산입니다 (그리기와 클릭 위치 계산이 같은 값을 쓰도록 분리).
/// </summary>
/// <remarks>
/// 가로가 연(왼쪽 1연), 세로가 단(맨 아래 0단, 실제 랙 모양)입니다.
/// 연이 단보다 훨씬 많아 정사각형 칸으로는 화면 아래가 비므로, 정해진 비율 안에서 칸을 세로나 가로로 늘립니다.
/// 구역 상세는 항상 한 줄이고, 온도 숫자가 안 들어가면 옆으로 스크롤합니다 (<see cref="FitRow"/>).
/// 상태판 카드는 칸이 너무 좁을 때만 보드 경계에서 접어 여러 줄로 놓습니다 (<see cref="ZoneGridFold"/>).
/// </remarks>
public readonly record struct ZoneGridLayout(int Bays, int Levels, double CellWidth, double CellHeight, double Left, double Bottom)
{
    /// <summary>칸 높이는 너비의 이 배수까지만 늘린다 (<see cref="ZoneGridFold.MaxTall"/>로 바꿀 수 있음).</summary>
    public const double MaxTall = 3.0;

    /// <summary>칸 너비는 높이의 이 배수까지만 늘린다.</summary>
    public const double MaxWide = 1.6;

    /// <summary>칸 안에 온도(정수)를 쓸 수 있는 가장 작은 칸</summary>
    public const double MinValueWidth = 14;
    public const double MinValueHeight = 14;

    /// <summary>옆으로 스크롤할 때의 칸 너비. 어차피 스크롤하므로 숫자가 편하게 읽히는 크기로 둔다.</summary>
    public const double ScrollCellWidth = 20;

    /// <summary>구역 상세의 보드 사이 간격</summary>
    private const double RowBoardGap = 6;

    /// <summary>한 줄 더 접으려면 칸이 이만큼은 더 보기 좋아져야 한다 (별 차이 없이 접히지 않게).</summary>
    private const double FoldGain = 1.15;

    /// <summary>한 줄에 놓는 연 수 (0이면 접지 않음)</summary>
    public int FoldBays { get; init; }

    public int BoardBays { get; init; }

    public double BoardGap { get; init; }

    public double Top { get; init; }

    public double BandGap { get; init; }

    public int BaysPerBand => FoldBays > 0 ? Math.Min(FoldBays, Bays) : Bays;

    public int Bands => BaysPerBand < 1 ? 0 : (Bays + BaysPerBand - 1) / BaysPerBand;

    public double GapX => GapOf(CellWidth);

    public double GapY => GapOf(CellHeight);

    /// <summary>한 줄의 칸 영역 너비 (보드 간격 포함)</summary>
    public double GridWidth => BaysPerBand * CellWidth + BoardGaps(BaysPerBand, BoardBays) * BoardGap;

    /// <summary>한 줄의 칸 영역 높이</summary>
    public double GridHeight => Levels * CellHeight;

    private double BandStride => Top + GridHeight + Bottom + BandGap;

    public Size TotalSize => new(Left + GridWidth, Bands == 0 ? 0 : Bands * BandStride - BandGap);

    /// <summary>
    /// 주어진 공간에 맞는 칸 크기와 줄 수를 정합니다.
    /// </summary>
    /// <param name="width">쓸 수 있는 너비 (무한대면 높이로만 맞춤)</param>
    /// <param name="height">쓸 수 있는 높이 (무한대면 너비로만 맞춤)</param>
    /// <param name="minCell">이보다 작아지면 공간을 넘쳐 스크롤되게 함</param>
    /// <param name="maxCell">칸이 지나치게 커지지 않게 하는 상한</param>
    /// <param name="left">왼쪽 단 번호 자리</param>
    /// <param name="bottom">아래쪽 연 번호 자리 (줄마다)</param>
    /// <param name="fold">접는 기준. null이면 항상 한 줄</param>
    public static ZoneGridLayout Fit(int bays, int levels, double width, double height, double minCell, double maxCell,
        double left = 0, double bottom = 0, ZoneGridFold? fold = null)
    {
        if (bays < 1 || levels < 1) return new ZoneGridLayout(Math.Max(bays, 0), Math.Max(levels, 0), 0, 0, left, bottom);
        if (fold is not { BoardBays: > 0 } f)
        {
            return Create(bays, levels, bays, (width - left) / bays, (height - bottom) / levels, minCell, maxCell, left, bottom, null);
        }

        int boards = (bays + f.BoardBays - 1) / f.BoardBays;
        ZoneGridLayout best = default;
        double bestScore = 0;
        int previous = 0;

        for (int count = 1; count <= boards; count++)
        {
            int foldBays = (boards + count - 1) / count * f.BoardBays;
            if (foldBays == previous) continue;
            previous = foldBays;

            int columns = Math.Min(foldBays, bays);
            int bands = (bays + columns - 1) / columns;
            double rawWidth = (width - left - BoardGaps(columns, f.BoardBays) * f.BoardGap) / columns;
            double rawHeight = (height - bands * bottom - (bands - 1) * f.BandGap) / (bands * levels);

            // 가로로 넘치는 것보다 접어서 세로로 넘치는 편이 낫다 (휠로 바로 움직일 수 있음).
            double score = rawWidth < minCell
                ? Math.Max(rawWidth, 0) * 0.001
                : Math.Min(CellSize(rawWidth, minCell, maxCell), CellSize(rawHeight, minCell, maxCell));
            if (count > 1 && score <= bestScore * FoldGain) continue;

            best = Create(bays, levels, foldBays, rawWidth, rawHeight, minCell, maxCell, left, bottom, f);
            bestScore = score;
            if (rawWidth >= f.GoodWidth) break;
        }
        return best;
    }

    /// <summary>
    /// 구역 상세: 연 수와 관계없이 한 줄로 놓습니다. 온도 숫자가 들어가면 화면에 모두 담고,
    /// 안 들어가면 칸을 줄이지 않고 <see cref="ScrollCellWidth"/>로 두어 옆으로 넘치게 합니다.
    /// </summary>
    /// <param name="canScroll">옆으로 스크롤할 수 있는 자리인지. 아니면(상태판 카드) 칸을 줄여서라도 너비에 맞춥니다.</param>
    public static ZoneGridLayout FitRow(int bays, int levels, double width, double height, double maxCell,
        int boardBays, double left, double top, double bottom, bool canScroll)
    {
        if (bays < 1 || levels < 1) return new ZoneGridLayout(Math.Max(bays, 0), Math.Max(levels, 0), 0, 0, left, bottom);

        double cellWidth = CellSize((width - left - BoardGaps(bays, boardBays) * RowBoardGap) / bays, 2, maxCell);
        if (canScroll && HalfPixel(cellWidth) < MinValueWidth) cellWidth = ScrollCellWidth;
        double cellHeight = CellSize((height - top - bottom) / levels, MinValueHeight, maxCell);
        return new ZoneGridLayout(bays, levels,
            HalfPixel(Math.Min(cellWidth, cellHeight * MaxWide)),
            HalfPixel(Math.Max(Math.Min(cellHeight, cellWidth * MaxTall), Math.Min(MinValueHeight, cellHeight))),
            left, bottom)
        {
            BoardBays = boardBays,
            BoardGap = RowBoardGap,
            Top = top,
        };
    }

    private static ZoneGridLayout Create(int bays, int levels, int foldBays, double rawWidth, double rawHeight,
        double minCell, double maxCell, double left, double bottom, ZoneGridFold? fold)
    {
        double cellWidth = CellSize(rawWidth, minCell, maxCell);
        double cellHeight = CellSize(rawHeight, minCell, maxCell);
        return new ZoneGridLayout(bays, levels,
            HalfPixel(Math.Min(cellWidth, cellHeight * MaxWide)),
            HalfPixel(Math.Min(cellHeight, cellWidth * (fold?.MaxTall ?? MaxTall))),
            left, bottom)
        {
            FoldBays = foldBays,
            BoardBays = fold?.BoardBays ?? 0,
            BoardGap = fold?.BoardGap ?? 0,
            BandGap = fold?.BandGap ?? 0,
        };
    }

    private static double CellSize(double raw, double min, double max)
        => double.IsNaN(raw) || double.IsInfinity(raw) ? max : Math.Clamp(raw, min, max);

    /// <summary>0.5px 단위로 내림 (칸 너비가 들쭉날쭉해 보이지 않게)</summary>
    private static double HalfPixel(double value) => Math.Floor(value * 2) / 2;

    private static double GapOf(double cell) => cell >= 8 ? 2 : cell >= 3 ? 1 : 0;

    private static int BoardGaps(int columns, int boardBays) => boardBays > 0 ? (columns - 1) / boardBays : 0;

    /// <summary>연이 놓인 줄 (0부터, 위에서 아래로)</summary>
    public int BandOf(int bay) => (bay - 1) / BaysPerBand;

    /// <summary>줄의 칸 영역 위쪽 위치 (보드 번호 자리 아래)</summary>
    public double BandTop(int band) => band * BandStride + Top;

    private double ColumnLeft(int column) => Left + column * CellWidth + (BoardBays > 0 ? column / BoardBays * BoardGap : 0);

    /// <summary>칸이 그려질 사각형 (간격 제외). 경계가 흐려지지 않게 정수 위치에 맞춥니다.</summary>
    public Rect CellRect(int bay, int level)
    {
        int column = (bay - 1) % BaysPerBand;
        return RangeRect(BandOf(bay), column, column, level, level);
    }

    /// <summary>여러 칸을 덮는 사각형 (끝 간격 제외). 줄이 나뉘면 연이 더 많이 들어간 줄의 부분만 돌려줍니다.</summary>
    public Rect CellsRect(int firstBay, int lastBay, int firstLevel, int lastLevel)
    {
        int bestBand = BandOf(firstBay), from = firstBay, to = 0;
        for (int band = BandOf(firstBay); band <= BandOf(lastBay); band++)
        {
            int first = Math.Max(firstBay, band * BaysPerBand + 1);
            int last = Math.Min(lastBay, (band + 1) * BaysPerBand);
            if (to != 0 && last - first <= to - from) continue;
            (bestBand, from, to) = (band, first, last);
        }
        return RangeRect(bestBand, (from - 1) % BaysPerBand, (to - 1) % BaysPerBand, firstLevel, lastLevel);
    }

    private Rect RangeRect(int band, int firstColumn, int lastColumn, int firstLevel, int lastLevel)
    {
        double top = BandTop(band);
        double x0 = Math.Round(ColumnLeft(firstColumn));
        double x1 = Math.Round(ColumnLeft(lastColumn) + CellWidth) - GapX;
        double y0 = Math.Round(top + (Levels - 1 - lastLevel) * CellHeight);
        double y1 = Math.Round(top + (Levels - firstLevel) * CellHeight) - GapY;
        return new Rect(x0, y0, Math.Max(x1 - x0, 0.5), Math.Max(y1 - y0, 0.5));
    }

    /// <summary>
    /// 위치에 있는 칸을 찾습니다. 칸·보드 사이 간격은 왼쪽·위 칸으로 봅니다.
    /// </summary>
    /// <returns>칸 인덱스 ((연-1) × 단 수 + 단). 격자 밖이면 -1.</returns>
    public int HitTest(Point point)
    {
        if (CellWidth <= 0 || CellHeight <= 0) return -1;
        double x = point.X - Left;
        if (x < 0 || x >= GridWidth || point.Y < 0) return -1;

        int band = (int)(point.Y / BandStride);
        double y = point.Y - BandTop(band);
        if (band >= Bands || y < 0 || y >= GridHeight) return -1;

        int column;
        if (BoardBays > 0)
        {
            double boardStride = BoardBays * CellWidth + BoardGap;
            int board = (int)(x / boardStride);
            column = board * BoardBays + Math.Min((int)((x - board * boardStride) / CellWidth), BoardBays - 1);
        }
        else
        {
            column = (int)(x / CellWidth);
        }

        int bay = band * BaysPerBand + column + 1;
        if (column >= BaysPerBand || bay > Bays) return -1;
        return (bay - 1) * Levels + Levels - 1 - (int)(y / CellHeight);
    }

    /// <summary>
    /// 칸 안에 두 글자 원인("연기")을 쓰는 방법. 옆으로 쓰면 너무 작아지는 좁은 칸에는 세로로 세워 쓰고, 그래도 안 되면 첫 글자만 씁니다.
    /// </summary>
    public static (string Text, double FontSize) FitCause(string cause, double width, double height, double maxFontSize)
    {
        const double minFontSize = 9;
        const double lineHeight = 1.35;
        double row = Math.Min(maxFontSize, (width - 2) / cause.Length); // 한글은 글자 너비가 글자 크기와 거의 같음
        if (row >= minFontSize) return (cause, row);

        double column = Math.Min(Math.Min(maxFontSize, width - 3), (height - 2) / (cause.Length * lineHeight));
        return column >= minFontSize
            ? (string.Join('\n', cause.ToCharArray()), column)
            : (cause[..1], Math.Max(Math.Min(maxFontSize, width - 3), 1));
    }

    /// <summary>선택한 칸에서 옆으로 옮긴 칸. 격자 끝이면 그대로, 선택이 없으면 1연 0단.</summary>
    public int Move(int index, int bays, int levels)
    {
        if (Bays < 1 || Levels < 1) return -1;
        if (index < 0 || index >= Bays * Levels) return 0;
        int bay = Math.Clamp(index / Levels + bays, 0, Bays - 1);
        int level = Math.Clamp(index % Levels + levels, 0, Levels - 1);
        return bay * Levels + level;
    }

    /// <summary>
    /// 보이는 가로 범위 밖에 있는 칸을 셉니다 (칸 가운데 기준). 가장 가까운 칸도 함께 돌려줍니다 (없으면 -1).
    /// </summary>
    public (int Before, int NearestBefore, int After, int NearestAfter) CountOutside(
        ReadOnlySpan<DetectorCellView> cells, DetectorStatus status, double left, double right)
    {
        int before = 0, nearestBefore = -1, after = 0, nearestAfter = -1;
        for (int i = 0; i < cells.Length; i++)
        {
            if (cells[i].Status != status) continue;
            var rect = CellRect(i / Levels + 1, i % Levels);
            double center = rect.X + rect.Width / 2;
            if (center < left)
            {
                before++;
                nearestBefore = i; // 연 순서라 마지막이 가장 가까움
            }
            else if (center > right)
            {
                after++;
                if (nearestAfter < 0) nearestAfter = i;
            }
        }
        return (before, nearestBefore, after, nearestAfter);
    }

    /// <summary>연 번호를 몇 연마다 쓸지 (번호끼리 <paramref name="minSpacing"/> 이상 떨어지게 1·5·10·20… 중에서). 1연 번호는 항상 씁니다.</summary>
    public int BayLabelStep(double minSpacing)
    {
        if (CellWidth <= 0) return int.MaxValue;
        foreach (int step in (ReadOnlySpan<int>)[1, 5, 10, 20, 50, 100, 200, 500])
        {
            if (step * CellWidth >= minSpacing) return step;
        }
        return 1000;
    }

    /// <summary>
    /// 위치 표시 글상자를 놓을 자리를 찾습니다. 칸의 오른쪽 → 왼쪽 → 위 → 아래 순서로, 격자 안이고 다른 표시와 겹치지 않는 곳입니다.
    /// </summary>
    /// <returns>놓을 자리가 없으면 null</returns>
    public static Rect? PlaceLabel(Rect target, Size label, Rect bounds, IReadOnlyList<Rect> occupied)
    {
        const double gap = 6;
        double centerX = Math.Clamp(target.X + (target.Width - label.Width) / 2, bounds.Left, Math.Max(bounds.Left, bounds.Right - label.Width));
        double centerY = Math.Clamp(target.Y + (target.Height - label.Height) / 2, bounds.Top, Math.Max(bounds.Top, bounds.Bottom - label.Height));
        ReadOnlySpan<Point> candidates =
        [
            new(target.Right + gap, centerY),
            new(target.Left - gap - label.Width, centerY),
            new(centerX, target.Top - gap - label.Height),
            new(centerX, target.Bottom + gap),
        ];

        foreach (var point in candidates)
        {
            var rect = new Rect(new Point(Math.Round(point.X), Math.Round(point.Y)), label);
            if (rect.Left < bounds.Left || rect.Top < bounds.Top || rect.Right > bounds.Right || rect.Bottom > bounds.Bottom) continue;
            if (occupied.Any(o => o.IntersectsWith(rect))) continue;
            return rect;
        }
        return null;
    }
}