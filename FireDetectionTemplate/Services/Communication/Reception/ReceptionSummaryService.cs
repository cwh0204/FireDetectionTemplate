using FireDetectionTemplate.Models.Reception;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Services.Communication.Reception;

/// <summary>
/// 임시 수신 큐 소비자: 받은 값을 세어 1분마다 요약 로그만 남깁니다.
/// </summary>
/// <remarks>
/// 판정·상태 관리(5단계)가 큐를 읽게 되면 이 서비스는 지웁니다. 그 전까지 큐가 차서 수신이 멈추지 않게 비워 둡니다.
/// </remarks>
public sealed class ReceptionSummaryService(
    IReceptionQueue queue,
    TimeProvider timeProvider,
    ILogger<ReceptionSummaryService> logger) : BackgroundService
{
    private static readonly TimeSpan SummaryInterval = TimeSpan.FromMinutes(1);

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
        => Task.Run(() => RunAsync(stoppingToken), CancellationToken.None);

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        int frames = 0;
        int readings = 0;
        var sources = new HashSet<(int ChannelId, string SourceId)>();
        long windowStart = timeProvider.GetTimestamp();

        try
        {
            await foreach (ReceivedBatch batch in queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                frames++;
                readings += batch.Readings.Count;
                sources.Add((batch.ChannelId, batch.SourceId));

                if (timeProvider.GetElapsedTime(windowStart) >= SummaryInterval)
                {
                    logger.LogInformation("최근 1분 수신: 장비 {Sources}대, 프레임 {Frames}건, 감지기 값 {Readings}개",
                        sources.Count, frames, readings);
                    frames = 0;
                    readings = 0;
                    sources.Clear();
                    windowStart = timeProvider.GetTimestamp();
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 종료
        }
    }
}
