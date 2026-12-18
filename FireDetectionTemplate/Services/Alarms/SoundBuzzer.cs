using System.IO;
using System.Media;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Services.Alarms;

/// <summary>
/// PC 스피커로 화재 부저(재난문자 경보 패턴, <see cref="CreateBuzzerWav"/>)를 반복 재생합니다. 소리는 메모리에서 만들어 외부 파일이 필요 없습니다.
/// </summary>
public sealed class SoundBuzzer : IBuzzer, IDisposable
{
    private readonly ILogger<SoundBuzzer> _logger;
    private readonly Lock _gate = new();
    private readonly byte[] _wav = CreateBuzzerWav();
    private SoundPlayer? _player;
    private MemoryStream? _stream;

    public SoundBuzzer(ILogger<SoundBuzzer> logger)
    {
        _logger = logger;
    }

    public bool IsMuted => false;

    public void Start()
    {
        lock (_gate)
        {
            if (_player != null) return;
            try
            {
                _stream = new MemoryStream(_wav, writable: false);
                _player = new SoundPlayer(_stream);
                _player.PlayLooping();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "화재 부저를 울리지 못했습니다 (소리 장치 확인 필요). 화면 경보는 계속 표시합니다");
                StopCore();
                try
                {
                    SystemSounds.Hand.Play();
                }
                catch
                {
                    // 시스템 경고음도 못 내면 더 할 수 있는 것이 없다 (위에서 기록함)
                }
            }
        }
    }

    public void Stop()
    {
        lock (_gate) StopCore();
    }

    public void Chime()
    {
        lock (_gate)
        {
            if (_player != null) return;
            try
            {
                SystemSounds.Exclamation.Play();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "알림음을 내지 못했습니다");
            }
        }
    }

    private void StopCore()
    {
        try
        {
            _player?.Stop();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "화재 부저 정지 중 오류");
        }
        _player?.Dispose();
        _player = null;
        _stream?.Dispose();
        _stream = null;
    }

    public void Dispose() => Stop();

    /// <summary>한 번 울리는 길이 (반복 재생). 경보 10.5초 + 다음 반복 전 쉼 0.5초.</summary>
    public static readonly TimeSpan PatternLength = TimeSpan.FromSeconds(11);

    /// <summary>
    /// 재난문자 경보 패턴: 853Hz + 960Hz 두 음을 동시에, 2초 - 쉼 0.5 - 1초 - 쉼 0.5 - 1초를 0.5초 쉬고 한 번 더 (10.5초).
    /// 미국 무선 긴급경보(WEA, 47 CFR 10.520) 주의 신호와 같은 구성입니다. 16bit 모노 PCM WAV.
    /// </summary>
    public static byte[] CreateBuzzerWav()
    {
        const int sampleRate = 22050;
        const short bitsPerSample = 16;
        const short channels = 1;
        const double fadeSeconds = 0.004; // 소리 시작·끝의 딸깍 소리 방지
        ReadOnlySpan<double> tones = [0, 2.0, 2.5, 3.5, 4.0, 5.0, 5.5, 7.5, 8.0, 9.0, 9.5, 10.5]; // [시작, 끝] 초

        int samples = (int)(sampleRate * PatternLength.TotalSeconds);
        int dataSize = samples * channels * bitsPerSample / 8;

        using var ms = new MemoryStream(44 + dataSize);
        using var writer = new BinaryWriter(ms);
        writer.Write("RIFF"u8);
        writer.Write(36 + dataSize);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write(channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * channels * bitsPerSample / 8);
        writer.Write((short)(channels * bitsPerSample / 8));
        writer.Write(bitsPerSample);
        writer.Write("data"u8);
        writer.Write(dataSize);

        for (int i = 0; i < samples; i++)
        {
            double t = (double)i / sampleRate;
            double envelope = 0;
            for (int k = 0; k < tones.Length; k += 2)
            {
                if (t >= tones[k] && t < tones[k + 1])
                {
                    envelope = Math.Min(1, Math.Min((t - tones[k]) / fadeSeconds, (tones[k + 1] - t) / fadeSeconds));
                    break;
                }
            }

            // 두 음의 합은 최대 2이므로 절반으로 맞춘 뒤 거의 최대 음량(32000)으로
            double value = (Math.Sin(2 * Math.PI * 853 * t) + Math.Sin(2 * Math.PI * 960 * t)) / 2;
            writer.Write((short)(value * envelope * 32000));
        }

        writer.Flush();
        return ms.ToArray();
    }
}

/// <summary>
/// 소리를 내지 않는 부저입니다 (실행 옵션 --mute, 개발·시험용). 현장에서 켜 둔 채 쓰지 않도록 시작할 때 경고를 남깁니다.
/// </summary>
public sealed class MutedBuzzer : IBuzzer
{
    public MutedBuzzer(ILogger<MutedBuzzer> logger)
    {
        logger.LogWarning("실행 옵션 --mute: 화재 부저와 알림음을 내지 않습니다 (개발·시험용, 현장에서 쓰지 마세요)");
    }

    public bool IsMuted => true;

    public void Start()
    {
    }

    public void Stop()
    {
    }

    public void Chime()
    {
    }
}
