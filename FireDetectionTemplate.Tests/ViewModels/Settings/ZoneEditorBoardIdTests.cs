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
    [InlineData("16", "16", "번호는 1~16연, 0~15단이 됩니다.")]
    [InlineData("70", "13", "번호는 1~70연, 0~12단이 됩니다.")]
    [InlineData("16", "1", "번호는 1~16연, 0~0단이 됩니다.")]
    [InlineData("16", "17", "단은 16개(0~15단)까지 넣을 수 있습니다.")]
    [InlineData("16", "", "단은 16개(0~15단)까지 넣을 수 있습니다.")]
    public void 개수를_넣으면_실제_연_단_번호를_알려_준다(string bays, string levels, string expected)
    {
        var editor = Editor("001");
        editor.BayCountText = bays;
        editor.LevelCountText = levels;

        Assert.Equal(expected, editor.NumberRange);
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
