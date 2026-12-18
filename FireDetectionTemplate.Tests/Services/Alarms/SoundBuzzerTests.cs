using System.Text;
using FireDetectionTemplate.Services.Alarms;

namespace FireDetectionTemplate.Tests.Services.Alarms;

/// <summary>실제 소리는 내지 않고 부저 소리 데이터 형식만 확인합니다.</summary>
public class SoundBuzzerTests
{
    [Fact]
    public void 부저_소리는_1초짜리_16비트_모노_WAV다()
    {
        var wav = SoundBuzzer.CreateBuzzerWav();

        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal(1, BitConverter.ToInt16(wav, 22));        // 모노
        Assert.Equal(22050, BitConverter.ToInt32(wav, 24));    // 표본 주기
        Assert.Equal(16, BitConverter.ToInt16(wav, 34));       // 16비트
        Assert.Equal(22050 * 2, BitConverter.ToInt32(wav, 40)); // 1초 분량
        Assert.Equal(44 + 22050 * 2, wav.Length);
    }

    [Fact]
    public void 끝_부분은_무음이다()
    {
        var wav = SoundBuzzer.CreateBuzzerWav();

        int lastSample = BitConverter.ToInt16(wav, wav.Length - 2);
        Assert.Equal(0, lastSample);
    }
}
