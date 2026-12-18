using FireDetectionTemplate.Services.Diagnostics;
using FireDetectionTemplate.Tests.TestSupport;

namespace FireDetectionTemplate.Tests.Services.Diagnostics;

public sealed class AppLifecycleMonitorTests : IDisposable
{
    private static readonly DateTimeOffset StartTime = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _tempDirectory = new();
    private readonly FixedTimeProvider _timeProvider = new(StartTime);

    public void Dispose() => _tempDirectory.Dispose();

    private AppLifecycleMonitor CreateMonitor() => new(_tempDirectory.Path, _timeProvider);

    [Fact]
    public void 처음_실행하면_비정상_종료_기록이_없다()
    {
        Assert.Null(CreateMonitor().Start(processId: 100));
    }

    [Fact]
    public void 정상_종료_후_다시_시작하면_비정상_종료_기록이_없다()
    {
        var monitor = CreateMonitor();
        monitor.Start(processId: 100);
        monitor.CompleteExit();

        Assert.Null(CreateMonitor().Start(processId: 200));
    }

    [Fact]
    public void 정상_종료_없이_다시_시작하면_직전_실행_정보를_돌려준다()
    {
        CreateMonitor().Start(processId: 100); // 종료 처리 없이 끝남 (강제 종료·전원 차단)
        _timeProvider.Advance(TimeSpan.FromHours(3));

        RunSession? previous = CreateMonitor().Start(processId: 200);

        Assert.NotNull(previous);
        Assert.Equal(100, previous.ProcessId);
        Assert.Equal(StartTime, previous.StartedAt);
    }

    [Fact]
    public void 표식_파일이_깨져_있어도_비정상_종료로_판단한다()
    {
        File.WriteAllText(_tempDirectory.Combine("running.marker"), "{깨진 내용");

        RunSession? previous = CreateMonitor().Start(processId: 200);

        Assert.NotNull(previous);
        Assert.Equal(0, previous.ProcessId);
    }

    [Fact]
    public void 비정상_종료_기록은_한_번만_보고한다()
    {
        CreateMonitor().Start(processId: 100);
        var second = CreateMonitor();
        second.Start(processId: 200);
        second.CompleteExit();

        Assert.Null(CreateMonitor().Start(processId: 300));
    }
}
