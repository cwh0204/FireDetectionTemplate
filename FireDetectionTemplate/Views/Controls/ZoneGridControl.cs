using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.ViewModels.Monitoring;

namespace FireDetectionTemplate.Views.Controls;

/// <summary>
/// 구역 하나의 감지기 격자를 직접 그리는 컨트롤입니다 (칸마다 컨트롤을 만들지 않음, Docs/설계.md 6절).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ShowDetails"/>가 false면 상태판 카드용 축소 격자(색과 이상 위치 표시), true면 구역 상세용(번호·온도·칸 선택)입니다.
/// 정상 칸은 밝은 초록, 이상 칸은 진한 색으로 그리고 화재·주의 칸은 조금 크게 그려 수백 칸 사이에서도 눈에 띄게 합니다.
/// </para>
/// <para>
/// 구역 상세는 항상 한 줄로 그리고, 온도 숫자가 안 들어가면 옆으로 스크롤합니다. 화면 밖의 화재·주의는 가장자리에 표시합니다.
/// 스크롤 안에 두면 쓸 수 있는 크기가 무한대로 들어오므로, <see cref="ViewportWidth"/>·<see cref="ViewportHeight"/>에 스크롤 영역 크기를 바인딩합니다.
/// </para>
/// </remarks>
public sealed class ZoneGridControl : FrameworkElement
{
    private const double LevelLabelWidth = 30;
    private const double BayLabelHeight = 20;
    private const double BoardLabelHeight = 26;
    private const double CalloutFontSize = 13.5;

    private static readonly Typeface LabelTypeface = new(new FontFamily("Pretendard, Malgun Gothic, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface ValueTypeface = new(new FontFamily("Pretendard, Malgun Gothic, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface StrongTypeface = new(new FontFamily("Pretendard, Malgun Gothic, Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    private readonly ToolTip _tip = new() { Placement = PlacementMode.Relative };
    private ZoneGridLayout _layout;
    private int _hoverIndex = -1;

    /// <summary>화면 밖 화재·주의 표시의 자리와, 누르면 선택할 칸</summary>
    private readonly List<(Rect Rect, int Index)> _edgeHints = [];

    public ZoneGridControl()
    {
        _tip.PlacementTarget = this;
        Unloaded += (_, _) => HideTip();
        IsVisibleChanged += (_, _) =>
        {
            HideTip();
            TakeFocus();
        };
        FocusVisualStyle = null;
    }

    public static readonly DependencyProperty ZoneProperty = DependencyProperty.Register(
        nameof(Zone), typeof(ZoneMonitorViewModel), typeof(ZoneGridControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender,
            static (d, _) => ((ZoneGridControl)d).TakeFocus()));

    /// <summary>바뀔 때마다 다시 그림 (<see cref="ZoneMonitorViewModel.RenderVersion"/>에 바인딩)</summary>
    public static readonly DependencyProperty RenderVersionProperty = DependencyProperty.Register(
        nameof(RenderVersion), typeof(int), typeof(ZoneGridControl),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender,
            static (d, _) => ((ZoneGridControl)d).UpdateTip()));

    public static readonly DependencyProperty ShowDetailsProperty = DependencyProperty.Register(
        nameof(ShowDetails), typeof(bool), typeof(ZoneGridControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SelectedIndexProperty = DependencyProperty.Register(
        nameof(SelectedIndex), typeof(int), typeof(ZoneGridControl),
        new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            static (d, _) => ((ZoneGridControl)d).ScrollToSelected()));

    public static readonly DependencyProperty ViewportWidthProperty = DependencyProperty.Register(
        nameof(ViewportWidth), typeof(double), typeof(ZoneGridControl),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ViewportHeightProperty = DependencyProperty.Register(
        nameof(ViewportHeight), typeof(double), typeof(ZoneGridControl),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>옆으로 스크롤한 거리 (ScrollViewer.HorizontalOffset에 바인딩). 단 번호와 화면 밖 표시를 보이는 자리에 그리는 데 씁니다.</summary>
    public static readonly DependencyProperty ScrollOffsetProperty = DependencyProperty.Register(
        nameof(ScrollOffset), typeof(double), typeof(ZoneGridControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>범위 전체를 테두리로 표시할 보드 (0부터, 없으면 -1)</summary>
    public static readonly DependencyProperty HighlightedBoardProperty = DependencyProperty.Register(
        nameof(HighlightedBoard), typeof(int), typeof(ZoneGridControl),
        new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender,
            static (d, _) => ((ZoneGridControl)d).ScrollToSelected()));

    public static readonly DependencyProperty MinCellSizeProperty = DependencyProperty.Register(
        nameof(MinCellSize), typeof(double), typeof(ZoneGridControl),
        new FrameworkPropertyMetadata(2.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty MaxCellSizeProperty = DependencyProperty.Register(
        nameof(MaxCellSize), typeof(double), typeof(ZoneGridControl),
        new FrameworkPropertyMetadata(64.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>칸을 누르면 선택 대신 실행할 명령 (매개변수 <see cref="ZoneCell"/>). 상태판에서 구역 상세를 열 때 씁니다.</summary>
    public static readonly DependencyProperty CellCommandProperty = DependencyProperty.Register(
        nameof(CellCommand), typeof(ICommand), typeof(ZoneGridControl));

    public ICommand? CellCommand
    {
        get => (ICommand?)GetValue(CellCommandProperty);
        set => SetValue(CellCommandProperty, value);
    }

    public ZoneMonitorViewModel? Zone
    {
        get => (ZoneMonitorViewModel?)GetValue(ZoneProperty);
        set => SetValue(ZoneProperty, value);
    }

    public int RenderVersion
    {
        get => (int)GetValue(RenderVersionProperty);
        set => SetValue(RenderVersionProperty, value);
    }

    public bool ShowDetails
    {
        get => (bool)GetValue(ShowDetailsProperty);
        set => SetValue(ShowDetailsProperty, value);
    }

    /// <summary>선택한 칸 인덱스 (없으면 -1). <see cref="ShowDetails"/>일 때 클릭으로 바뀝니다.</summary>
    public int SelectedIndex
    {
        get => (int)GetValue(SelectedIndexProperty);
        set => SetValue(SelectedIndexProperty, value);
    }

    public double ViewportWidth
    {
        get => (double)GetValue(ViewportWidthProperty);
        set => SetValue(ViewportWidthProperty, value);
    }

    public double ViewportHeight
    {
        get => (double)GetValue(ViewportHeightProperty);
        set => SetValue(ViewportHeightProperty, value);
    }

    public double ScrollOffset
    {
        get => (double)GetValue(ScrollOffsetProperty);
        set => SetValue(ScrollOffsetProperty, value);
    }

    public int HighlightedBoard
    {
        get => (int)GetValue(HighlightedBoardProperty);
        set => SetValue(HighlightedBoardProperty, value);
    }

    public double MinCellSize
    {
        get => (double)GetValue(MinCellSizeProperty);
        set => SetValue(MinCellSizeProperty, value);
    }

    public double MaxCellSize
    {
        get => (double)GetValue(MaxCellSizeProperty);
        set => SetValue(MaxCellSizeProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var zone = Zone;
        if (zone == null) return default;

        double width = double.IsInfinity(availableSize.Width) && !double.IsNaN(ViewportWidth) ? ViewportWidth : availableSize.Width;
        double height = double.IsInfinity(availableSize.Height) && !double.IsNaN(ViewportHeight) ? ViewportHeight : availableSize.Height;
        _layout = ShowDetails
            ? ZoneGridLayout.FitRow(zone.BayCount, zone.LevelCount, width, height, MaxCellSize, CrpLimits.BaysPerBoard,
                LevelLabelWidth, BoardLabelHeight, BayLabelHeight, canScroll: double.IsInfinity(availableSize.Width))
            : ZoneGridLayout.Fit(zone.BayCount, zone.LevelCount, width, height, MinCellSize, MaxCellSize,
                fold: ZoneGridFold.Card(CrpLimits.BaysPerBoard));
        return _layout.TotalSize;
    }

    /// <summary>구역 상세에서 방향키를 바로 쓸 수 있게 한다. 위치 찾기에 입력 중이면 빼앗지 않는다.</summary>
    private void TakeFocus()
    {
        if (!ShowDetails || CellCommand != null) return;
        Focusable = true;
        Dispatcher.InvokeAsync(() =>
        {
            if (IsVisible && Keyboard.FocusedElement is not TextBoxBase) Focus();
        }, DispatcherPriority.Input);
    }

    /// <summary>방향키로 옆 칸을 고른다 (위 = 높은 단).</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || !ShowDetails || CellCommand != null || Keyboard.Modifiers != ModifierKeys.None) return;

        var (bays, levels) = e.Key switch
        {
            Key.Left => (-1, 0),
            Key.Right => (1, 0),
            Key.Up => (0, 1),
            Key.Down => (0, -1),
            _ => (0, 0),
        };
        if (bays == 0 && levels == 0) return;
        SetCurrentValue(SelectedIndexProperty, _layout.Move(SelectedIndex, bays, levels));
        e.Handled = true;
    }

    /// <summary>옆으로만 넘칠 때는 휠로 옆으로 움직인다 (세로로도 넘치면 Shift+휠).</summary>
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (e.Handled || !ShowDetails || FindScrollViewer() is not { ScrollableWidth: > 0 } scroll) return;
        if (scroll.ScrollableHeight > 0 && Keyboard.Modifiers != ModifierKeys.Shift) return;
        scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    private ScrollViewer? FindScrollViewer()
    {
        for (DependencyObject? d = VisualTreeHelper.GetParent(this); d != null; d = VisualTreeHelper.GetParent(d))
            if (d is ScrollViewer scroll) return scroll;
        return null;
    }

    /// <summary>목록에서 고른 칸(또는 보드)이 스크롤 밖에 있으면 보이게 옮긴다 (배치가 끝난 뒤).</summary>
    private void ScrollToSelected()
    {
        TakeFocus();
        if (!ShowDetails || SelectedIndex < 0) return;
        Dispatcher.InvokeAsync(() =>
        {
            int index = SelectedIndex;
            if (index < 0 || index >= _layout.Bays * _layout.Levels) return;
            var rect = _layout.CellRect(index / _layout.Levels + 1, index % _layout.Levels);
            if (HighlightedBoard >= 0 && BoardRect(_layout, HighlightedBoard) is { } board) rect = board;
            // 왼쪽 단 번호와 가장자리 표시에 가리지 않게 여유를 둔다.
            rect.Inflate(_layout.CellWidth * 2 + (ScrollOffset > 0 || _layout.TotalSize.Width > ViewportWidth ? LevelLabelWidth : 0), _layout.CellHeight * 2);
            BringIntoView(rect);
        }, DispatcherPriority.Loaded);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!ShowDetails) return;

        var point = e.GetPosition(this);
        int index = _layout.HitTest(point);
        foreach (var hint in _edgeHints)
            if (hint.Rect.Contains(point)) index = hint.Index;
        if (index >= 0)
        {
            TakeFocus();
            if (CellCommand is { } command && Zone is { } zone) command.Execute(new ZoneCell(zone, index));
            else SetCurrentValue(SelectedIndexProperty, index);
            e.Handled = true;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int index = _layout.HitTest(e.GetPosition(this));
        if (index == _hoverIndex) return;
        _hoverIndex = index;
        UpdateTip();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        HideTip();
    }

    private void HideTip()
    {
        _hoverIndex = -1;
        _tip.IsOpen = false;
    }

    /// <summary>마우스가 있는 칸의 위치·온도·상태를 바로 보여 준다. 값이 바뀌면 함께 바뀐다.</summary>
    private void UpdateTip()
    {
        int index = _hoverIndex;
        if (Zone is not { } zone || index < 0 || index >= zone.Cells.Length || zone.Cells.Length != _layout.Bays * _layout.Levels)
        {
            _tip.IsOpen = false;
            return;
        }

        var rect = _layout.CellRect(index / _layout.Levels + 1, index % _layout.Levels);
        _tip.Content = ZoneMonitorViewModel.CellText(zone.Cells[index]);
        _tip.HorizontalOffset = rect.Right + 10;
        _tip.VerticalOffset = rect.Bottom + 10;
        _tip.IsOpen = true;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var zone = Zone;
        if (zone == null || _layout.CellWidth <= 0) return;

        var layout = _layout;
        var cells = zone.Cells;
        if (cells.Length != layout.Bays * layout.Levels) return; // 크기 변경 직후 (다음 측정에서 맞춰짐)

        var palette = Palette.From(this);
        bool details = ShowDetails;
        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // 칸 사이 간격도 클릭되도록 바탕을 채운다.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(layout.TotalSize));

        // 칸 안 온도: 칸이 넓으면 소수 첫째 자리까지, 좁으면 정수만, 더 좁으면 생략
        double cellWidth = layout.CellWidth;
        int valueMode = !details || layout.CellHeight < ZoneGridLayout.MinValueHeight ? 0 : cellWidth >= 32 ? 2 : cellWidth >= ZoneGridLayout.MinValueWidth ? 1 : 0;
        double maxFontSize = Math.Min(14, layout.CellHeight * 0.7);
        var values = new Dictionary<(string, Brush), FormattedText>(); // 같은 온도가 많으므로 한 번 만든 글자를 다시 쓴다

        // 정상 칸을 먼저 그리고, 조금 크게 그리는 이상 칸을 위에 그린다.
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < cells.Length; i++)
            {
                var cell = cells[i];
                bool emphasized = cell.Status is DetectorStatus.Alarm or DetectorStatus.Warning;
                if (emphasized != (pass == 1)) continue;

                var rect = layout.CellRect(i / layout.Levels + 1, i % layout.Levels);
                if (emphasized) rect.Inflate(layout.GapX, layout.GapY);
                DrawCell(dc, palette, cell, rect, zone.BlinkOn);

                if (valueMode > 0 && ZoneMonitorViewModel.CellValue(cell, valueMode == 2) is { } text)
                {
                    var brush = cell.Status switch
                    {
                        DetectorStatus.Normal => palette.TextSecondary,
                        DetectorStatus.Warning => palette.TextDark,
                        DetectorStatus.Alarm when !zone.BlinkOn => palette.TextDark,
                        _ => Brushes.White,
                    };
                    if (!values.TryGetValue((text, brush), out var formatted))
                    {
                        var typeface = cell.Status == DetectorStatus.Normal ? ValueTypeface : StrongTypeface;
                        var (shown, fontSize) = ZoneMonitorViewModel.CellCause(cell) is { } cause
                            ? ZoneGridLayout.FitCause(cause, rect.Width, rect.Height, maxFontSize)
                            : (text, maxFontSize);
                        values[(text, brush)] = formatted = new FormattedText(shown, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, fontSize, brush, pixelsPerDip);
                        double room = rect.Width - (emphasized ? 1 : 0);
                        if (formatted.Width > room) formatted.SetFontSize(fontSize * room / formatted.Width); // 세 자리 온도도 옆 칸을 덮지 않게
                    }
                    dc.DrawText(formatted, new Point(rect.X + (rect.Width - formatted.Width) / 2, rect.Y + (rect.Height - formatted.Height) / 2));
                }
            }
        }

        if (details && BoardRect(layout, HighlightedBoard) is { } boardRect)
        {
            boardRect.Inflate(2, 2);
            dc.DrawRectangle(null, palette.SelectionPen, boardRect);
        }

        int selected = SelectedIndex;
        if (details && selected >= 0 && selected < cells.Length)
        {
            var rect = layout.CellRect(selected / layout.Levels + 1, selected % layout.Levels);
            rect.Inflate(1.5, 1.5);
            dc.DrawRectangle(null, palette.SelectionPen, rect);
        }

        _edgeHints.Clear();
        if (details)
        {
            DrawLabels(dc, layout, palette, zone.Config.BoardIds, ScrollOffset, pixelsPerDip);
            DrawEdgeHints(dc, layout, palette, cells, pixelsPerDip);
        }
        if (valueMode == 0) DrawCallouts(dc, layout, palette, zone.Callouts, pixelsPerDip);
    }

    /// <summary>이상 칸 옆에 위치와 값을 적는다. 자리가 없으면 급하지 않은 것부터 생략한다 (목록에는 모두 나옴).</summary>
    private static void DrawCallouts(DrawingContext dc, ZoneGridLayout layout, Palette palette, IReadOnlyList<ZoneCallout> callouts, double pixelsPerDip)
    {
        const int maxCallouts = 12;
        var bounds = new Rect(layout.TotalSize);
        var occupied = new List<Rect>(callouts.Count);

        // 화재·주의 칸은 다른 표시로 덮지 않는다.
        foreach (var c in callouts)
        {
            if (c.Status is DetectorStatus.Alarm or DetectorStatus.Warning && c.Count <= 4)
                occupied.Add(layout.CellsRect(c.FirstBay, c.LastBay, c.FirstLevel, c.LastLevel));
        }

        foreach (var c in callouts.Take(maxCallouts))
        {
            var target = layout.CellsRect(c.FirstBay, c.LastBay, c.FirstLevel, c.LastLevel);
            var (text, size) = CalloutText(c.Text);

            // 보드가 좁으면 두 줄로 써서 그 보드 안에 넣는다 (옆 보드를 가리지 않게).
            if (target.Width < size.Width && c.Text.LastIndexOf(' ') is > 0 and var space)
            {
                var (narrowText, narrowSize) = CalloutText($"{c.Text[..space]}\n{c.Text[(space + 1)..]}");
                if (target.Width >= narrowSize.Width && target.Height >= narrowSize.Height) (text, size) = (narrowText, narrowSize);
            }

            Rect? place;
            if (target.Width >= size.Width && target.Height >= size.Height)
            {
                // 넓은 덩어리는 가운데에
                var inside = new Rect(new Point(Math.Round(target.X + (target.Width - size.Width) / 2), Math.Round(target.Y + (target.Height - size.Height) / 2)), size);
                place = occupied.Any(o => o.IntersectsWith(inside)) ? null : inside;
            }
            else
            {
                place = ZoneGridLayout.PlaceLabel(target, size, bounds, occupied);
            }

            if (place is not { } rect) continue;
            occupied.Add(rect);
            dc.DrawRoundedRectangle(palette.FillOf(c.Status), palette.CalloutPen, rect, 4, 4);
            dc.DrawText(text, new Point(rect.X + rect.Width / 2, rect.Y + 4));

            (FormattedText, Size) CalloutText(string value)
            {
                var formatted = new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, StrongTypeface, CalloutFontSize,
                    c.Status == DetectorStatus.Warning ? palette.TextDark : Brushes.White, pixelsPerDip) { TextAlignment = TextAlignment.Center };
                return (formatted, new Size(Math.Ceiling(formatted.Width) + 12, Math.Ceiling(formatted.Height) + 8));
            }
        }
    }

    private static void DrawCell(DrawingContext dc, Palette palette, DetectorCellView cell, Rect rect, bool blinkOn)
    {
        switch (cell.Status)
        {
            case DetectorStatus.Unknown:
                rect.Inflate(-0.5, -0.5);
                dc.DrawRectangle(palette.UnknownFill, palette.UnknownPen, rect);
                return;
            case DetectorStatus.Alarm when !blinkOn:
                rect.Inflate(-0.75, -0.75);
                dc.DrawRectangle(palette.AlarmDimFill, palette.AlarmPen, rect);
                break;
            default:
                dc.DrawRectangle(palette.FillOf(cell.Status), null, rect);
                break;
        }

        // 장비 통신이 끊겼는데 화재로 남아 있는 칸: 값이 오래됐다는 빗금
        if (cell.DeviceOffline && cell.Status == DetectorStatus.Alarm && rect.Width >= 4)
        {
            dc.PushClip(new RectangleGeometry(rect));
            double step = Math.Max(rect.Width / 3, 3);
            for (double d = step; d < rect.Width * 2; d += step)
            {
                dc.DrawLine(palette.HatchPen, new Point(rect.X + d, rect.Y), new Point(rect.X + d - rect.Height, rect.Bottom));
            }
            dc.Pop();
        }
    }

    /// <summary>보드가 맡는 칸 전체. 없는 보드면 null</summary>
    private static Rect? BoardRect(ZoneGridLayout layout, int board)
    {
        int first = board * layout.BoardBays + 1;
        return board < 0 || layout.BoardBays < 1 || first > layout.Bays
            ? null
            : layout.CellsRect(first, Math.Min(layout.Bays, first + layout.BoardBays - 1), 0, layout.Levels - 1);
    }

    /// <summary>옆으로 스크롤해 안 보이는 화재·주의 수를 그쪽 가장자리에 적는다 (놓치지 않게). 보이는 칸을 덮지 않게 보드 번호 줄에 그린다. 누르면 가장 가까운 칸으로 간다.</summary>
    private void DrawEdgeHints(DrawingContext dc, ZoneGridLayout layout, Palette palette, DetectorCellView[] cells, double pixelsPerDip)
    {
        if (double.IsNaN(ViewportWidth) || layout.TotalSize.Width <= ViewportWidth) return;

        double left = ScrollOffset, right = Math.Min(ScrollOffset + ViewportWidth, layout.TotalSize.Width);
        double leftX = left + layout.Left, rightX = right;
        foreach (var status in (ReadOnlySpan<DetectorStatus>)[DetectorStatus.Alarm, DetectorStatus.Warning])
        {
            var hidden = layout.CountOutside(cells, status, left + layout.Left, right);
            if (hidden.Before > 0) leftX = Draw($"◀ {StatusNames.Of(status)} {hidden.Before:N0}", hidden.NearestBefore, true, leftX) + 4;
            if (hidden.After > 0) rightX = Draw($"{StatusNames.Of(status)} {hidden.After:N0} ▶", hidden.NearestAfter, false, rightX) - 4;

            double Draw(string value, int index, bool atLeft, double x)
            {
                var text = new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, StrongTypeface, 14,
                    status == DetectorStatus.Warning ? palette.TextDark : Brushes.White, pixelsPerDip);
                double width = Math.Ceiling(text.Width) + 16;
                var rect = new Rect(Math.Round(atLeft ? x : x - width), 0, width, layout.Top - 3);
                dc.DrawRoundedRectangle(palette.FillOf(status), palette.CalloutPen, rect, 4, 4);
                dc.DrawText(text, new Point(rect.X + 8, rect.Y + (rect.Height - text.Height) / 2));
                _edgeHints.Add((rect, index));
                return atLeft ? rect.Right : rect.Left;
            }
        }
    }

    private static void DrawLabels(DrawingContext dc, ZoneGridLayout layout, Palette palette, IReadOnlyList<string> boardIds, double scrollOffset, double pixelsPerDip)
    {
        const double fontSize = 13;
        const double minSpacing = 28;

        int levelStep = layout.CellHeight >= 16 ? 1 : 2;
        int bayStep = layout.BayLabelStep(minSpacing);
        for (int band = 0; band < layout.Bands; band++)
        {
            int firstBay = band * layout.BaysPerBand + 1;
            int lastBay = Math.Min(layout.Bays, firstBay + layout.BaysPerBand - 1);

            // 단 번호는 옆으로 스크롤해도 왼쪽에 남긴다 (아래에서 칸·연 번호를 그린 뒤 덮어 그림).
            // 줄의 첫 연은 항상 쓰고, 바로 옆 번호는 겹치면 뺀다.
            for (int bay = firstBay; bay <= lastBay; bay++)
            {
                if (bay != firstBay && (bay % bayStep != 0 || (bay - firstBay) * layout.CellWidth < minSpacing)) continue;
                var text = Label(bay.ToString(CultureInfo.InvariantCulture), fontSize, palette, pixelsPerDip);
                var rect = layout.CellRect(bay, 0);
                dc.DrawText(text, new Point(rect.X + (rect.Width - text.Width) / 2, layout.BandTop(band) + layout.GridHeight + 3));
            }

            if (layout.BoardBays < 1 || layout.Top <= 0) continue;
            for (int bay = firstBay; bay <= lastBay; bay += layout.BoardBays)
            {
                int board = (bay - 1) / layout.BoardBays;
                if (board >= boardIds.Count) break;
                var area = layout.CellsRect(bay, Math.Min(lastBay, bay + layout.BoardBays - 1), 0, 0);
                var text = Label($"CRP {boardIds[board]}", fontSize, palette, pixelsPerDip);
                if (text.Width > area.Width) text = Label(boardIds[board], fontSize, palette, pixelsPerDip);
                if (text.Width <= area.Width) dc.DrawText(text, new Point(area.X, layout.BandTop(band) - text.Height - 2));
            }
        }

        if (scrollOffset > 0) dc.DrawRectangle(palette.Surface, null, new Rect(scrollOffset, 0, layout.Left, layout.TotalSize.Height));
        for (int level = 0; level < layout.Levels; level += levelStep)
        {
            var text = Label(level.ToString(CultureInfo.InvariantCulture), fontSize, palette, pixelsPerDip);
            var rect = layout.CellRect(1, level);
            dc.DrawText(text, new Point(scrollOffset + layout.Left - 6 - text.Width, rect.Y + (rect.Height - text.Height) / 2));
        }
    }

    private static FormattedText Label(string text, double fontSize, Palette palette, double pixelsPerDip)
        => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LabelTypeface, fontSize, palette.TextMuted, pixelsPerDip);

    /// <summary>공용 색상(Resources/Colors.xaml)에서 그리기 브러시를 가져옵니다.</summary>
    private sealed class Palette
    {
        private static Palette? s_cached;

        public required Brush Normal { get; init; }
        public required Brush Warning { get; init; }
        public required Brush Alarm { get; init; }
        public required Brush Fault { get; init; }
        public required Brush Offline { get; init; }
        public required Brush UnknownFill { get; init; }
        public required Pen UnknownPen { get; init; }
        public required Brush AlarmDimFill { get; init; }
        public required Pen AlarmPen { get; init; }
        public required Pen HatchPen { get; init; }
        public required Pen SelectionPen { get; init; }
        public required Brush TextDark { get; init; }
        public required Brush TextSecondary { get; init; }
        public required Pen CalloutPen { get; init; }
        public required Brush Surface { get; init; }
        public required Brush TextMuted { get; init; }

        public Brush FillOf(DetectorStatus status) => status switch
        {
            DetectorStatus.Normal => Normal,
            DetectorStatus.Warning => Warning,
            DetectorStatus.Alarm => Alarm,
            DetectorStatus.Fault => Fault,
            _ => Offline,
        };

        public static Palette From(FrameworkElement element)
        {
            // 색상 리소스는 앱 전체 공용이고 실행 중에 바뀌지 않으므로 한 번만 읽는다.
            if (s_cached != null) return s_cached;

            Brush Get(string key, Color fallback) => element.TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);
            Pen MakePen(Brush brush, double thickness)
            {
                var pen = new Pen(brush, thickness);
                pen.Freeze();
                return pen;
            }

            var alarm = Get("DetectorAlarmBrush", Colors.Red);
            var offline = Get("DetectorOfflineBrush", Colors.Gray);
            s_cached = new Palette
            {
                Normal = Get("DetectorNormalBrush", Colors.Green),
                Warning = Get("DetectorWarningBrush", Colors.Orange),
                Alarm = alarm,
                Fault = Get("DetectorFaultBrush", Colors.Purple),
                Offline = offline,
                UnknownFill = Get("SubtleSurfaceBrush", Colors.WhiteSmoke),
                UnknownPen = MakePen(Get("BorderDefaultBrush", Colors.LightGray), 1),
                AlarmDimFill = Get("DetectorAlarmDimBrush", Colors.MistyRose),
                AlarmPen = MakePen(alarm, 1.5),
                HatchPen = MakePen(offline, 1.5),
                SelectionPen = MakePen(Get("AccentBrush", Colors.Blue), 2.5),
                TextDark = Get("TextPrimaryBrush", Colors.Black),
                TextMuted = Get("TextSecondaryBrush", Colors.Gray),
                TextSecondary = Get("DetectorNormalTextBrush", Colors.DimGray),
                Surface = Get("SurfaceBrush", Colors.White),
                CalloutPen = MakePen(Get("SurfaceBrush", Colors.White), 1.5),
            };
            return s_cached;
        }
    }
}
