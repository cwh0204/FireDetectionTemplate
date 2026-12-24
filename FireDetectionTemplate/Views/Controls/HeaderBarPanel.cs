using System.Windows;
using System.Windows.Controls;

namespace FireDetectionTemplate.Views.Controls;

/// <summary>
/// 상단 바 배치: 자식을 왼쪽부터 차례로 놓고, HorizontalAlignment가 Right인 자식들은 오른쪽 끝에 모읍니다.
/// 폭이 모자라면 <see cref="HideWhenNarrowProperty"/>를 켠 자식(날짜)을 숨기고, 그래도 모자라면 첫 자식(회사 로고·시스템 이름)을 작게 줄입니다.
/// 그래서 탭·상태 수·시계·종료 버튼은 잘리지 않습니다.
/// </summary>
public sealed class HeaderBarPanel : Panel
{
    public static readonly DependencyProperty HideWhenNarrowProperty = DependencyProperty.RegisterAttached(
        "HideWhenNarrow", typeof(bool), typeof(HeaderBarPanel),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsParentMeasure));

    public static bool GetHideWhenNarrow(DependencyObject element) => (bool)element.GetValue(HideWhenNarrowProperty);

    public static void SetHideWhenNarrow(DependencyObject element, bool value) => element.SetValue(HideWhenNarrowProperty, value);

    protected override Size MeasureOverride(Size availableSize)
    {
        var children = InternalChildren;
        if (children.Count == 0) return default;

        double others = 0, optional = 0, height = 0;
        for (int i = 1; i < children.Count; i++)
        {
            children[i].Measure(new Size(double.PositiveInfinity, availableSize.Height));
            if (GetHideWhenNarrow(children[i])) optional += children[i].DesiredSize.Width;
            else others += children[i].DesiredSize.Width;
            height = Math.Max(height, children[i].DesiredSize.Height);
        }

        var first = children[0];
        first.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        var (firstWidth, showOptional) = HeaderBarLayout.Fit(availableSize.Width, first.DesiredSize.Width, others, optional);
        first.Measure(new Size(firstWidth, availableSize.Height));
        if (showOptional)
        {
            others += optional;
        }
        else
        {
            for (int i = 1; i < children.Count; i++)
                if (GetHideWhenNarrow(children[i])) children[i].Measure(new Size(0, availableSize.Height));
        }

        height = Math.Max(height, first.DesiredSize.Height);

        double width = double.IsPositiveInfinity(availableSize.Width) ? first.DesiredSize.Width + others : availableSize.Width;
        return new Size(width, double.IsPositiveInfinity(availableSize.Height) ? height : availableSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var children = InternalChildren;
        double x = 0, right = 0;
        foreach (UIElement child in children)
            if (IsRight(child)) right += child.DesiredSize.Width;

        bool rightStarted = false;
        foreach (UIElement child in children)
        {
            double w = child.DesiredSize.Width;
            if (!rightStarted && IsRight(child))
            {
                x = Math.Max(x, finalSize.Width - right);
                rightStarted = true;
            }

            child.Arrange(new Rect(x, 0, w, finalSize.Height));
            x += w;
        }

        return finalSize;
    }

    private static bool IsRight(UIElement child) => child is FrameworkElement { HorizontalAlignment: HorizontalAlignment.Right };
}

/// <summary>상단 바 폭 계산 (화면 없이 확인할 수 있게 분리)</summary>
public static class HeaderBarLayout
{
    /// <summary>로고·이름은 통째로 작아지므로, 원래 크기의 이 비율보다 작아져야 하면 읽을 수 없어 아예 숨깁니다 (18px 글자가 약 10px).</summary>
    public const double MinFirstScale = 0.55;

    /// <param name="available">상단 바 안쪽 폭</param>
    /// <param name="first">로고·이름이 원하는 폭</param>
    /// <param name="others">항상 보여야 하는 나머지 폭의 합</param>
    /// <param name="optional">모자라면 숨겨도 되는 폭의 합 (날짜)</param>
    public static (double FirstWidth, bool ShowOptional) Fit(double available, double first, double others, double optional)
    {
        bool showOptional = first + others + optional <= available;
        double width = Math.Min(first, FirstWidth(available, showOptional ? others + optional : others));
        return (width < first * MinFirstScale ? 0 : width, showOptional);
    }

    /// <param name="available">상단 바 안쪽 폭</param>
    /// <param name="others">첫 자식을 뺀 나머지가 원하는 폭의 합</param>
    /// <returns>첫 자식(로고·이름)에 줄 수 있는 최대 폭</returns>
    public static double FirstWidth(double available, double others)
        => double.IsPositiveInfinity(available) ? double.PositiveInfinity : Math.Max(0, available - others);
}
