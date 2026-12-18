using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Services.Configuration;
using FireDetectionTemplate.Tests.TestSupport;
using static FireDetectionTemplate.Tests.TestSupport.ConfigSamples;

namespace FireDetectionTemplate.Tests.Services.Configuration;

public sealed class MonitoringConfigRepositoryTests : IDisposable
{
    private readonly TestDatabase _database = new();
    private readonly MonitoringConfigRepository _repository;

    public MonitoringConfigRepositoryTests()
    {
        _repository = new MonitoringConfigRepository(_database.Factory);
    }

    public void Dispose() => _database.Dispose();

    [Fact]
    public void 처음에는_기본_채널과_기본_임계치가_있다()
    {
        var config = _repository.Load();

        var channel = Assert.Single(config.Channels);
        Assert.Equal("CRP 수신", channel.Name);
        Assert.Equal(TransportKind.TcpServer, channel.Transport);
        Assert.Equal(ProtocolKind.Crp, channel.Protocol);
        Assert.Equal(5000, channel.Port);
        Assert.Equal(12, channel.OfflineTimeoutSeconds);
        Assert.True(channel.IsEnabled);
        Assert.Empty(config.Zones);
        Assert.Equal(ThresholdSettings.Default, config.Thresholds);
        Assert.Empty(MonitoringConfigValidator.Validate(config));
    }

    [Fact]
    public void 새_채널과_그_채널을_쓰는_새_구역을_저장하면_id를_발급하고_참조를_바꾼다()
    {
        var existing = _repository.Load();
        var config = existing with
        {
            Channels = [.. existing.Channels, CrpChannel(id: -1, name: "새 채널", port: 5001)],
            Zones = [Zone(0, "1라인", 20, 13, channelId: -1, "001", "002")],
        };

        var saved = _repository.Save(config);
        var loaded = _repository.Load();

        int newChannelId = saved.Channels[1].Id;
        Assert.True(newChannelId > existing.Channels[0].Id);
        var zone = Assert.Single(loaded.Zones);
        Assert.True(zone.Id > 0);
        Assert.Equal(newChannelId, zone.ChannelId);
        Assert.Equal(["001", "002"], zone.BoardIds);
        Assert.Equal(saved.Zones[0].Id, zone.Id);
    }

    [Fact]
    public void 같은_설정을_여러_번_저장해도_그대로_읽힌다()
    {
        var first = _repository.Save(TwoLines());
        _repository.Save(first);
        var second = _repository.Save(first);

        var loaded = _repository.Load();

        Assert.Equal(second.Channels, loaded.Channels);
        Assert.Equal(second.Zones.Select(z => (z.Id, z.Name, z.BayCount, z.LevelCount, z.ChannelId)),
                     loaded.Zones.Select(z => (z.Id, z.Name, z.BayCount, z.LevelCount, z.ChannelId)));
        Assert.Equal(["001", "002", "003", "004", "005"], loaded.Zones[0].BoardIds);
        Assert.Equal(["101", "102", "103", "104"], loaded.Zones[1].BoardIds);
    }

    [Fact]
    public void 구역_순서를_바꾸면_바뀐_순서로_읽힌다()
    {
        var saved = _repository.Save(TwoLines());

        _repository.Save(saved with { Zones = [saved.Zones[1], saved.Zones[0]] });

        Assert.Equal(["2라인", "1라인"], _repository.Load().Zones.Select(z => z.Name));
    }

    [Fact]
    public void 지운_구역의_id는_다시_쓰지_않는다()
    {
        var saved = _repository.Save(TwoLines() with { Zones = [Zone(0, "A", 16, 13, 1, "001")] });
        int deletedId = saved.Zones[0].Id;

        _repository.Save(saved with { Zones = [] });
        var again = _repository.Save(saved with { Zones = [Zone(0, "B", 16, 13, 1, "001")] });

        Assert.NotEqual(deletedId, again.Zones[0].Id);
    }

    [Fact]
    public void 임계치_소수점이_그대로_저장된다()
    {
        _repository.Save(TwoLines() with { Thresholds = new ThresholdSettings(57.5, 42.25, 7.5) });

        Assert.Equal(new ThresholdSettings(57.5, 42.25, 7.5), _repository.Load().Thresholds);
    }

    [Fact]
    public void 전체_설정_키를_쓰고_덮어쓸_수_있다()
    {
        Assert.Null(_repository.GetSetting("test.key"));

        _repository.SetSetting("test.key", "a");
        _repository.SetSetting("test.key", "b");

        Assert.Equal("b", _repository.GetSetting("test.key"));
    }

    [Fact]
    public void 중복된_id가_있으면_저장하지_않고_이전_설정이_남는다()
    {
        var before = _repository.Save(TwoLines());
        var broken = before with { Zones = [before.Zones[0], before.Zones[0] with { Name = "복제" }] };

        Assert.Throws<ArgumentException>(() => _repository.Save(broken));

        Assert.Equal(["1라인", "2라인"], _repository.Load().Zones.Select(z => z.Name));
    }
}
