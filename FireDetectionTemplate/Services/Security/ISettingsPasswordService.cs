namespace FireDetectionTemplate.Services.Security;

/// <summary>
/// 설정 화면 진입 비밀번호를 확인·변경합니다. 비밀번호는 SHA-256 해시로만 저장합니다.
/// </summary>
/// <remarks>
/// 초기 비밀번호는 <see cref="SettingsPasswordService.InitialPassword"/>입니다. 인증 화면에는 초기 비밀번호를 표시하지 않습니다.
/// </remarks>
public interface ISettingsPasswordService
{
    bool Verify(string password);

    /// <summary>비밀번호를 바꿉니다. 실패하면 사유를 반환하고, 성공하면 null을 반환합니다.</summary>
    string? TryChange(string currentPassword, string newPassword, string confirmPassword);
}
