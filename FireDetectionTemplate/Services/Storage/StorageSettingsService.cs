using System.Globalization;
using FireDetectionTemplate.Models.Storage;
using FireDetectionTemplate.Services.Configuration;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Services.Storage;

/// <summary>
/// 저장 보관 기간·여유 공간 기준을 읽고 씁니다. 저장 작업은 <see cref="Current"/>를 정리할 때마다 읽습니다.
/// </summary>
public interface IStorageSettingsService
{
    StorageSettings Current { get; }

    /// <summary>저장하면 발생합니다 (저장 작업이 바로 한 번 정리하도록).</summary>
    event EventHandler? Changed;

    void Load();

    /// <exception cref="ConfigValidationException">범위를 벗어난 값</exception>
    Task SaveAsync(StorageSettings settings);
}

public sealed class StorageSettingsService : IStorageSettingsService
{
    private readonly MonitoringConfigRepository _repository;
    private readonly ILogger<StorageSettingsService> _logger;
    private volatile StorageSettings _current = StorageSettings.Default;

    public StorageSettingsService(MonitoringConfigRepository repository, ILogger<StorageSettingsService> logger)
    {
        _repository = repository;
        _logger = logger;
    }

    public StorageSettings Current => _current;

    public event EventHandler? Changed;

    public void Load()
    {
        var values = _repository.GetSettings();
        var d = StorageSettings.Default;
        var loaded = new StorageSettings(
            ReadInt(values, SettingKeys.TelemetryRetentionDays, d.TelemetryRetentionDays),
            ReadInt(values, SettingKeys.SummaryRetentionDays, d.SummaryRetentionDays),
            ReadInt(values, SettingKeys.SampleRetentionDays, d.SampleRetentionDays),
            ReadInt(values, SettingKeys.MinFreeSpaceGb, d.MinFreeSpaceGb));

        // DB를 직접 고친 값이 범위를 벗어나면 기본값으로 (측정값을 너무 일찍 지우지 않게)
        var errors = StorageSettingsValidator.Validate(loaded);
        if (errors.Count > 0)
        {
            foreach (var error in errors) _logger.LogWarning("저장된 저장 설정 문제: {Error} (기본값 사용)", error);
            loaded = d;
        }

        _current = loaded;
        _logger.LogInformation("저장 설정: 측정값 {Telemetry}일, 구역 요약 {Summary}일, 경보 정밀 기록 {Samples}일, 최소 여유 공간 {FreeGb}GB",
            loaded.TelemetryRetentionDays, loaded.SummaryRetentionDays, loaded.SampleRetentionDays, loaded.MinFreeSpaceGb);
    }

    public async Task SaveAsync(StorageSettings settings)
    {
        var errors = StorageSettingsValidator.Validate(settings);
        if (errors.Count > 0) throw new ConfigValidationException(errors);

        await Task.Run(() => _repository.SetSettings(
        [
            new(SettingKeys.TelemetryRetentionDays, Format(settings.TelemetryRetentionDays)),
            new(SettingKeys.SummaryRetentionDays, Format(settings.SummaryRetentionDays)),
            new(SettingKeys.SampleRetentionDays, Format(settings.SampleRetentionDays)),
            new(SettingKeys.MinFreeSpaceGb, Format(settings.MinFreeSpaceGb)),
        ]));

        _current = settings;
        _logger.LogInformation("저장 설정 변경: 측정값 {Telemetry}일, 구역 요약 {Summary}일, 경보 정밀 기록 {Samples}일, 최소 여유 공간 {FreeGb}GB",
            settings.TelemetryRetentionDays, settings.SummaryRetentionDays, settings.SampleRetentionDays, settings.MinFreeSpaceGb);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static int ReadInt(IReadOnlyDictionary<string, string> values, string key, int fallback)
        => values.TryGetValue(key, out var text) && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : fallback;

    private static string Format(int value) => value.ToString(CultureInfo.InvariantCulture);
}

public static class StorageSettingsValidator
{
    public const string Section = "저장";

    public static IReadOnlyList<ConfigValidationError> Validate(StorageSettings s)
    {
        var errors = new List<ConfigValidationError>();
        Range(errors, "측정값 보관", s.TelemetryRetentionDays, StorageSettings.MinTelemetryRetentionDays, StorageSettings.MaxRetentionDays, "일");
        Range(errors, "구역 요약 보관", s.SummaryRetentionDays, StorageSettings.MinLongRetentionDays, StorageSettings.MaxRetentionDays, "일");
        Range(errors, "경보 정밀 기록 보관", s.SampleRetentionDays, StorageSettings.MinLongRetentionDays, StorageSettings.MaxRetentionDays, "일");
        Range(errors, "최소 여유 공간", s.MinFreeSpaceGb, 1, StorageSettings.MaxFreeSpaceGb, "GB");
        return errors;
    }

    private static void Range(List<ConfigValidationError> errors, string field, int value, int min, int max, string unit)
    {
        if (value < min || value > max)
            errors.Add(new ConfigValidationError(Section, $"{field}은(는) {min}~{max:N0}{unit} 사이여야 합니다."));
    }
}
