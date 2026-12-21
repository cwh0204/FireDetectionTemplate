namespace FireDetectionTemplate.Services.Configuration;

/// <summary>
/// <c>app_settings</c> 테이블의 키입니다. 저장된 키 이름이므로 바꾸지 않습니다.
/// </summary>
public static class SettingKeys
{
    public const string HighTemperature = "threshold.high_temperature";
    public const string WarningTemperature = "threshold.warning_temperature";
    public const string DeltaTemperature = "threshold.delta_temperature";

    // 저장 (없으면 StorageSettings.Default)
    public const string TelemetryRetentionDays = "storage.telemetry_retention_days";
    public const string SummaryRetentionDays = "storage.summary_retention_days";
    public const string SampleRetentionDays = "storage.sample_retention_days";
    public const string MinFreeSpaceGb = "storage.min_free_space_gb";

    /// <summary>설정 화면 비밀번호 SHA-256 해시. 없으면 초기 비밀번호를 사용합니다.</summary>
    public const string SettingsPasswordHash = "security.settings_password_hash";

    // 화면 표시 (없으면 DisplaySettings.Default). 로고 그림은 Data\logo.png 파일
    /// <summary>상단 바 시스템 이름. 비어 있으면 기본 이름</summary>
    public const string DisplaySystemName = "display.system_name";

    /// <summary>"1"이면 로고 뒤에 흰 바탕</summary>
    public const string DisplayLogoOnWhite = "display.logo_on_white";
}
