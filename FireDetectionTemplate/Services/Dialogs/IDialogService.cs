namespace FireDetectionTemplate.Services.Dialogs;

/// <summary>
/// 모달 오버레이로 알림·확인 창을 띄웁니다. 기본 <c>MessageBox.Show()</c> 대신 사용합니다.
/// </summary>
public interface IDialogService
{
    Task ShowAlertAsync(string title, string message, string confirmText = "확인");
    Task<bool> ShowConfirmAsync(string title, string message, string confirmText = "확인", string cancelText = "취소", bool isDanger = false);
}
