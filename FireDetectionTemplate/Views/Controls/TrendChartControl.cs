using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using FireDetectionTemplate.Models.History;
using FireDetectionTemplate.Models.Monitoring;

namespace FireDetectionTemplate.Views.Controls;

/// <summary>
/// 온도 추이 그래프를 직접 그리는 컨트롤입니다: 최고·평균 온도 선, 주의·화재 기준선, 경보 정밀 기록 점.
/// </summary>
/// <remarks>
/// 마우스를 올리면 가장 가까운 시각의 값을 보여 줍니다. 마우스를 움직일 때 선 전체를 다시 그리지 않도록
/// 안내 표시는 따로 겹친 그림(<see cref="_hover"/>)에 그립니다.
/// </remarks>
public sealed class TrendChartControl : FrameworkElement
{
    private const double LeftMargin = 48;
    private const double RightMargin = 48;
    private const double TopMargin = 14;
    private const double BottomMargin = 28;
    private const double FontSize = 11.5;

    private static readonly Typeface Typeface = new(new FontFamily("Pretendard, Malgun Gothic, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private readonly DrawingVisual _hover = new();
    private TrendChartScale? _scale;
    private Palette? _palette;

    public TrendChartControl()
    {
        AddVisualChild(_hover);
    }

    public static readonly DependencyProperty SeriesProperty = DependencyProperty.Register(
        nameof(Series), typeof(TrendSeries), typeof(TrendChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty WarningTemperatureProperty = DependencyProperty.Register(
        nameof(WarningTemperature), typeof(double), typeof(TrendChartControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HighTemperatureProperty = DependencyProperty.Register(
        nameof(HighTemperature), typeof(double), typeof(TrendChartControl),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public TrendSeries? Series
    {
        get => (TrendSeries?)GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    public double WarningTemperature
    {
        get => (double)GetValue(WarningTemperatureProperty);
        set => SetValue(WarningTemperatureProperty, value);
    }

    public double HighTemperature
    {
        get => (double)GetValue(HighTemperatureProperty);
        set => SetValue(HighTemperatureProperty, value);
    }

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index) => _hover;

    protected override void OnRender(DrawingContext dc)
    {
        ClearHover();
        _scale = null;

        var series = Series;
        double width = ActualWidth - LeftMargin - RightMargin;
        double height = ActualHeight - TopMargin - BottomMargin;
        if (series == null || width < 50 || height < 50) return;

        var palette = _palette ??= new Palette(this);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // 빈 곳에서도 마우스를 받음

        var values = series.Points.SelectMany(p => new[] { p.Max, p.Average }).OfType<double>()
            .Concat(series.Samples.Select(s => s.Temperature))
            .Append(WarningTemperature)
            .Append(HighTemperature);
        var (min, max, step) = TrendChartScale.ValueRange(values);
        var scale = new TrendChartScale(LeftMargin, TopMargin, width, height, series.Query.From, series.Query.To, min, max);
        _scale = scale;

        DrawAxes(dc, palette, scale, step);

        dc.PushClip(new RectangleGeometry(new Rect(LeftMargin, TopMargin - 6, width + 6, height + 12)));
        DrawThreshold(dc, palette.WarningLine, scale, WarningTemperature);
        DrawThreshold(dc, palette.HighLine, scale, HighTemperature);
        DrawLine(dc, palette.AverageLine, scale, series, p => p.Average);
        DrawLine(dc, palette.MaxLine, scale, series, p => p.Max);

        double radius = series.Samples.Count > 200 ? 3 : 4;
        foreach (var s in series.Samples)
        {
            dc.DrawEllipse(palette.Of(s.Status), palette.Ring, new Point(scale.X(s.Time), scale.Y(s.Temperature)), radius, radius);
        }
        dc.Pop();

        // 기준선 이름은 선 바로 위에 글자색으로 쓴다 (색만으로 구분하지 않게)
        DrawThresholdLabel(dc, palette, scale, $"주의 {WarningTemperature:0.#}℃", WarningTemperature);
        DrawThresholdLabel(dc, palette, scale, $"화재 {HighTemperature:0.#}℃", HighTemperature);
        DrawEndLabels(dc, palette, scale, series);
    }

    private void DrawAxes(DrawingContext dc, Palette palette, TrendChartScale scale, double step)
    {
        for (double v = scale.Min; v <= scale.Max + step / 2; v += step)
        {
            double y = Snap(scale.Y(v));
            dc.DrawLine(palette.Grid, new Point(scale.Left, y), new Point(scale.Left + scale.Width, y));
            var text = Text($"{v:0}℃", palette.TextMuted);
            dc.DrawText(text, new Point(scale.Left - 8 - text.Width, y - text.Height / 2));
        }

        var (ticks, timeStep) = TrendChartScale.TimeTicks(scale.From, scale.To, (int)(scale.Width / 90));
        foreach (var tick in ticks)
        {
            double x = Snap(scale.X(tick));
            double bottom = scale.Top + scale.Height;
            dc.DrawLine(palette.Axis, new Point(x, bottom), new Point(x, bottom + 4));
            bool dateOnly = timeStep >= TimeSpan.FromDays(1) || tick.TimeOfDay == TimeSpan.Zero;
            var text = Text(tick.ToString(dateOnly ? "MM-dd" : "HH:mm", CultureInfo.InvariantCulture), palette.TextMuted);
            dc.DrawText(text, new Point(x - text.Width / 2, bottom + 7));
        }
        double axisY = Snap(scale.Top + scale.Height);
        dc.DrawLine(palette.Axis, new Point(scale.Left, axisY), new Point(scale.Left + scale.Width, axisY));
    }

    private static void DrawThreshold(DrawingContext dc, Pen pen, TrendChartScale scale, double value)
    {
        double y = Snap(scale.Y(value));
        dc.DrawLine(pen, new Point(scale.Left, y), new Point(scale.Left + scale.Width, y));
    }

    private void DrawThresholdLabel(DrawingContext dc, Palette palette, TrendChartScale scale, string label, double value)
    {
        var text = Text(label, palette.TextSecondary);
        dc.DrawText(text, new Point(scale.Left + 6, scale.Y(value) - text.Height - 3));
    }

    private static void DrawLine(DrawingContext dc, Pen pen, TrendChartScale scale, TrendSeries series, Func<TrendPoint, double?> value)
    {
        var points = series.Points;
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            foreach (var (start, count) in TrendChartScale.Segments(points, series.Bucket, value))
            {
                if (count == 1)
                {
                    // 앞뒤 기록이 없는 점 하나도 보이게
                    dc.DrawEllipse(pen.Brush, null, At(points[start]), 2.5, 2.5);
                    continue;
                }
                context.BeginFigure(At(points[start]), isFilled: false, isClosed: false);
                for (int i = start + 1; i < start + count; i++) context.LineTo(At(points[i]), isStroked: true, isSmoothJoin: true);
            }
        }
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);

        Point At(TrendPoint p) => new(scale.X(p.Time), scale.Y(value(p)!.Value));
    }

    /// <summary>선 오른쪽 끝에 이름을 붙입니다. 두 이름이 겹치면 벌립니다.</summary>
    private void DrawEndLabels(DrawingContext dc, Palette palette, TrendChartScale scale, TrendSeries series)
    {
        var lastMax = series.Points.LastOrDefault(p => p.Max != null);
        var lastAverage = series.Points.LastOrDefault(p => p.Average != null);
        if (lastAverage.Average is not double average || lastMax.Max is not double max) return; // 선이 하나면 범례로 충분

        double maxY = scale.Y(max), averageY = scale.Y(average);
        const double gap = 15;
        if (averageY - maxY < gap)
        {
            double middle = (averageY + maxY) / 2;
            (maxY, averageY) = (middle - gap / 2, middle + gap / 2);
        }
        Draw("최고", lastMax.Time, maxY);
        Draw("평균", lastAverage.Time, averageY);

        void Draw(string name, DateTime time, double y)
        {
            var text = Text(name, palette.TextSecondary);
            dc.DrawText(text, new Point(scale.X(time) + 8, y - text.Height / 2));
        }
    }

    // ------------------------------------------------------------------ 마우스 안내

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        DrawHover(e.GetPosition(this));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        ClearHover();
    }

    private void ClearHover()
    {
        using var _ = _hover.RenderOpen(); // 빈 그림으로 바꿈
    }

    private void DrawHover(Point mouse)
    {
        if (_scale is not { } scale || Series is not { } series || _palette is not { } palette
            || mouse.X < scale.Left || mouse.X > scale.Left + scale.Width)
        {
            ClearHover();
            return;
        }

        var at = scale.TimeAt(mouse.X);
        int pointIndex = TrendChartScale.Nearest(series.Points, p => p.Time, at);
        int sampleIndex = TrendChartScale.Nearest(series.Samples, s => s.Time, at);

        double pointX = pointIndex >= 0 ? scale.X(series.Points[pointIndex].Time) : double.NaN;
        double sampleX = sampleIndex >= 0 ? scale.X(series.Samples[sampleIndex].Time) : double.NaN;
        bool useSample = sampleIndex >= 0 && (pointIndex < 0 || Math.Abs(sampleX - mouse.X) <= Math.Abs(pointX - mouse.X));
        double x = useSample ? sampleX : pointX;

        // 기록이 빈 구간에서는 먼 점의 값을 보여 주지 않는다
        double reach = Math.Max(12, series.Bucket.TotalSeconds / (scale.To - scale.From).TotalSeconds * scale.Width);
        if (double.IsNaN(x) || Math.Abs(x - mouse.X) > reach)
        {
            ClearHover();
            return;
        }

        var lines = new List<(Brush? Mark, string Text)>();
        var marks = new List<(Brush Brush, double Y)>();
        if (useSample)
        {
            var s = series.Samples[sampleIndex];
            lines.Add((null, s.Time.ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
            lines.Add((palette.Of(s.Status), $"수신값 {s.Temperature:0.0}℃ ({StatusNames.Of(s.Status)})"));
            marks.Add((palette.Of(s.Status), scale.Y(s.Temperature)));
        }
        else
        {
            var p = series.Points[pointIndex];
            string time = p.Time.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
            if (series.Bucket > TimeSpan.FromMinutes(1))
            {
                var end = p.Time + series.Bucket;
                time += end.Date == p.Time.Date ? $"~{end:HH:mm}" : $" ~ {end:MM-dd HH:mm}";
            }
            lines.Add((null, time));
            if (p.Max is double m)
            {
                lines.Add((palette.MaxLine.Brush, $"최고 {m:0.0}℃"));
                marks.Add((palette.MaxLine.Brush, scale.Y(m)));
            }
            if (p.Average is double a)
            {
                lines.Add((palette.AverageLine.Brush, $"평균 {a:0.0}℃"));
                marks.Add((palette.AverageLine.Brush, scale.Y(a)));
            }
            if (marks.Count == 0) lines.Add((null, "온도 없음"));
        }

        using var dc = _hover.RenderOpen();
        dc.DrawLine(palette.Crosshair, new Point(Snap(x), scale.Top), new Point(Snap(x), scale.Top + scale.Height));
        foreach (var (brush, y) in marks) dc.DrawEllipse(brush, palette.Ring, new Point(x, y), 5, 5);
        DrawTooltip(dc, palette, scale, x, mouse.Y, lines);
    }

    private void DrawTooltip(DrawingContext dc, Palette palette, TrendChartScale scale, double x, double mouseY, List<(Brush? Mark, string Text)> lines)
    {
        const double padding = 10, lineHeight = 19, markWidth = 15;
        var texts = lines.Select(l => (l.Mark, Text: Text(l.Text, l.Mark == null ? palette.TextSecondary : palette.TextPrimary))).ToList();
        double width = texts.Max(t => t.Text.Width + (t.Mark == null ? 0 : markWidth)) + padding * 2;
        double height = texts.Count * lineHeight + padding * 2 - 4;

        double left = x + 14 + width <= scale.Left + scale.Width ? x + 14 : x - 14 - width;
        double top = Math.Clamp(mouseY - height / 2, scale.Top, Math.Max(scale.Top, scale.Top + scale.Height - height));
        dc.DrawRoundedRectangle(palette.Surface, palette.Axis, new Rect(left, top, width, height), 8, 8);

        for (int i = 0; i < texts.Count; i++)
        {
            double textX = left + padding;
            double y = top + padding + i * lineHeight;
            if (texts[i].Mark is { } mark)
            {
                dc.DrawEllipse(mark, null, new Point(textX + 4, y + texts[i].Text.Height / 2), 4, 4);
                textX += markWidth;
            }
            dc.DrawText(texts[i].Text, new Point(textX, y));
        }
    }

    // ------------------------------------------------------------------ 공용

    private static double Snap(double value) => Math.Round(value) + 0.5;

    private FormattedText Text(string text, Brush brush)
        => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface, FontSize, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    /// <summary>공용 색상(Resources/Colors.xaml)에서 만든 그리기 도구</summary>
    private sealed class Palette
    {
        private readonly Brush _alarm, _warning, _other;

        public Palette(FrameworkElement element)
        {
            Brush Get(string key) => (Brush)element.FindResource(key);

            _alarm = Get("DetectorAlarmBrush");
            _warning = Get("DetectorWarningBrush");
            _other = Get("DetectorOfflineBrush");
            Surface = Get("SurfaceBrush");
            TextPrimary = Get("TextPrimaryBrush");
            TextSecondary = Get("TextSecondaryBrush");
            TextMuted = Get("TextMutedBrush");
            MaxLine = MakePen(Get("ChartMaxBrush"), 2);
            AverageLine = MakePen(Get("ChartAverageBrush"), 2);
            WarningLine = MakePen(_warning, 1.2, dashed: true);
            HighLine = MakePen(_alarm, 1.2, dashed: true);
            Grid = MakePen(Get("BorderSubtleBrush"), 1);
            Axis = MakePen(Get("BorderDefaultBrush"), 1);
            Crosshair = MakePen(Get("TextMutedBrush"), 1);
            Ring = MakePen(Surface, 1.5);
        }

        public Brush Surface { get; }
        public Brush TextPrimary { get; }
        public Brush TextSecondary { get; }
        public Brush TextMuted { get; }
        public Pen MaxLine { get; }
        public Pen AverageLine { get; }
        public Pen WarningLine { get; }
        public Pen HighLine { get; }
        public Pen Grid { get; }
        public Pen Axis { get; }
        public Pen Crosshair { get; }
        public Pen Ring { get; }

        public Brush Of(DetectorStatus status) => status switch
        {
            DetectorStatus.Alarm => _alarm,
            DetectorStatus.Warning => _warning,
            _ => _other,
        };

        private static Pen MakePen(Brush brush, double thickness, bool dashed = false)
        {
            var pen = new Pen(brush, thickness) { LineJoin = PenLineJoin.Round };
            if (dashed) pen.DashStyle = new DashStyle([5, 4], 0);
            pen.Freeze();
            return pen;
        }
    }
}
