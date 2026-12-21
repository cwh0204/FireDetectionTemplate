namespace FireDetectionTemplate.Services.Communication.Framing;

/// <summary>
/// 수신 바이트에서 완전한 프레임을 하나씩 잘라냅니다. 연결(세션)마다 하나씩 만들어 씁니다 (상태를 가짐).
/// </summary>
public interface IFrameExtractor
{
    /// <summary>
    /// 받은 바이트를 넣고, 완성된 프레임을 <paramref name="frames"/>에 추가합니다.
    /// 다 오지 않은 프레임은 다음 호출까지 내부 버퍼에 남깁니다.
    /// </summary>
    /// <returns>버린 바이트 정보 (깨진 데이터 로그용)</returns>
    FrameExtractStats Push(ReadOnlySpan<byte> data, ICollection<byte[]> frames);

    /// <summary>버퍼에 남은 미완성 프레임을 버립니다.</summary>
    void Reset();
}

/// <summary>
/// <see cref="IFrameExtractor.Push"/> 한 번에서 버린 데이터입니다.
/// </summary>
/// <param name="DiscardedBytes">프레임 밖 찌꺼기(프레임 사이 줄바꿈 제외), 끝 구분자 없이 끊긴 프레임, 최대 길이를 넘은 프레임의 바이트 수</param>
/// <param name="Overflows">최대 길이를 넘어 버린 프레임 수</param>
public readonly record struct FrameExtractStats(int DiscardedBytes, int Overflows)
{
    public bool HasDiscarded => DiscardedBytes > 0;
}
