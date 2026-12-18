using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.ViewModels.Monitoring;

namespace FireDetectionTemplate.Views.Controls;

/// <summary>
/// 구역 하나의 감지기 격자를 직접 그리는 컨트롤입니다 (칸마다 컨트롤을 만들지 않음, Docs/설계.md 6절).
/// </summary>
/// <remarks>
/// <para><see cref="ShowDetails"/>가 false면 상태판 카드용 축소 격자(색만), true면 구역 상세용(번호·온도·칸 선택)입니다.</para>
/// <para>
/// 가로 스크롤 안에 두면 쓸 수 있는 너비가 무한대로 들어오므로, <see cref="ViewportWidth"/>에 스크롤 영역 너비를 바인딩합니다.
/// 칸이 <see cref="MinCellSize"/>보다 작아져야 들어가는 구역은 넘쳐서 가로로 스크롤됩니다.
/// </para>
/// </remarks>
public sealed class ZoneGridControl : FrameworkElement
{
    private const double LevelLabelWidth = 26;
    private const double BayLabelHeight = 18;

    private static readonly Typeface LabelTypeface = new(new FontFamily("Pretendard, Malgun Gothic, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface ValueTypeface = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

    private ZoneGridLayout _layout;

    public static readonly DependencyProperty ZoneProperty = DependencyProperty.Register(
        nameof(Zone), typeof(ZoneMonitorViewModel), typeof(ZoneGridControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>바뀔 때마다 다시 그림 (<see cref="ZoneMonitorViewModel.RenderVersion"/>에 바인딩)</summary>
    public static readonly DependencyProperty RenderVersionProperty = DependencyProperty.Register(
        nameof(RenderVersion), typeof(int), typeof(ZoneGridControl),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowDetailsProperty = DependencyProperty.Register(
        nameof(ShowDetails), typeof(bool), typeof(ZoneGridControl),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SelectedIndexProperty = DependencyProperty.Register(
        nameof(SelectedIndex), typeof(int), typeof(ZoneGridControl),
        new FrameworkPropertyMetadata(-1, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty ViewportWidthProperty = DependencyProperty.Register(
        nameof(ViewportWidth), typeof(double), typeof(ZoneGridControl),
        new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty MinCellSizeProperty = DependencyProperty.Register(
        nameof(MinCellSize), typeof(double), typeof(ZoneGridControl),
        new FrameworkPropertyMetadata(2.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty MaxCellSizeProperty = DependencyProperty.Register(
        nameof(MaxCellSize), typeof(double), typeof(ZoneGridControl),
        new FrameworkPropertyMetadata(12.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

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
        _layout = ZoneGridLayout.Fit(zone.BayCount, zone.LevelCount, width, availableSize.Height, MinCellSize, MaxCellSize,
            ShowDetails ? LevelLabelWidth : 0, ShowDetails ? BayLabelHeight : 0);
        return _layout.TotalSize;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!ShowDetails) return;

        int index = _layout.HitTest(e.GetPosition(this));
        if (index >= 0)
        {
            SetCurrentValue(SelectedIndexProperty, index);
            e.Handled = true;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        var zone = Zone;
        if (zone == null || _layout.Cell <= 0) return;

        var layout = _layout;
        var cells = zone.Cells;
        if (cells.Length != layout.Bays * layout.Levels) return; // 크기 변경 직후 (다음 측정에서 맞춰짐)

        var palette = Palette.From(this);
        bool details = ShowDetails;
        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // 칸 사이 간격도 클릭되도록 바탕을 채운다.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(new Point(layout.Left, 0), new Size(layout.GridWidth, layout.GridHeight)));

        // 칸 안 온도: 칸이 넓으면 소수 첫째 자리까지, 좁으면 정수만, 더 좁으면 생략
        int valueMode = !details ? 0 : layout.Cell >= 30 ? 2 : layout.Cell >= 18 ? 1 : 0;
        double valueFontSize = Math.Min(11.5, layout.Cell * 0.38);

        for (int i = 0; i < cells.Length; i++)
        {
            var cell = cells[i];
            var rect = layout.CellRect(i / layout.Levels + 1, i % layout.Levels);
            DrawCell(dc, palette, cell, rect, zone.BlinkOn);

            if (valueMode > 0 && cell.Temperature is double t && cell.Status is not (DetectorStatus.Unknown or DetectorStatus.Offline))
            {
                string text = valueMode == 2 ? t.ToString("0.0", CultureInfo.InvariantCulture) : t.ToString("0", CultureInfo.InvariantCulture);
                var brush = cell.Status == DetectorStatus.Warning || (cell.Status == DetectorStatus.Alarm && !zone.BlinkOn)
                    ? palette.TextDark
                    : Brushes.White;
                var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, ValueTypeface, valueFontSize, brush, pixelsPerDip);
                dc.DrawText(formatted, new Point(rect.X + (rect.Width - formatted.Width) / 2, rect.Y + (rect.Height - formatted.Height) / 2));
            }
        }

        int selected = SelectedIndex;
        if (details && selected >= 0 && selected < cells.Length)
        {
            var rect = layout.CellRect(selected / layout.Levels + 1, selected % layout.Levels);
            rect.Inflate(1.5, 1.5);
            dc.DrawRectangle(null, palette.SelectionPen, rect);
        }

        if (details) DrawLabels(dc, layout, palette, pixelsPerDip);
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

    private static void DrawLabels(DrawingContext dc, ZoneGridLayout layout, Palette palette, double pixelsPerDip)
    {
        const double fontSize = 10.5;

        int levelStep = layout.Cell >= 14 ? 1 : 2;
        for (int level = 0; level < layout.Levels; level += levelStep)
        {
            var text = Label(level.ToString(CultureInfo.InvariantCulture), fontSize, palette, pixelsPerDip);
            var rect = layout.CellRect(1, level);
            dc.DrawText(text, new Point(layout.Left - 6 - text.Width, rect.Y + (rect.Height - text.Height) / 2));
        }

        int bayStep = layout.BayLabelStep(minSpacing: 28);
        for (int bay = 1; bay <= layout.Bays; bay++)
        {
            if (bay != 1 && bay % bayStep != 0) continue;
            var text = Label(bay.ToString(CultureInfo.InvariantCulture), fontSize, palette, pixelsPerDip);
            var rect = layout.CellRect(bay, 0);
            dc.DrawText(text, new Point(rect.X + (rect.Width - text.Width) / 2, layout.GridHeight + 4));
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
                AlarmDimFill = Get("DangerBgBrush", Colors.MistyRose),
                AlarmPen = MakePen(alarm, 1.5),
                HatchPen = MakePen(offline, 1.5),
                SelectionPen = MakePen(Get("AccentBrush", Colors.Blue), 2.5),
                TextDark = Get("TextPrimaryBrush", Colors.Black),
                TextMuted = Get("TextMutedBrush", Colors.Gray),
            };
            return s_cached;
        }
    }
}
