using FireDetectionTemplate.Services.Dialogs;
using FireDetectionTemplate.Services.Navigation;

namespace FireDetectionTemplate.ViewModels.Dialogs;

/// <summary>
/// <see cref="INavigationService"/>의 모달 층에 <see cref="ConfirmDialogViewModel"/>을 띄웁니다.
/// </summary>
/// <remarks>
/// ViewModel을 만들어야 하므로 구현은 ViewModels 계층에 두고, 인터페이스만 Services에 둡니다 (단방향 의존성 유지).
/// </remarks>
public sealed class DialogService : IDialogService
{
    private readonly INavigationService _navigation;

    public DialogService(INavigationService navigation)
    {
        _navigation = navigation;
    }

    public Task ShowAlertAsync(string title, string message, string confirmText = "확인")
        => ShowAsync(title, message, confirmText, cancelText: string.Empty, isConfirmMode: false, isDanger: false);

    public Task<bool> ShowConfirmAsync(string title, string message, string confirmText = "확인", string cancelText = "취소", bool isDanger = false)
        => ShowAsync(title, message, confirmText, cancelText, isConfirmMode: true, isDanger);

    private Task<bool> ShowAsync(string title, string message, string confirmText, string cancelText, bool isConfirmMode, bool isDanger)
    {
        var tcs = new TaskCompletionSource<bool>();
        var vm = new ConfirmDialogViewModel(
            title,
            message,
            confirmText,
            cancelText,
            isConfirmMode,
            isDanger,
            onClose: result =>
            {
                _navigation.CloseModal();
                tcs.TrySetResult(result);
            });

        _navigation.OpenModal(vm);
        return tcs.Task;
    }
}
