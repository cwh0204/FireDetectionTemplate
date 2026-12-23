using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Communication.Protocols;
using FireDetectionTemplate.Services.Communication.Protocols.Crp;
using FireDetectionTemplate.Tests.TestSupport;

namespace FireDetectionTemplate.Tests.Services.Communication;

public class CrpFrameParserTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);
    private readonly CrpFrameParser _parser = new();

    private FrameParseResult Parse(string text)
        => _parser.Parse(new RawFrame(1, "127.0.0.1:50000", Now, CrpFrames.Bytes(text)));

    private DeviceMessage ParseData(string text)
    {
        var result = Parse(text);
        Assert.True(result.Status == FrameParseStatus.Data, result.Reason);
        return result.Message!;
    }

    [Fact]
    public void 리셋_응답은_내용을_함께_돌려준다()
    {
        var result = Parse("(007RSR0103)");

        Assert.Equal((FrameParseStatus.Ignored, "007RSR0103"), (result.Status, result.CommandResponse));
        Assert.Null(Parse("(bad)").CommandResponse);
    }

    [Fact]
    public void 정상_프레임_16연_13단()
    {
        var message = ParseData(CrpFrames.Build("001", 16, 13));

        Assert.Equal("001", message.SourceId);
        Assert.Equal(16, message.ReportedBays);
        Assert.Equal(13, message.ReportedLevels);
        Assert.Equal(208, message.Points.Count);
        Assert.Equal(0, message.SkippedPoints);
        Assert.Equal(25.0, message.ModuleTemperature);

        var first = message.Points[0];
        Assert.Equal((1, 0), (first.LocalBay, first.LocalLevel));
        Assert.Equal(23.5, first.Temperature);
        Assert.Equal(ReportedCondition.Normal, first.Condition);
        Assert.Null(first.Smoke);
        Assert.Null(first.Gas);

        // 칸 순서: 1연 0단, 1연 1단, …, 1연 12단, 2연 0단
        Assert.Equal((1, 12), (message.Points[12].LocalBay, message.Points[12].LocalLevel));
        Assert.Equal((2, 0), (message.Points[13].LocalBay, message.Points[13].LocalLevel));
        Assert.Equal((16, 12), (message.Points[^1].LocalBay, message.Points[^1].LocalLevel));
    }

    [Fact]
    public void 원본_프레임을_보존한다()
    {
        string text = CrpFrames.Build("001", 1, 1);

        var message = ParseData(text);

        Assert.Equal(CrpFrames.Bytes(text), message.Raw.Bytes);
    }

    [Fact]
    public void 문서_규격의_6자리_칸도_받고_가스는_쓰지_않는다()
    {
        var message = ParseData(CrpFrames.Build("002", 2, 3, i => (300 + i, 0), width: 6));

        Assert.Equal(6, message.Points.Count);
        Assert.Equal(30.5, message.Points[5].Temperature);
        Assert.All(message.Points, p => Assert.Null(p.Gas));
    }

    [Fact]
    public void 헤더가_8자보다_길어도_받는다()
    {
        string text = CrpFrames.Build("001", 1, 2).Replace("(00101021,", "(001010219,");

        Assert.Equal(2, ParseData(text).Points.Count);
    }

    [Theory]
    [InlineData(0, ReportedCondition.Normal, true)]
    [InlineData(1, ReportedCondition.SmokeDetected, true)]
    [InlineData(2, ReportedCondition.GasDetected, true)]
    [InlineData(3, ReportedCondition.Offline, false)]
    [InlineData(4, ReportedCondition.Offline, false)]
    [InlineData(5, ReportedCondition.Transient, false)]
    [InlineData(6, ReportedCondition.Fault, false)]
    [InlineData(7, ReportedCondition.Fault, false)]
    [InlineData(8, ReportedCondition.Fault, false)]
    [InlineData(9, ReportedCondition.Fault, false)] // 알 수 없는 코드는 고장
    public void 상태_코드를_공통_상태로_바꾸고_믿을_수_없는_온도는_버린다(int code, ReportedCondition expected, bool hasTemperature)
    {
        var point = ParseData(CrpFrames.Build("001", 1, 1, _ => (412, code))).Points[0];

        Assert.Equal(expected, point.Condition);
        Assert.Equal(hasTemperature ? 41.2 : null, point.Temperature);
    }

    [Theory]
    [InlineData(0, 0.0)]
    [InlineData(1, 0.1)]
    [InlineData(600, 60.0)]
    [InlineData(999, 99.9)]
    public void 온도_경계값(int raw, double expected)
    {
        Assert.Equal(expected, ParseData(CrpFrames.Build("001", 1, 1, _ => (raw, 0))).Points[0].Temperature);
    }

    [Fact]
    public void 연_단_최대값_16x16()
    {
        var message = ParseData(CrpFrames.Build("001", 16, 16));

        Assert.Equal(256, message.Points.Count);
        Assert.Equal((16, 15), (message.Points[^1].LocalBay, message.Points[^1].LocalLevel));
    }

    [Fact]
    public void 깨진_칸은_그_칸만_건너뛰고_뒤_칸_위치는_밀리지_않는다()
    {
        // "(0010103 1," 10자 뒤에 칸이 4자리씩: 0번 "2000", 1번 "2010", 2번 "2020". 1번 칸만 깨뜨린다.
        const int bodyStart = 10;
        string text = CrpFrames.Build("001", 1, 3, i => (200 + i, 0)).Remove(bodyStart + 4, 4).Insert(bodyStart + 4, "2X10");

        var message = ParseData(text);

        Assert.Equal(1, message.SkippedPoints);
        Assert.Equal([0, 2], message.Points.Select(p => p.Index));
        Assert.Equal((1, 2), (message.Points[1].LocalBay, message.Points[1].LocalLevel));
        Assert.Equal(20.2, message.Points[1].Temperature);
    }

    [Fact]
    public void 모든_칸이_깨지면_버린다()
    {
        string text = "(00101021,XXXXYYYY250098)";

        Assert.Equal(FrameParseStatus.Invalid, Parse(text).Status);
    }

    [Fact]
    public void 칸_수가_헤더와_맞지_않으면_프레임_전체를_버린다()
    {
        // 헤더는 2단인데 칸은 1개(4자리)만 있음 → 본문 4자 ÷ 2칸 = 너비 2
        Assert.Equal(FrameParseStatus.Invalid, Parse("(00101021,2350250098)").Status);
    }

    [Fact]
    public void 문자가_하나_빠져_정렬이_어긋나면_프레임_전체를_버린다()
    {
        string text = CrpFrames.Build("001", 2, 2).Remove(12, 1);

        var result = Parse(text);

        Assert.Equal(FrameParseStatus.Invalid, result.Status);
        Assert.Contains("칸 길이", result.Reason);
    }

    [Fact]
    public void 칸_너비가_4나_6이_아니면_버린다()
    {
        // 칸 2개 × 5자리
        Assert.Equal(FrameParseStatus.Invalid, Parse("(00101021,2350023500250098)").Status);
    }

    [Theory]
    [InlineData("0010101,2350250098")]     // 헤더 7자
    [InlineData("A0101011,2350250098")]    // 보드 ID 숫자 아님
    [InlineData("00100011,250098")]        // 연 0
    [InlineData("00117011,2350250098")]    // 연 17
    [InlineData("00101171,2350250098")]    // 단 17
    [InlineData("00101011,")]              // 끝 영역 없음
    [InlineData("00101011,250098")]        // 감지기 칸 없음
    public void 헤더나_구조가_규격_외이면_버린다(string content)
    {
        Assert.Equal(FrameParseStatus.Invalid, Parse($"({content})").Status);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("(00101011,2350250098")]
    [InlineData("00101011,2350250098)")]
    [InlineData("")]
    public void 괄호로_감싸이지_않으면_버린다(string text)
    {
        Assert.Equal(FrameParseStatus.Invalid, Parse(text).Status);
    }

    [Theory]
    [InlineData("(001RSR)")]
    [InlineData("(VER 1.2)")]
    [InlineData("(001RST)")]
    [InlineData("(001FAN1)")]
    public void 장비_명령_응답은_무시한다(string text)
    {
        Assert.Equal(FrameParseStatus.Ignored, Parse(text).Status);
    }

    [Fact]
    public void 구분자가_없는_알_수_없는_프레임은_버린다()
    {
        Assert.Equal(FrameParseStatus.Invalid, Parse("(hello)").Status);
    }

    [Fact]
    public void 본체_온도가_숫자가_아니면_null()
    {
        var message = ParseData(CrpFrames.Build("001", 1, 1, footer: "---098"));

        Assert.Null(message.ModuleTemperature);
    }
}
