namespace FireDetectionTemplate.ViewModels.Settings;

/// <summary>
/// ComboBox 선택지 하나입니다 (값 + 표시 이름). <c>SelectedValuePath="Value"</c>와 함께 씁니다.
/// </summary>
public sealed record OptionItem<T>(T Value, string Name)
{
    /// <summary>화면 읽기 도구가 항목 이름으로 읽는 값</summary>
    public override string ToString() => Name;
}
