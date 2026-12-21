using FireDetectionTemplate.Services.Dialogs;
using FireDetectionTemplate.Services.Navigation;
using FireDetectionTemplate.Services.Security;

namespace FireDetectionTemplate.ViewModels.Dialogs;

/// <summary>
/// 모달 층에 <see cref="PasswordPromptViewModel"/>을 띄웁니다.
/// </summary>
public sealed class PasswordPromptService : IPasswordPromptService
{
    private readonly INavigationService _navigation;
    private readonly ISettingsPasswordService _passwordService;

    public PasswordPromptService(INavigationService navigation, ISettingsPasswordService passwordService)
    {
        _navigation = navigation;
        _passwordService = passwordService;
    }

    public Task<bool> RequestSettingsAccessAsync()
        => RequestAsync("설정 접근 인증", "관리자 설정 화면으로 이동하려면 비밀번호를 입력하세요.");

    public Task<bool> RequestAsync(string title, string message)
    {
        var tcs = new TaskCompletionSource<bool>();
        var vm = new PasswordPromptViewModel(title, message, _passwordService, granted =>
        {
            _navigation.CloseModal();
            tcs.TrySetResult(granted);
        });

        _navigation.OpenModal(vm);
        return tcs.Task;
    }
}
