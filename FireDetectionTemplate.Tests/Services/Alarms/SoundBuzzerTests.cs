using System.Text;
using FireDetectionTemplate.Services.Alarms;

namespace FireDetectionTemplate.Tests.Services.Alarms;

/// <summary>실제 소리는 내지 않고 부저 소리 데이터 형식과 울림 패턴만 확인합니다.</summary>
public class SoundBuzzerTests
{
    private const int Rate = 22050;
    private static readonly byte[] Wav = SoundBuzzer.CreateBuzzerWav();

    private static short SampleAt(double seconds) => BitConverter.ToInt16(Wav, 44 + (int)(seconds * Rate) * 2);

    /// <summary>앞뒤 10ms 안에서 소리가 나는지 (한 표본은 0을 지날 수 있어 구간의 최대값으로 봄)</summary>
    private static bool IsSounding(double seconds)
    {
        int max = 0;
        for (double t = seconds - 0.01; t < seconds + 0.01; t += 1.0 / Rate) max = Math.Max(max, Math.Abs((int)SampleAt(t)));
        return max > 10000;
    }

    [Fact]
    public void 부저_소리는_11초짜리_16비트_모노_WAV다()
    {
        Assert.Equal("RIFF", Encoding.ASCII.GetString(Wav, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(Wav, 8, 4));
        Assert.Equal(1, BitConverter.ToInt16(Wav, 22));        // 모노
        Assert.Equal(Rate, BitConverter.ToInt32(Wav, 24));
        Assert.Equal(16, BitConverter.ToInt16(Wav, 34));
        Assert.Equal(Rate * 11 * 2, BitConverter.ToInt32(Wav, 40));
        Assert.Equal(44 + Rate * 11 * 2, Wav.Length);
    }

    [Theory]
    [InlineData(1.0, true)]    // 첫 2초 울림
    [InlineData(2.25, false)]  // 쉼
    [InlineData(3.0, true)]    // 1초 울림
    [InlineData(3.75, false)]
    [InlineData(4.5, true)]    // 1초 울림
    [InlineData(5.25, false)]  // 반복 사이 쉼
    [InlineData(6.5, true)]    // 두 번째 반복의 2초
    [InlineData(10.0, true)]
    [InlineData(10.75, false)] // 다음 반복 전 쉼
    public void 재난문자_패턴으로_울린다(double seconds, bool sounding)
    {
        Assert.Equal(sounding, IsSounding(seconds));
    }
}
