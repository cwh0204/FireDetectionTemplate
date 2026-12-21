using System.Globalization;
using System.Windows.Data;
using FireDetectionTemplate.Models.Monitoring;

namespace FireDetectionTemplate.Converters;

/// <summary>감지기 상태를 화면 표시 이름으로 바꿉니다 (<see cref="StatusNames"/>).</summary>
public sealed class StatusNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is DetectorStatus status ? StatusNames.Of(status) : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
