using FireDetectionTemplate.Models.Configuration;

namespace FireDetectionTemplate.Services.Configuration;

/// <summary>
/// 현재 감시 설정을 제공하고, 저장하면 변경을 알립니다.
/// </summary>
/// <remarks>
/// 통신(3단계)·감시 화면(6단계)은 <see cref="ConfigChanged"/>를 받아 재시작 없이 반영합니다 (Docs/설계.md 5절).
/// </remarks>
public interface IMonitoringConfigService
{
    /// <summary>현재 설정. 저장할 때 통째로 바뀌는 불변 객체이므로 어느 스레드에서 읽어도 됩니다.</summary>
    MonitoringConfig Current { get; }

    /// <summary>DB에서 설정을 읽습니다. 프로그램 시작 시 DB 스키마 준비 후 한 번 호출합니다.</summary>
    void Load();

    /// <summary>
    /// 검사 후 저장하고 <see cref="ConfigChanged"/>를 발생시킵니다.
    /// </summary>
    /// <exception cref="ConfigValidationException">검사에서 문제가 발견된 경우 (저장하지 않음)</exception>
    /// <returns>id가 발급된 저장 결과</returns>
    Task<MonitoringConfig> SaveAsync(MonitoringConfig config);

    /// <summary>저장이 끝나면 발생합니다. <see cref="SaveAsync"/>를 호출한 스레드에서 발생합니다.</summary>
    event EventHandler<MonitoringConfigChangedEventArgs>? ConfigChanged;
}

public sealed class MonitoringConfigChangedEventArgs(MonitoringConfig previous, MonitoringConfig current) : EventArgs
{
    public MonitoringConfig Previous { get; } = previous;
    public MonitoringConfig Current { get; } = current;
}

/// <summary>
/// 저장 전 검사에서 문제가 발견되어 저장하지 않았습니다.
/// </summary>
public sealed class ConfigValidationException(IReadOnlyList<ConfigValidationError> errors)
    : Exception("설정에 문제가 있어 저장하지 않았습니다.\n" + string.Join("\n", errors))
{
    public IReadOnlyList<ConfigValidationError> Errors { get; } = errors;
}
