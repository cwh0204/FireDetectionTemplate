using System.Windows;
using System.Windows.Controls;

namespace FireDetectionTemplate.Views.Controls;

/// <summary>
/// 상단 바 배치: 자식을 왼쪽부터 차례로 놓고 마지막 자식은 오른쪽 끝에 붙입니다.
/// 폭이 모자라면 첫 자식(회사 로고·시스템 이름)만 줄이므로 탭·시계·종료 버튼은 잘리지 않습니다.
/// </summary>
public sealed class HeaderBarPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        var children = InternalChildren;
        if (children.Count == 0) return default;

        double others = 0, height = 0;
        for (int i = 1; i < children.Count; i++)
        {
            children[i].Measure(new Size(double.PositiveInfinity, availableSize.Height));
            others += children[i].DesiredSize.Width;
            height = Math.Max(height, children[i].DesiredSize.Height);
        }

        var first = children[0];
        first.Measure(new Size(HeaderBarLayout.FirstWidth(availableSize.Width, others), availableSize.Height));
        height = Math.Max(height, first.DesiredSize.Height);

        double width = double.IsPositiveInfinity(availableSize.Width) ? first.DesiredSize.Width + others : availableSize.Width;
        return new Size(width, double.IsPositiveInfinity(availableSize.Height) ? height : availableSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var children = InternalChildren;
        double x = 0;
        for (int i = 0; i < children.Count; i++)
        {
            var child = children[i];
            double w = child.DesiredSize.Width;
            if (i == children.Count - 1 && i > 0) x = Math.Max(x, finalSize.Width - w);
            child.Arrange(new Rect(x, 0, w, finalSize.Height));
            x += w;
        }

        return finalSize;
    }
}

/// <summary>상단 바 폭 계산 (화면 없이 확인할 수 있게 분리)</summary>
public static class HeaderBarLayout
{
    /// <param name="available">상단 바 안쪽 폭</param>
    /// <param name="others">첫 자식을 뺀 나머지가 원하는 폭의 합</param>
    /// <returns>첫 자식(로고·이름)에 줄 수 있는 최대 폭</returns>
    public static double FirstWidth(double available, double others)
        => double.IsPositiveInfinity(available) ? double.PositiveInfinity : Math.Max(0, available - others);
}
