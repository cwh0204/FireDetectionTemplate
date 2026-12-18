using FireDetectionTemplate.Services.Diagnostics;
using FireDetectionTemplate.Tests.TestSupport;

namespace FireDetectionTemplate.Tests.Services.Diagnostics;

public class LogThrottleTests
{
    private readonly FixedTimeProvider _time = new(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));

    [Fact]
    public void 처음은_바로_남기고_간격_안에서는_세기만_한다()
    {
        var throttle = new LogThrottle(_time, TimeSpan.FromMinutes(1));

        Assert.True(throttle.ShouldLog(out int first));
        Assert.Equal(0, first);

        _time.Advance(TimeSpan.FromSeconds(10));
        Assert.False(throttle.ShouldLog(out _));
        _time.Advance(TimeSpan.FromSeconds(49));
        Assert.False(throttle.ShouldLog(out _));

        _time.Advance(TimeSpan.FromSeconds(1)); // 정확히 1분
        Assert.True(throttle.ShouldLog(out int suppressed));
        Assert.Equal(2, suppressed);
    }

    [Fact]
    public void 남긴_뒤에는_생략_건수를_다시_센다()
    {
        var throttle = new LogThrottle(_time, TimeSpan.FromMinutes(1));
        throttle.ShouldLog(out _);
        throttle.ShouldLog(out _);
        _time.Advance(TimeSpan.FromMinutes(1));
        throttle.ShouldLog(out _);

        _time.Advance(TimeSpan.FromMinutes(5));
        Assert.True(throttle.ShouldLog(out int suppressed));
        Assert.Equal(0, suppressed);
    }
}
