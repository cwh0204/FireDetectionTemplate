using CrpSimulator;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Services.Configuration;
using FireDetectionTemplate.Services.Storage;
using FireDetectionTemplate.Tests.TestSupport;

namespace FireDetectionTemplate.Tests.Tools.CrpSimulator;

public sealed class ConfigSeederTests : IDisposable
{
    private readonly TempDirectory _directory = new();
    private readonly FixedTimeProvider _time = new(new DateTimeOffset(2026, 12, 18, 9, 30, 0, TimeSpan.Zero));

    public void Dispose() => _directory.Dispose();

    private string DatabasePath => _directory.Combine("app.duckdb");

    private MonitoringConfig Load()
    {
        using var factory = new DuckDbConnectionFactory(DatabasePath);
        return new MonitoringConfigRepository(factory).Load();
    }

    [Fact]
    public void DB가_없으면_새로_만들고_프로필을_저장한다()
    {
        var result = ConfigSeeder.Seed(DatabasePath, SimulatorProfile.Scale, 5000, _time);

        Assert.Null(result.BackupPath);
        var loaded = Load();
        Assert.Equal(6, loaded.Zones.Count);
        Assert.Equal(5560, loaded.TotalDetectorCount);
        Assert.Equal(["601", "602", "603", "604"], loaded.Zones[5].BoardIds);
        var channel = Assert.Single(loaded.Channels);
        Assert.Equal(5000, channel.Port);
        Assert.All(loaded.Zones, z => Assert.Equal(channel.Id, z.ChannelId));
        Assert.Empty(MonitoringConfigValidator.Validate(loaded));
    }

    [Fact]
    public void 기존_DB는_백업하고_임계치와_비밀번호는_그대로_둔다()
    {
        ConfigSeeder.Seed(DatabasePath, SimulatorProfile.Small, 5000, _time);
        int channelId;
        using (var factory = new DuckDbConnectionFactory(DatabasePath))
        {
            var repository = new MonitoringConfigRepository(factory);
            var config = repository.Load();
            channelId = config.Channels[0].Id;
            repository.Save(config with { Thresholds = new ThresholdSettings(70, 50, 15) });
            repository.SetSetting(SettingKeys.SettingsPasswordHash, "hash-value");
        }

        var result = ConfigSeeder.Seed(DatabasePath, SimulatorProfile.Scale, 5001, _time);

        Assert.NotNull(result.BackupPath);
        Assert.True(File.Exists(result.BackupPath));
        Assert.Contains("bak-20261218-", result.BackupPath);

        var loaded = Load();
        Assert.Equal(new ThresholdSettings(70, 50, 15), loaded.Thresholds);
        Assert.Equal(6, loaded.Zones.Count);
        Assert.Equal(channelId, loaded.Channels[0].Id); // 같은 채널을 다시 씀
        Assert.Equal(5001, loaded.Channels[0].Port);

        using var check = new DuckDbConnectionFactory(DatabasePath);
        Assert.Equal("hash-value", new MonitoringConfigRepository(check).GetSetting(SettingKeys.SettingsPasswordHash));
    }

    [Fact]
    public void 백업본은_덮어쓰기_전_설정을_담고_있다()
    {
        ConfigSeeder.Seed(DatabasePath, SimulatorProfile.Small, 5000, _time);
        _time.Advance(TimeSpan.FromSeconds(1));

        var result = ConfigSeeder.Seed(DatabasePath, SimulatorProfile.Scale, 5000, _time);

        using var factory = new DuckDbConnectionFactory(result.BackupPath!);
        var backup = new MonitoringConfigRepository(factory).Load();
        Assert.Single(backup.Zones);
    }
}
