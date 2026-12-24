using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Services.Configuration;
using FireDetectionTemplate.ViewModels.Settings;

namespace FireDetectionTemplate.Tests.ViewModels.Settings;

public class ZoneEditorBoardIdTests
{
    private static ZoneEditorViewModel Editor(params string[] boardIds) => new(
        new ZoneConfig(1, "1라인", DetectorKind.SmokeTemperature, boardIds.Length * CrpLimits.BaysPerBoard, 14, 1, boardIds),
        channel: null,
        suggestFirstBoardId: _ => "001",
        onChanged: () => { });

    [Theory]
    [InlineData("1", "001")]
    [InlineData("12", "012")]
    [InlineData(" 7 ", "007")]
    [InlineData("001", "001")]
    [InlineData("123", "123")]
    public void 짧게_입력한_보드_ID는_3자리로_채운다(string input, string expected)
    {
        var editor = Editor("999");
        editor.Boards[0].BoardId = input;

        string saved = Assert.Single(editor.ToConfig([]).BoardIds);

        Assert.Equal(expected, saved);
        Assert.True(MonitoringConfigValidator.IsValidBoardId(saved));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("A1")]
    [InlineData("-1")]
    [InlineData("1 2")]
    [InlineData("１")] // 전각 숫자
    [InlineData("1234")]
    public void 숫자가_아니거나_너무_길면_여전히_오류다(string input)
    {
        var editor = Editor("999");
        editor.Boards[0].BoardId = input;

        Assert.False(MonitoringConfigValidator.IsValidBoardId(Assert.Single(editor.ToConfig([]).BoardIds)));
    }

    [Fact]
    public void 자릿수만_다른_같은_번호는_중복으로_잡는다()
    {
        var editor = Editor("001", "002");
        editor.Boards[1].BoardId = "1";
        var channel = new ChannelConfig(1, "CRP", TransportKind.TcpServer, ProtocolKind.Crp, 5000, null, null, null, 12, true);
        var config = new MonitoringConfig([channel], [editor.ToConfig([]) with { ChannelId = 1 }], ThresholdSettings.Default);

        var error = Assert.Single(MonitoringConfigValidator.Validate(config));

        Assert.Contains("CRP ID 001", error.ToString());
    }

    [Theory]
    [InlineData("15", "단은 0부터 세므로 0~15단, 모두 16개입니다.")]
    [InlineData("14", "단은 0부터 세므로 0~14단, 모두 15개입니다.")]
    [InlineData("0", "단은 0부터 세므로 0~0단, 모두 1개입니다.")]
    [InlineData("16", "마지막 단 번호는 15까지 넣을 수 있습니다 (0~15단).")]
    [InlineData("-1", "마지막 단 번호는 15까지 넣을 수 있습니다 (0~15단).")]
    [InlineData("", "마지막 단 번호는 15까지 넣을 수 있습니다 (0~15단).")]
    public void 마지막_단_번호를_넣으면_단_범위와_개수를_알려_준다(string lastLevel, string expected)
    {
        var editor = Editor("001");
        editor.LastLevelText = lastLevel;

        Assert.Equal(expected, editor.NumberRange);
    }

    [Fact]
    public void 단은_마지막_번호로_보여_주고_개수로_저장한다()
    {
        var editor = Editor("001"); // 단 14개

        Assert.Equal("13", editor.LastLevelText);
        Assert.Equal(14, editor.ToConfig([]).LevelCount); // 고치지 않으면 그대로

        editor.LastLevelText = "14";

        Assert.Equal(15, editor.ToConfig([]).LevelCount);
        Assert.Equal("1~16연 × 0~14단 · 감지기 240개", editor.Summary);
    }

    [Theory]
    [InlineData("0", true)]
    [InlineData("15", true)]
    [InlineData("16", false)]
    [InlineData("-1", false)]
    public void 마지막_단_번호는_0부터_15까지만_저장된다(string lastLevel, bool valid)
    {
        var editor = Editor("001");
        editor.LastLevelText = lastLevel;
        var channel = new ChannelConfig(1, "CRP", TransportKind.TcpServer, ProtocolKind.Crp, 5000, null, null, null, 12, true);
        var config = new MonitoringConfig([channel], [editor.ToConfig([]) with { ChannelId = 1 }], ThresholdSettings.Default);

        Assert.Equal(valid, MonitoringConfigValidator.Validate(config).Count == 0);
    }

    [Fact]
    public void 짧은_번호_다음_칸에는_이어지는_3자리_번호를_넣는다()
    {
        var editor = Editor("999");
        editor.Boards[0].BoardId = "7";

        editor.BayCountText = "32";

        Assert.Equal("008", editor.Boards[1].BoardId);
    }
}
