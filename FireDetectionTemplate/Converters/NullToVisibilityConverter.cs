using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace FireDetectionTemplate.Converters;

/// <summary>
/// null이 아니면 Visible, null이면 Collapsed. ConverterParameter="Invert"면 반대로 반환합니다.
/// </summary>
public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool visible = value != null;
        if (parameter is "Invert") visible = !visible;
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
