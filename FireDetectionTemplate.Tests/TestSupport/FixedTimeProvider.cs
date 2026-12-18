namespace FireDetectionTemplate.Tests.TestSupport;

/// <summary>
/// 항상 정해진 시각을 반환하는 테스트용 <see cref="TimeProvider"/>입니다. 실제 시계에 의존하지 않게 합니다.
/// </summary>
/// <remarks>
/// 현재 시각과 경과 시간(<see cref="GetTimestamp"/>)은 <see cref="Advance"/>로만 움직입니다.
/// 타이머(<see cref="TimeProvider.CreateTimer"/>)는 실제 시계를 따르므로, 타이머를 쓰는 코드의 시험에는 쓰지 않습니다.
/// </remarks>
public sealed class FixedTimeProvider : TimeProvider
{
    private DateTimeOffset _utcNow;

    public FixedTimeProvider(DateTimeOffset utcNow)
    {
        _utcNow = utcNow;
    }

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => _utcNow.UtcTicks;

    public void Advance(TimeSpan delta) => _utcNow += delta;
}
