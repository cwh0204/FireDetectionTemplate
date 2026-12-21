namespace FireDetectionTemplate.Services.Dialogs;

/// <summary>
/// 설정 비밀번호 입력 모달을 띄웁니다 (설정 화면 진입, 이벤트 삭제).
/// </summary>
public interface IPasswordPromptService
{
    /// <summary>비밀번호가 맞으면 true, 취소하면 false를 반환합니다.</summary>
    Task<bool> RequestSettingsAccessAsync();

    /// <summary>설정 비밀번호로 다른 작업을 인증합니다.</summary>
    /// <param name="message">무엇을 하려는지 알리는 문구</param>
    /// <returns>비밀번호가 맞으면 true, 취소하면 false</returns>
    Task<bool> RequestAsync(string title, string message);
}
