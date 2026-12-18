using FireDetectionTemplate.Models.Storage;
using FireDetectionTemplate.Services.Configuration;
using FireDetectionTemplate.Services.Storage;
using FireDetectionTemplate.Tests.TestSupport;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Tests.Services.Storage;

public sealed class StorageSettingsServiceTests : IDisposable
{
    private readonly TestDatabase _database = new();
    private readonly MonitoringConfigRepository _repository;
    private readonly ListLogger _log = new();

    public StorageSettingsServiceTests()
    {
        _repository = new MonitoringConfigRepository(_database.Factory);
    }

    public void Dispose() => _database.Dispose();

    private StorageSettingsService Create() => new(_repository, new Logger<StorageSettingsService>(_log));

    [Fact]
    public void 저장한_적이_없으면_기본값이다()
    {
        var service = Create();
        service.Load();

        Assert.Equal(new StorageSettings(90, 365, 365, 10), service.Current);
    }

    [Fact]
    public async Task 저장하면_다시_읽어도_같고_변경을_알린다()
    {
        var service = Create();
        service.Load();
        int changed = 0;
        service.Changed += (_, _) => changed++;

        await service.SaveAsync(new StorageSettings(30, 180, 60, 20));

        var reloaded = Create();
        reloaded.Load();
        Assert.Equal(new StorageSettings(30, 180, 60, 20), reloaded.Current);
        Assert.Equal(1, changed);
    }

    [Theory]
    [InlineData(6, 365, 365, 10)]     // 측정값 최소 7일
    [InlineData(7, 29, 365, 10)]      // 구역 요약 최소 30일
    [InlineData(7, 30, 3651, 10)]     // 최대 3650일
    [InlineData(7, 30, 30, 0)]        // 여유 공간 최소 1GB
    public async Task 범위를_벗어나면_저장하지_않는다(int telemetry, int summary, int samples, int freeGb)
    {
        var service = Create();
        service.Load();

        await Assert.ThrowsAsync<ConfigValidationException>(() => service.SaveAsync(new StorageSettings(telemetry, summary, samples, freeGb)));
        Assert.Equal(StorageSettings.Default, service.Current);
    }

    [Fact]
    public void 경계값은_저장할_수_있다()
    {
        Assert.Empty(StorageSettingsValidator.Validate(new StorageSettings(7, 30, 30, 1)));
        Assert.Empty(StorageSettingsValidator.Validate(new StorageSettings(3650, 3650, 3650, 10_000)));
    }

    [Fact]
    public void DB에_범위_밖_값이_있으면_기본값을_쓰고_경고를_남긴다()
    {
        _repository.SetSetting(SettingKeys.TelemetryRetentionDays, "1");

        var service = Create();
        service.Load();

        Assert.Equal(StorageSettings.Default, service.Current);
        Assert.Contains(_log.At(LogLevel.Warning), m => m.Contains("측정값 보관"));
    }
}
