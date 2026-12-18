namespace FireDetectionTemplate.Services.Dialogs;

/// <summary>
/// 비밀번호 입력 모달을 띄워 설정 화면 진입을 인증합니다.
/// </summary>
public interface IPasswordPromptService
{
    /// <summary>비밀번호가 맞으면 true, 취소하면 false를 반환합니다.</summary>
    Task<bool> RequestSettingsAccessAsync();
}
