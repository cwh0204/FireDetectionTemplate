using System.Globalization;
using System.Windows.Data;

namespace FireDetectionTemplate.Converters;

/// <summary>
/// 바인딩 값이 ConverterParameter와 같으면 true를 반환합니다.
/// RadioButton.IsChecked를 열거형 속성에 양방향 바인딩할 때 사용합니다 (체크되면 ConverterParameter 값을 되돌려 줌).
/// </summary>
public sealed class EnumEqualsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => Equals(value, parameter);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is true ? parameter : Binding.DoNothing;
}
