using System.Text;
using FireDetectionTemplate.Services.Communication.Framing;

namespace FireDetectionTemplate.Tests.Services.Communication;

public class DelimitedFrameExtractorTests
{
    private static DelimitedFrameExtractor Create(int max = DelimitedFrameExtractor.DefaultMaxFrameLength)
        => new((byte)'(', (byte)')', max);

    private static (List<string> Frames, FrameExtractStats Stats) Push(DelimitedFrameExtractor extractor, string data)
    {
        var frames = new List<byte[]>();
        var stats = extractor.Push(Encoding.ASCII.GetBytes(data), frames);
        return (frames.Select(f => Encoding.ASCII.GetString(f)).ToList(), stats);
    }

    [Fact]
    public void 정상_프레임_하나()
    {
        var (frames, stats) = Push(Create(), "(abc)");

        Assert.Equal(["(abc)"], frames);
        Assert.False(stats.HasDiscarded);
    }

    [Fact]
    public void 여러_번에_나눠_도착하면_완성될_때_한_번만_나온다()
    {
        var extractor = Create();

        Assert.Empty(Push(extractor, "(ab").Frames);
        Assert.Empty(Push(extractor, "cd").Frames);
        Assert.Equal(5, extractor.BufferedLength); // "(abcd"

        var (frames, stats) = Push(extractor, "e)");

        Assert.Equal(["(abcde)"], frames);
        Assert.False(stats.HasDiscarded);
        Assert.Equal(0, extractor.BufferedLength);
    }

    [Fact]
    public void 여러_프레임이_한_번에_도착()
    {
        var (frames, stats) = Push(Create(), "(1)(22)\r\n(333)");

        Assert.Equal(["(1)", "(22)", "(333)"], frames);
        Assert.False(stats.HasDiscarded); // 사이의 줄바꿈은 찌꺼기가 아님
    }

    [Fact]
    public void 실제_보드처럼_프레임마다_CR이_붙어도_찌꺼기로_세지_않는다()
    {
        var extractor = Create();

        // 실제 보드는 "(" 1바이트와 나머지를 나눠 보내기도 한다.
        Assert.False(Push(extractor, "(").Stats.HasDiscarded);
        var first = Push(extractor, "abc)\r");
        var second = Push(extractor, "(def)\r");

        Assert.Equal(["(abc)"], first.Frames);
        Assert.Equal(["(def)"], second.Frames);
        Assert.False(first.Stats.HasDiscarded);
        Assert.False(second.Stats.HasDiscarded);
    }

    [Fact]
    public void 줄바꿈과_섞인_찌꺼기는_찌꺼기만_센다()
    {
        var (frames, stats) = Push(Create(), "\rxy\n(abc)");

        Assert.Equal(["(abc)"], frames);
        Assert.Equal(2, stats.DiscardedBytes);
    }

    [Fact]
    public void 프레임_뒤에_다음_프레임_앞부분이_같이_오면_다음_호출에서_완성()
    {
        var extractor = Create();

        Assert.Equal(["(a)"], Push(extractor, "(a)(b").Frames);
        Assert.Equal(["(bc)"], Push(extractor, "c)").Frames);
    }

    [Fact]
    public void 시작_구분자_앞_찌꺼기는_버린다()
    {
        var (frames, stats) = Push(Create(), "xyz(abc)");

        Assert.Equal(["(abc)"], frames);
        Assert.Equal(3, stats.DiscardedBytes);
    }

    [Fact]
    public void 끝_없이_새_시작이_오면_앞의_잘린_프레임은_버린다()
    {
        var (frames, stats) = Push(Create(), "(abc(def)");

        Assert.Equal(["(def)"], frames);
        Assert.Equal(4, stats.DiscardedBytes); // "(abc"
    }

    [Fact]
    public void 최대_길이를_넘으면_버리고_다음_프레임은_정상_처리()
    {
        var extractor = Create(max: 8);

        var (frames, stats) = Push(extractor, "(123456789)(ok)");

        Assert.Equal(["(ok)"], frames);
        Assert.Equal(1, stats.Overflows);
        Assert.Equal(11, stats.DiscardedBytes); // "(123456789)" 전체
        Assert.Equal(0, extractor.BufferedLength);
    }

    [Fact]
    public void 최대_길이와_정확히_같은_프레임은_받는다()
    {
        var (frames, stats) = Push(Create(max: 8), "(123456)");

        Assert.Equal(["(123456)"], frames);
        Assert.Equal(0, stats.Overflows);
    }

    [Fact]
    public void 끝_구분자가_계속_오지_않아도_버퍼는_최대_길이를_넘지_않는다()
    {
        var extractor = Create(max: 16);

        for (int i = 0; i < 100; i++)
        {
            Push(extractor, i == 0 ? "(" : "0123456789");
            Assert.True(extractor.BufferedLength <= 16);
        }
    }

    [Fact]
    public void 시작_없는_끝_구분자는_찌꺼기()
    {
        var (frames, stats) = Push(Create(), "abc)");

        Assert.Empty(frames);
        Assert.Equal(4, stats.DiscardedBytes);
    }

    [Fact]
    public void Reset하면_미완성_프레임을_버린다()
    {
        var extractor = Create();
        Push(extractor, "(abc");

        extractor.Reset();

        Assert.Equal(0, extractor.BufferedLength);
        Assert.Empty(Push(extractor, "def)").Frames);
    }

    [Fact]
    public void 시작과_끝_구분자가_같으면_만들_수_없다()
    {
        Assert.Throws<ArgumentException>(() => new DelimitedFrameExtractor((byte)'|', (byte)'|'));
    }
}
