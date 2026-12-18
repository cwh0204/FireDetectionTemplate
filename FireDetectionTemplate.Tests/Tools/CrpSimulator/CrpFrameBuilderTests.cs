using System.Text;
using CrpSimulator;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Communication.Protocols;
using FireDetectionTemplate.Services.Communication.Protocols.Crp;

namespace FireDetectionTemplate.Tests.Tools.CrpSimulator;

/// <summary>
/// 시뮬레이터가 만든 프레임을 앱의 파서가 그대로 읽는지 확인합니다 (두 쪽 형식이 어긋나지 않게 고정).
/// </summary>
public class CrpFrameBuilderTests
{
    private readonly CrpFrameParser _parser = new();

    private DeviceMessage Parse(string frame)
    {
        var result = _parser.Parse(new RawFrame(1, "test", DateTimeOffset.UnixEpoch, Encoding.ASCII.GetBytes(frame)));
        Assert.Equal(FrameParseStatus.Data, result.Status);
        return result.Message!;
    }

    [Fact]
    public void 꽉_찬_보드_16연_13단을_앱_파서가_그대로_읽는다()
    {
        var points = Enumerable.Range(0, 16 * 13).Select(i => new SimPoint(20.0 + i % 50 * 0.1, 0)).ToArray();

        var message = Parse(CrpFrameBuilder.Build("101", 16, 13, 0, points, moduleTemperature: 31.4));

        Assert.Equal("101", message.SourceId);
        Assert.Equal(16, message.ReportedBays);
        Assert.Equal(13, message.ReportedLevels);
        Assert.Equal(0, message.SkippedPoints);
        Assert.Equal(31.4, message.ModuleTemperature);
        Assert.Equal(points.Length, message.Points.Count);
        for (int i = 0; i < points.Length; i++)
        {
            Assert.Equal(i, message.Points[i].Index);
            Assert.Equal(i / 13 + 1, message.Points[i].LocalBay);
            Assert.Equal(i % 13, message.Points[i].LocalLevel);
            Assert.Equal(Math.Round(points[i].Temperature, 1), message.Points[i].Temperature!.Value, 3);
            Assert.Equal(ReportedCondition.Normal, message.Points[i].Condition);
        }
    }

    [Fact]
    public void 마지막_보드처럼_연이_16보다_적은_보드도_읽는다()
    {
        var points = Enumerable.Repeat(new SimPoint(23.5, 0), 6 * 13).ToArray();

        var message = Parse(CrpFrameBuilder.Build("105", 6, 13, 3, points));

        Assert.Equal(6, message.ReportedBays);
        Assert.Equal(78, message.Points.Count);
    }

    [Fact]
    public void 꽉_찬_16연_16단도_읽는다()
    {
        var points = Enumerable.Repeat(new SimPoint(23.5, 0), 16 * 16).ToArray();

        var message = Parse(CrpFrameBuilder.Build("501", 16, 16, 9, points));

        Assert.Equal(256, message.Points.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    public void 상태_코드가_앱의_공통_상태로_그대로_전달된다(int code)
    {
        var points = Enumerable.Repeat(new SimPoint(23.5, 0), 4).ToArray();
        points[2] = new SimPoint(40.0, code);

        var message = Parse(CrpFrameBuilder.Build("001", 2, 2, 0, points));

        Assert.Equal(CrpFrameParser.ToCondition(code), message.Points[2].Condition);
        Assert.Equal(ReportedCondition.Normal, message.Points[1].Condition);
    }

    [Theory]
    [InlineData(65.0, 65.0)]
    [InlineData(99.9, 99.9)]
    [InlineData(120.0, 99.9)]
    [InlineData(-5.0, 0.0)]
    [InlineData(23.46, 23.5)]
    public void 온도는_0에서_99점9로_자르고_0점1도_단위로_반올림한다(double input, double expected)
    {
        var message = Parse(CrpFrameBuilder.Build("001", 1, 1, 0, [new SimPoint(input, 0)]));

        Assert.Equal(expected, message.Points[0].Temperature!.Value, 3);
    }

    [Fact]
    public void 순번은_한_자리로_돈다()
    {
        string frame = CrpFrameBuilder.Build("001", 1, 1, 13, [new SimPoint(23.5, 0)]);

        Assert.StartsWith("(00101013,", frame);
    }

    [Theory]
    [InlineData("01")]
    [InlineData("0001")]
    [InlineData("A01")]
    public void 보드_ID가_숫자_3자리가_아니면_만들지_않는다(string boardId)
    {
        Assert.Throws<ArgumentException>(() => CrpFrameBuilder.Build(boardId, 1, 1, 0, [new SimPoint(23.5, 0)]));
    }

    [Fact]
    public void 칸_수가_연x단과_다르면_만들지_않는다()
    {
        Assert.Throws<ArgumentException>(() => CrpFrameBuilder.Build("001", 2, 2, 0, [new SimPoint(23.5, 0)]));
    }

    [Fact]
    public void 깨진_데이터_묶음은_앱_파서가_모두_버린다()
    {
        string valid = CrpFrameBuilder.Build("101", 16, 13, 0, Enumerable.Repeat(new SimPoint(23.5, 0), 208).ToArray());
        var extractor = new CrpProtocolHandler().CreateExtractor();
        var frames = new List<byte[]>();

        foreach (var (_, data) in GarbageFrames.Create(valid))
        {
            extractor.Push(data, frames);
        }
        extractor.Push(Encoding.ASCII.GetBytes(valid), frames);

        var results = frames.Select(f => _parser.Parse(new RawFrame(1, "test", DateTimeOffset.UnixEpoch, f))).ToList();
        var data1 = Assert.Single(results, r => r.Status == FrameParseStatus.Data);
        Assert.Equal(208, data1.Message!.Points.Count);
    }
}
