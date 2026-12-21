namespace FireDetectionTemplate.Services.Communication.Framing;

/// <summary>
/// 시작·끝 구분자 바이트로 프레임을 잘라냅니다 (예: CRP의 <c>(</c> … <c>)</c>).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>시작 구분자 앞의 바이트는 버립니다. 프레임 사이의 줄바꿈(CR, LF)은 정상이므로 버린 바이트로 세지 않습니다 (실제 CRP 보드는 프레임마다 CR을 붙여 보냄).</item>
/// <item>끝 구분자 없이 시작 구분자가 다시 오면, 앞의 미완성 프레임을 버리고 새 프레임으로 시작합니다.</item>
/// <item>최대 길이를 넘으면 그 프레임을 버리고 다음 시작 구분자를 기다립니다 (버퍼가 끝없이 커지지 않음).</item>
/// </list>
/// 문자열로 바꾸지 않고 바이트 그대로 다룹니다.
/// </remarks>
public sealed class DelimitedFrameExtractor : IFrameExtractor
{
    /// <summary>기본 최대 프레임 길이. CRP 정상 프레임(16연×16단 × 6자리)은 약 1.6KB입니다.</summary>
    public const int DefaultMaxFrameLength = 64 * 1024;

    private readonly byte _start;
    private readonly byte _end;
    private readonly byte[] _buffer;
    private int _length;
    private bool _inFrame;

    public DelimitedFrameExtractor(byte start, byte end, int maxFrameLength = DefaultMaxFrameLength)
    {
        if (start == end) throw new ArgumentException("시작·끝 구분자가 같으면 프레임을 나눌 수 없습니다.", nameof(end));
        ArgumentOutOfRangeException.ThrowIfLessThan(maxFrameLength, 2);

        _start = start;
        _end = end;
        _buffer = new byte[maxFrameLength];
    }

    public int MaxFrameLength => _buffer.Length;

    /// <summary>아직 끝나지 않은 프레임의 길이 (테스트·진단용)</summary>
    public int BufferedLength => _inFrame ? _length : 0;

    public FrameExtractStats Push(ReadOnlySpan<byte> data, ICollection<byte[]> frames)
    {
        int discarded = 0;
        int overflows = 0;

        foreach (byte b in data)
        {
            if (!_inFrame)
            {
                if (b == _start)
                {
                    StartFrame(b);
                }
                else if (b is not ((byte)'\r' or (byte)'\n'))
                {
                    discarded++;
                }
                continue;
            }

            if (b == _start)
            {
                // 끝 구분자 없이 새 프레임이 시작됨 → 앞 프레임은 중간이 잘린 것
                discarded += _length;
                StartFrame(b);
                continue;
            }

            if (_length == _buffer.Length)
            {
                // 최대 길이 초과: 이 프레임은 버리고 다음 시작 구분자까지 건너뛴다.
                discarded += _length + 1;
                overflows++;
                _inFrame = false;
                _length = 0;
                continue;
            }

            _buffer[_length++] = b;

            if (b == _end)
            {
                frames.Add(_buffer.AsSpan(0, _length).ToArray());
                _inFrame = false;
                _length = 0;
            }
        }

        return new FrameExtractStats(discarded, overflows);
    }

    public void Reset()
    {
        _inFrame = false;
        _length = 0;
    }

    private void StartFrame(byte b)
    {
        _inFrame = true;
        _buffer[0] = b;
        _length = 1;
    }
}
