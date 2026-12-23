using CommunityToolkit.Mvvm.ComponentModel;
using FireDetectionTemplate.Services.Communication.Modules;

namespace FireDetectionTemplate.ViewModels.Settings;

/// <summary>통신 모듈 설정 항목 하나</summary>
public sealed partial class ModuleSettingViewModel(ModuleSettingDefinition definition) : ObservableObject
{
    private string? _original;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChanged), nameof(Error), nameof(DisplayText))]
    private string _value = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<OptionItem<string>> _options = [];

    public string Code => definition.Code;
    public string Label => definition.Label;
    public ModuleSettingGroup Group => definition.Group;
    public bool IsChoice => definition.Choices != null;

    /// <summary>모듈이 이 항목을 알려 줬는지</summary>
    public bool IsSupported => _original != null;

    public string Trimmed => Value?.Trim() ?? string.Empty;
    public bool IsChanged => IsSupported && Group != ModuleSettingGroup.ReadOnly && Trimmed != _original;
    public string? Error => IsChanged ? definition.Validate(Trimmed) : null;
    public string DisplayText => IsSupported ? Display(Trimmed) : "-";
    public string OriginalText => _original == null ? "-" : Display(_original);

    /// <param name="value">모듈에서 읽은 값. 없으면 null</param>
    public void Load(string? value)
    {
        _original = value;
        if (definition.Choices is { } names)
        {
            var options = names.Select((name, i) => new OptionItem<string>(i.ToString(), name)).ToList();
            if (value != null && options.All(o => o.Value != value)) options.Add(new OptionItem<string>(value, $"알 수 없음 ({value})"));
            Options = options;
        }

        Value = value ?? string.Empty;
        OnPropertyChanged(string.Empty);
    }

    public void Revert() => Value = _original ?? string.Empty;

    private string Display(string value) => Options.FirstOrDefault(o => o.Value == value)?.Name ?? value;
}
