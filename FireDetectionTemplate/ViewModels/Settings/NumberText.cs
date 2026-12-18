using System.Globalization;
using FireDetectionTemplate.Services.Configuration;

namespace FireDetectionTemplate.ViewModels.Settings;

/// <summary>
/// 숫자 입력칸의 글자를 숫자로 바꿉니다. 입력칸을 숫자 속성에 직접 바인딩하면 잘못 입력한 글자가 화면에는 남고
/// 값은 이전 숫자로 남아, 보이는 값과 저장되는 값이 달라질 수 있습니다. 그래서 글자로 받고 저장 전에 검사합니다.
/// </summary>
internal static class NumberText
{
    public static string Format(int value) => value.ToString(CultureInfo.InvariantCulture);

    public static string Format(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    public static int ParseInt(string text, string location, string fieldName, List<ConfigValidationError> errors)
    {
        if (int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            return value;

        errors.Add(new ConfigValidationError(location, $"{fieldName}에 정수를 입력하세요."));
        return 0;
    }

    public static double ParseDouble(string text, string location, string fieldName, List<ConfigValidationError> errors)
    {
        string trimmed = text?.Trim() ?? string.Empty;
        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ||
            double.TryParse(trimmed, NumberStyles.Float, CultureInfo.CurrentCulture, out value))
        {
            return value;
        }

        errors.Add(new ConfigValidationError(location, $"{fieldName}에 숫자를 입력하세요."));
        return 0;
    }
}
