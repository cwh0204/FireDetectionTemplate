using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Storage;
using FireDetectionTemplate.Services.Configuration;

namespace FireDetectionTemplate.Tests.Services.Configuration;

public class SettingsFileTests
{
    private static readonly DateTimeOffset ExportedAt = new(2026, 12, 23, 10, 0, 0, TimeSpan.FromHours(9));

    private static readonly MonitoringConfig Saved = new(
        [
            new ChannelConfig(3, "CRP 수신", TransportKind.TcpServer, ProtocolKind.Crp, 5000, null, null, null, 12, true),
            new ChannelConfig(4, "예비", TransportKind.TcpServer, ProtocolKind.Crp, 5001, null, null, null, 30, false),
        ],
        [
            new ZoneConfig(7, "1라인", DetectorKind.SmokeTemperature, 20, 13, 3, ["001", "002"]),
            new ZoneConfig(9, "2라인", DetectorKind.SmokeTemperature, 16, 16, 4, ["001"]),
        ],
        new ThresholdSettings(62.5, 44.5, 9.5));

    private static readonly StorageSettings Storage = new(60, 200, 300, 20);

    private static string Json => SettingsFile.Serialize(Saved, Storage, ExportedAt);

    private static void AssertSame(MonitoringConfig expected, MonitoringConfig actual)
    {
        Assert.Equal(expected.Channels, actual.Channels);
        Assert.Equal(expected.Thresholds, actual.Thresholds);
        Assert.Equal(expected.Zones.Count, actual.Zones.Count);
        for (int i = 0; i < expected.Zones.Count; i++)
        {
            Assert.Equal(expected.Zones[i].BoardIds, actual.Zones[i].BoardIds);
            Assert.Equal(expected.Zones[i], actual.Zones[i] with { BoardIds = expected.Zones[i].BoardIds });
        }
    }

    [Fact]
    public void 같은_PC에서_내보낸_파일을_불러오면_그대로다()
    {
        var imported = SettingsFile.Parse(Json, Saved);

        AssertSame(Saved, imported.Config);
        Assert.Equal(Storage, imported.Storage);
    }

    [Fact]
    public void 다른_PC에서는_새_항목이_되고_구역의_채널_연결은_유지된다()
    {
        var config = SettingsFile.Parse(Json, MonitoringConfig.Empty).Config;

        Assert.Equal([-1, -2], config.Channels.Select(c => c.Id));
        Assert.Equal([0, 0], config.Zones.Select(z => z.Id));
        Assert.Equal([-1, -2], config.Zones.Select(z => z.ChannelId));
        Assert.Empty(MonitoringConfigValidator.Validate(config));
    }

    [Fact]
    public void 이름이_같은_항목만_기존_id를_쓴다()
    {
        var current = Saved with
        {
            Channels = [Saved.Channels[0] with { Id = 50, Name = "crp 수신" }],
            Zones = [Saved.Zones[1] with { Id = 60, ChannelId = 50 }],
        };

        var config = SettingsFile.Parse(Json, current).Config;

        Assert.Equal([50, -1], config.Channels.Select(c => c.Id));
        Assert.Equal([0, 60], config.Zones.Select(z => z.Id));
        Assert.Equal([50, -1], config.Zones.Select(z => z.ChannelId));
    }

    [Fact]
    public void 파일에_같은_이름이_둘이면_id를_나눠_갖지_않고_검사에서_걸린다()
    {
        string json = Json.Replace("\"2라인\"", "\"1라인\"").Replace("\"예비\"", "\"CRP 수신\"");

        var config = SettingsFile.Parse(json, Saved).Config;

        Assert.Equal([7, 0], config.Zones.Select(z => z.Id));
        Assert.Equal([3, -1], config.Channels.Select(c => c.Id));
        Assert.Contains(MonitoringConfigValidator.Validate(config), e => e.Message.Contains("같은 이름"));
    }

    [Fact]
    public void 파일에_없는_채널을_쓰는_구역은_채널_선택_오류가_된다()
    {
        var config = SettingsFile.Parse(Json.Replace("\"channel\": \"예비\"", "\"channel\": \"없음\""), Saved).Config;

        Assert.Equal(0, config.Zones[1].ChannelId);
        Assert.Contains(MonitoringConfigValidator.Validate(config), e => e.Message.Contains("채널을 선택"));
    }

    [Fact]
    public void 범위를_벗어난_값은_읽되_저장_전_검사에서_걸린다()
    {
        var config = SettingsFile.Parse(Json.Replace("\"levelCount\": 13", "\"levelCount\": 17"), Saved).Config;

        Assert.Contains(MonitoringConfigValidator.Validate(config), e => e.Message.Contains("마지막 단 번호"));
    }

    [Fact]
    public void 장비_IP와_시리얼_값도_그대로_옮긴다()
    {
        var config = Saved with
        {
            Channels =
            [
                Saved.Channels[0] with { Transport = TransportKind.TcpClient, RemoteHost = "10.0.0.5" },
                Saved.Channels[1] with { Transport = TransportKind.Serial, Port = 0, SerialPortName = "COM3", BaudRate = 9600 },
            ],
        };

        AssertSame(config, SettingsFile.Parse(SettingsFile.Serialize(config, Storage, ExportedAt), config).Config);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ \"format\": ")]
    public void 깨진_파일은_거부한다(string json) => AssertRejected(json, "깨졌거나");

    [Theory]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{ \"format\": 1 }")]
    [InlineData("{ \"format\": \"Other\", \"version\": 1 }")]
    public void 다른_프로그램의_파일은_거부한다(string json) => AssertRejected(json, "내보낸 설정 파일이 아닙니다");

    [Theory]
    [InlineData("\"version\": 2")]
    [InlineData("\"version\": 99, \"extra\": {}")]
    public void 더_새_버전의_파일은_거부한다(string version)
        => AssertRejected(Json.Replace("\"version\": 1", version), "더 새 버전");

    [Theory]
    [InlineData("\"version\": 0")]
    [InlineData("\"version\": \"1\"")]
    [InlineData("\"version\": 1.5")]
    public void 버전을_알_수_없으면_거부한다(string version)
        => AssertRejected(Json.Replace("\"version\": 1", version), "버전을 알 수 없어");

    [Theory]
    [InlineData("\"levelCount\": 13", "\"other\": 13")]               // 빠진 항목을 0으로 채우지 않는다
    [InlineData("\"levelCount\": 13", "\"levelCount\": \"십삼\"")]
    [InlineData("\"name\": \"1라인\"", "\"name\": null")]
    [InlineData("\"thresholds\": {", "\"other\": {")]
    [InlineData("\"storage\": {", "\"other\": {")]
    [InlineData("\"transport\": \"TcpServer\"", "\"transport\": \"Unknown\"")]
    [InlineData("\"transport\": \"TcpServer\"", "\"transport\": 1")]
    [InlineData("\"002\"", "null")]
    public void 빠지거나_잘못된_항목이_있으면_거부한다(string original, string changed)
    {
        Assert.Contains(original, Json);
        AssertRejected(Json.Replace(original, changed), "빠진 항목");
    }

    private static void AssertRejected(string json, string message)
        => Assert.Contains(message, Assert.Throws<SettingsFileException>(() => SettingsFile.Parse(json, Saved)).Message);
}
