using System.Windows;
using System.Windows.Controls;

namespace FireDetectionTemplate.Views.Controls;

/// <summary>
/// 아직 구현하지 않은 화면에 제목과 구현 예정 단계를 표시합니다.
/// </summary>
public partial class PagePlaceholder : UserControl
{
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(PagePlaceholder), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty DescriptionProperty =
        DependencyProperty.Register(nameof(Description), typeof(string), typeof(PagePlaceholder), new PropertyMetadata(string.Empty));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Description
    {
        get => (string)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public PagePlaceholder()
    {
        InitializeComponent();
    }
}
