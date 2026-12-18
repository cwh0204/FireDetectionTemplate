using System.Security.Cryptography;
using System.Text;
using FireDetectionTemplate.Services.Configuration;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Services.Security;

public sealed class SettingsPasswordService : ISettingsPasswordService
{
    /// <summary>저장된 비밀번호가 없을 때 쓰는 초기 비밀번호</summary>
    public const string InitialPassword = "0000";

    public const int MinLength = 4;

    private readonly MonitoringConfigRepository _repository;
    private readonly ILogger<SettingsPasswordService> _logger;

    public SettingsPasswordService(MonitoringConfigRepository repository, ILogger<SettingsPasswordService> logger)
    {
        _repository = repository;
        _logger = logger;
    }

    public bool Verify(string password)
    {
        if (string.IsNullOrEmpty(password)) return false;

        string storedHash = _repository.GetSetting(SettingKeys.SettingsPasswordHash) ?? Hash(InitialPassword);
        bool matched = CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(storedHash),
            Encoding.ASCII.GetBytes(Hash(password)));

        if (!matched)
        {
            _logger.LogWarning("설정 화면 비밀번호 불일치");
        }

        return matched;
    }

    public string? TryChange(string currentPassword, string newPassword, string confirmPassword)
    {
        if (!Verify(currentPassword))
            return "현재 비밀번호가 일치하지 않습니다.";

        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < MinLength)
            return $"새 비밀번호는 {MinLength}자 이상 입력하세요.";

        if (newPassword != confirmPassword)
            return "새 비밀번호와 확인 입력이 다릅니다.";

        _repository.SetSetting(SettingKeys.SettingsPasswordHash, Hash(newPassword));
        _logger.LogInformation("설정 화면 비밀번호 변경");
        return null;
    }

    public static string Hash(string password)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(password)));
}
