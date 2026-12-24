using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Services.Configuration;
using static FireDetectionTemplate.Tests.TestSupport.ConfigSamples;

namespace FireDetectionTemplate.Tests.Services.Configuration;

public sealed class MonitoringConfigValidatorTests
{
    private static IReadOnlyList<ConfigValidationError> Validate(MonitoringConfig config)
        => MonitoringConfigValidator.Validate(config);

    private static void AssertSingleError(MonitoringConfig config, string expectedFragment)
    {
        var errors = Validate(config);
        Assert.True(errors.Count == 1, $"오류 1개를 기대했지만 {errors.Count}개: {string.Join(" / ", errors)}");
        Assert.Contains(expectedFragment, errors[0].Message);
    }

    [Fact]
    public void 정상_설정은_오류가_없다()
    {
        Assert.Empty(Validate(TwoLines()));
    }

    [Fact]
    public void 빈_설정도_저장할_수_있다()
    {
        Assert.Empty(Validate(MonitoringConfig.Empty));
    }

    // ---- 채널 ----

    [Theory]
    [InlineData(0)]
    [InlineData(65536)]
    public void 포트_범위를_벗어나면_오류(int port)
    {
        var config = TwoLines() with { Channels = [CrpChannel(port: port)] };
        AssertSingleError(config, "포트");
    }

    [Fact]
    public void 사용_중인_채널끼리_같은_포트를_열면_오류()
    {
        var config = TwoLines() with { Channels = [CrpChannel(1, "A"), CrpChannel(2, "B")] };
        AssertSingleError(config, "포트 5000번");
    }

    [Fact]
    public void 사용하지_않는_채널은_포트가_겹쳐도_된다()
    {
        var config = TwoLines() with { Channels = [CrpChannel(1, "A"), CrpChannel(2, "B", enabled: false)] };
        Assert.Empty(Validate(config));
    }

    [Fact]
    public void 구현되지_않은_전송_방식이면_오류()
    {
        var config = TwoLines() with { Channels = [CrpChannel() with { Transport = TransportKind.UdpListener }] };
        AssertSingleError(config, "지원하지 않습니다");
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3601)]
    public void 통신_두절_판정_시간_범위를_벗어나면_오류(int seconds)
    {
        var config = TwoLines() with { Channels = [CrpChannel() with { OfflineTimeoutSeconds = seconds }] };
        AssertSingleError(config, "통신 두절");
    }

    [Fact]
    public void 채널_이름이_겹치면_오류()
    {
        var config = TwoLines() with { Channels = [CrpChannel(1, "CRP"), CrpChannel(2, " crp ", port: 5001)] };
        AssertSingleError(config, "같은 이름");
    }

    // ---- 구역 ----

    [Fact]
    public void 보드_수가_연_수와_맞지_않으면_오류()
    {
        var config = TwoLines() with { Zones = [Zone(1, "1라인", 70, 13, 1, "001", "002", "003", "004")] };
        AssertSingleError(config, "CRP 5개가 필요");
    }

    [Theory]
    [InlineData("1")]
    [InlineData("0001")]
    [InlineData("0a1")]
    [InlineData("")]
    public void 보드_ID가_숫자_3자리가_아니면_오류(string boardId)
    {
        var config = TwoLines() with { Zones = [Zone(1, "1라인", 16, 13, 1, boardId)] };
        AssertSingleError(config, "숫자 3자리");
    }

    [Fact]
    public void 같은_채널에서_보드_ID가_겹치면_오류()
    {
        var config = TwoLines() with
        {
            Zones = [Zone(1, "A", 16, 13, 1, "001"), Zone(2, "B", 16, 13, 1, "001")],
        };
        AssertSingleError(config, "CRP ID 001");
    }

    [Fact]
    public void 다른_채널이면_보드_ID가_같아도_된다()
    {
        var config = new MonitoringConfig(
            [CrpChannel(1, "A", 5000), CrpChannel(2, "B", 5001)],
            [Zone(1, "A", 16, 13, 1, "001"), Zone(2, "B", 16, 13, 2, "001")],
            ThresholdSettings.Default);

        Assert.Empty(Validate(config));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(17)]
    public void 단_수가_1에서_16을_벗어나면_오류(int levels)
    {
        var config = TwoLines() with { Zones = [Zone(1, "1라인", 16, levels, 1, "001")] };
        AssertSingleError(config, "마지막 단 번호");
    }

    [Fact]
    public void 단_수_16은_허용된다()
    {
        var config = TwoLines() with { Zones = [Zone(1, "1라인", 16, 16, 1, "001")] };
        Assert.Empty(Validate(config));
    }

    [Fact]
    public void 없는_채널을_고르면_오류()
    {
        var config = TwoLines() with { Zones = [Zone(1, "1라인", 16, 13, channelId: 99, "001")] };
        AssertSingleError(config, "채널을 선택");
    }

    [Fact]
    public void 아직_지원하지_않는_3종_감지기는_오류()
    {
        var zone = Zone(1, "1라인", 16, 13, 1, "001") with { DetectorKind = DetectorKind.SmokeTemperatureGas };
        var errors = Validate(TwoLines() with { Zones = [zone] });

        Assert.Contains(errors, e => e.Message.Contains("아직 지원하지 않습니다"));
    }

    [Fact]
    public void 구역_이름이_비어_있으면_오류()
    {
        var config = TwoLines() with { Zones = [Zone(1, "  ", 16, 13, 1, "001")] };
        AssertSingleError(config, "이름을 입력");
    }

    // ---- 임계치 ----

    [Theory]
    [InlineData(60, 60)]
    [InlineData(60, 70)]
    public void 주의_온도가_고온_화재_온도보다_낮지_않으면_오류(double high, double warning)
    {
        var config = TwoLines() with { Thresholds = new ThresholdSettings(high, warning, 10) };
        AssertSingleError(config, "주의 온도는 고온 화재 온도보다 낮아야");
    }

    [Fact]
    public void 편차가_0_이하이면_오류()
    {
        var config = TwoLines() with { Thresholds = new ThresholdSettings(60, 45, 0) };
        AssertSingleError(config, "평균 대비 편차");
    }
}
