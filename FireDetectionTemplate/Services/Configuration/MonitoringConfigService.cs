using FireDetectionTemplate.Models.Configuration;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Services.Configuration;

public sealed class MonitoringConfigService : IMonitoringConfigService
{
    private readonly MonitoringConfigRepository _repository;
    private readonly ILogger<MonitoringConfigService> _logger;
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private volatile MonitoringConfig _current = MonitoringConfig.Empty;

    public MonitoringConfigService(MonitoringConfigRepository repository, ILogger<MonitoringConfigService> logger)
    {
        _repository = repository;
        _logger = logger;
    }

    public MonitoringConfig Current => _current;

    public event EventHandler<MonitoringConfigChangedEventArgs>? ConfigChanged;

    public void Load()
    {
        _current = _repository.Load();

        _logger.LogInformation("감시 설정 읽음: 채널 {ChannelCount}개, 구역 {ZoneCount}개, 감지기 {DetectorCount}개",
            _current.Channels.Count, _current.Zones.Count, _current.TotalDetectorCount);

        // DB를 직접 고쳤거나 예전 버전에서 저장한 설정일 수 있으므로 시작할 때도 검사 결과를 남긴다.
        foreach (var error in MonitoringConfigValidator.Validate(_current))
        {
            _logger.LogWarning("저장된 감시 설정 문제: {Error}", error);
        }
    }

    public async Task<MonitoringConfig> SaveAsync(MonitoringConfig config)
    {
        var errors = MonitoringConfigValidator.Validate(config);
        if (errors.Count > 0)
            throw new ConfigValidationException(errors);

        await _saveLock.WaitAsync();
        try
        {
            var previous = _current;
            var saved = await Task.Run(() => _repository.Save(config));
            _current = saved;

            _logger.LogInformation("감시 설정 저장: 채널 {ChannelCount}개, 구역 {ZoneCount}개, 감지기 {DetectorCount}개",
                saved.Channels.Count, saved.Zones.Count, saved.TotalDetectorCount);

            ConfigChanged?.Invoke(this, new MonitoringConfigChangedEventArgs(previous, saved));
            return saved;
        }
        finally
        {
            _saveLock.Release();
        }
    }
}
