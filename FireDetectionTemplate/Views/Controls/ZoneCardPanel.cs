using System.Windows;
using System.Windows.Controls;

namespace FireDetectionTemplate.Views.Controls;

/// <summary>
/// 상태판 구역 카드 배치 계산입니다. 구역 수에 맞춰 화면을 채웁니다.
/// </summary>
public readonly record struct ZoneCardLayout(int Columns, int Rows, double CardWidth, double CardHeight)
{
    public const double Gap = 16;
    public const double MinCardWidth = 400;

    /// <summary>위쪽 구역 정보 두 줄 아래에 격자가 알아볼 만한 크기로 들어가는 높이</summary>
    public const double MinCardHeight = 244;

    /// <summary>
    /// 1~2개는 한 열(격자가 가로로 길어서 위아래로), 3~6개는 두 열, 그보다 많으면 세 열.
    /// 창이 좁으면 열을 줄이고, 카드가 너무 낮아지면 최소 높이로 두고 스크롤되게 합니다.
    /// </summary>
    public static ZoneCardLayout Fit(int count, double width, double height)
    {
        if (count < 1) return default;
        int preferred = count <= 2 ? 1 : count <= 6 ? 2 : 3;
        int fits = Math.Max(1, (int)((width + Gap) / (MinCardWidth + Gap)));
        int columns = Math.Min(preferred, fits);
        int rows = (count + columns - 1) / columns;
        double cardWidth = Math.Max(0, (width - (columns - 1) * Gap) / columns);
        double cardHeight = Math.Max(MinCardHeight, Math.Floor((height - (rows - 1) * Gap) / rows));
        return new ZoneCardLayout(columns, rows, cardWidth, cardHeight);
    }

    public double TotalHeight => Rows == 0 ? 0 : Rows * CardHeight + (Rows - 1) * Gap;

    public Rect CardRect(int index)
        => new(index % Columns * (CardWidth + Gap), index / Columns * (CardHeight + Gap), CardWidth, CardHeight);
}

/// <summary>
/// 구역 카드를 <see cref="ZoneCardLayout"/>대로 놓는 패널입니다. 세로 스크롤 안에서는 높이가 무한대로 들어오므로 <see cref="ViewportHeight"/>를 바인딩합니다.
/// </summary>
public sealed class ZoneCardPanel : Panel
{
    public static readonly DependencyProperty ViewportHeightProperty = DependencyProperty.Register(
        nameof(ViewportHeight), typeof(double), typeof(ZoneCardPanel),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double ViewportHeight
    {
        get => (double)GetValue(ViewportHeightProperty);
        set => SetValue(ViewportHeightProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width) ? ZoneCardLayout.MinCardWidth : availableSize.Width;
        var layout = ZoneCardLayout.Fit(InternalChildren.Count, width, ViewportHeight);
        foreach (UIElement child in InternalChildren) child.Measure(new Size(layout.CardWidth, layout.CardHeight));
        return new Size(width, layout.TotalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var layout = ZoneCardLayout.Fit(InternalChildren.Count, finalSize.Width, ViewportHeight);
        for (int i = 0; i < InternalChildren.Count; i++) InternalChildren[i].Arrange(layout.CardRect(i));
        return finalSize;
    }
}