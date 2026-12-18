using System.IO;
using System.Media;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Services.Alarms;

/// <summary>
/// PC 스피커로 화재 부저(1100Hz / 820Hz 2톤, 1초 주기)를 반복 재생합니다. 소리는 메모리에서 만들어 외부 파일이 필요 없습니다.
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

    /// <summary>1초 길이: 0~0.35초 1100Hz, 0.35~0.7초 820Hz, 나머지 무음. 16bit 모노 PCM WAV.</summary>
    public static byte[] CreateBuzzerWav()
    {
        const int sampleRate = 22050;
        const short bitsPerSample = 16;
        const short channels = 1;
        int samples = sampleRate;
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
            double frequency = t < 0.35 ? 1100 : t < 0.70 ? 820 : 0;
            short sample = frequency > 0 ? (short)(Math.Sin(2 * Math.PI * frequency * t) * 24000) : (short)0;
            writer.Write(sample);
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
