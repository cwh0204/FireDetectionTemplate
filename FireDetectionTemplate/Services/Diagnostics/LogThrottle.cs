namespace FireDetectionTemplate.Services.Diagnostics;

/// <summary>
/// 같은 종류의 로그가 반복될 때 처음 한 번은 바로 남기고, 그다음부터는 정해진 간격마다 한 번만 남기게 합니다.
/// </summary>
/// <remarks>
/// 깨진 프레임이 계속 들어올 때 로그 파일이 같은 내용으로 가득 차지 않게 합니다 (AGENTS.md 3절).
/// 여러 스레드에서 불러도 됩니다.
/// </remarks>
public sealed class LogThrottle(TimeProvider timeProvider, TimeSpan interval)
{
    private readonly Lock _gate = new();
    private long? _lastLoggedTimestamp;
    private int _suppressed;

    /// <summary>
    /// 지금 로그를 남겨야 하면 true를 돌려줍니다. 남기지 않은 건수는 셌다가 다음에 남길 때 <paramref name="suppressedCount"/>로 알려 줍니다.
    /// </summary>
    public bool ShouldLog(out int suppressedCount)
    {
        lock (_gate)
        {
            long now = timeProvider.GetTimestamp();
            if (_lastLoggedTimestamp is long last && timeProvider.GetElapsedTime(last, now) < interval)
            {
                _suppressed++;
                suppressedCount = 0;
                return false;
            }

            suppressedCount = _suppressed;
            _suppressed = 0;
            _lastLoggedTimestamp = now;
            return true;
        }
    }
}
