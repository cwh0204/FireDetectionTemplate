namespace FireDetectionTemplate.Services.Configuration;

/// <summary>
/// <c>app_settings</c> 테이블의 키입니다. 저장된 키 이름이므로 바꾸지 않습니다.
/// </summary>
public static class SettingKeys
{
    public const string HighTemperature = "threshold.high_temperature";
    public const string WarningTemperature = "threshold.warning_temperature";
    public const string DeltaTemperature = "threshold.delta_temperature";

    /// <summary>설정 화면 비밀번호 SHA-256 해시. 없으면 초기 비밀번호를 사용합니다.</summary>
    public const string SettingsPasswordHash = "security.settings_password_hash";
}
