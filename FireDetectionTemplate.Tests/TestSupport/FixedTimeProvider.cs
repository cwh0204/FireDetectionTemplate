namespace FireDetectionTemplate.Tests.TestSupport;

/// <summary>
/// 항상 정해진 시각을 반환하는 테스트용 <see cref="TimeProvider"/>입니다. 실제 시계에 의존하지 않게 합니다.
/// </summary>
public sealed class FixedTimeProvider : TimeProvider
{
    private DateTimeOffset _utcNow;

    public FixedTimeProvider(DateTimeOffset utcNow)
    {
        _utcNow = utcNow;
    }

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void Advance(TimeSpan delta) => _utcNow += delta;
}
