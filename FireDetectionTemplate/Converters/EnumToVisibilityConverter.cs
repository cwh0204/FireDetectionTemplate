using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace FireDetectionTemplate.Converters;

/// <summary>
/// 바인딩 값이 ConverterParameter와 같으면 Visible, 다르면 Collapsed를 반환합니다 (탭·메뉴별 패널 전환용).
/// </summary>
public sealed class EnumToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => Equals(value, parameter) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
