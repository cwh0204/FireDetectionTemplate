using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireDetectionTemplate.Services.Security;

namespace FireDetectionTemplate.ViewModels.Dialogs;

/// <summary>
/// 설정 화면 진입 전 비밀번호를 확인하는 모달입니다. 초기 비밀번호 힌트는 표시하지 않습니다.
/// </summary>
public sealed partial class PasswordPromptViewModel : ObservableObject
{
    private readonly ISettingsPasswordService _passwordService;
    private readonly Action<bool> _onClose;

    [ObservableProperty]
    private string _password = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorMessage = string.Empty;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public PasswordPromptViewModel(ISettingsPasswordService passwordService, Action<bool> onClose)
    {
        _passwordService = passwordService;
        _onClose = onClose;
    }

    partial void OnPasswordChanged(string value)
    {
        if (HasError && !string.IsNullOrEmpty(value))
        {
            ErrorMessage = string.Empty;
        }
    }

    [RelayCommand]
    private void Confirm()
    {
        if (_passwordService.Verify(Password))
        {
            Password = string.Empty;
            _onClose(true);
            return;
        }

        ErrorMessage = "비밀번호가 일치하지 않습니다.";
        Password = string.Empty;
    }

    [RelayCommand]
    private void Cancel()
    {
        Password = string.Empty;
        _onClose(false);
    }
}
