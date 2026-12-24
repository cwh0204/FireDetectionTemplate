using FireDetectionTemplate.Models.Alarms;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Alarms;
using FireDetectionTemplate.Services.Communication.Protocols;
using FireDetectionTemplate.Services.Configuration;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Services.Communication.Commands;

/// <summary>
/// 감지기 하나를 리셋합니다.
/// </summary>
public interface IDetectorResetService
{
    /// <summary>
    /// 감지기를 맡은 장비에 리셋 명령을 보내고 응답을 기다립니다. 결과는 이벤트로 남습니다. 예외를 던지지 않습니다.
    /// </summary>
    Task<DeviceCommandOutcome> ResetAsync(DetectorLocation location, CancellationToken cancellationToken = default);
}

/// <remarks>
/// 감지기 상태는 바꾸지 않습니다. 화재는 감지기가 정상 값을 다시 보내야 풀립니다
/// (리셋했다고 화면을 정상으로 바꾸면, 연기가 남아 있을 때 화재를 놓침).
/// </remarks>
public sealed class DetectorResetService(
    IMonitoringConfigService configService,
    IEnumerable<IProtocolHandler> protocols,
    IDeviceCommandSender sender,
    IAlarmStore store,
    TimeProvider timeProvider,
    ILogger<DetectorResetService> logger) : IDetectorResetService
{
    /// <summary>장비 응답을 기다리는 시간. CRP 보드의 송신 주기(4초)가 한 번 지나도 기다리게 넉넉히 둔다.</summary>
    public static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(10);

    public async Task<DeviceCommandOutcome> ResetAsync(DetectorLocation location, CancellationToken cancellationToken = default)
    {
        string? zoneName = null;
        string device = "";
        DeviceCommandOutcome outcome;
        try
        {
            var config = configService.Current;
            zoneName = config.Zones.FirstOrDefault(z => z.Id == location.ZoneId)?.Name;
            var command = protocols.Select(p => p.CreateResetCommand(config, location)).FirstOrDefault(c => c != null);
            if (command == null)
            {
                logger.LogWarning("감지기 리셋 명령을 만들 수 없습니다 (구역 {ZoneId}, {Bay}연 {Level}단)", location.ZoneId, location.Bay, location.Level);
                outcome = DeviceCommandOutcome.Failed;
            }
            else
            {
                device = $"CRP {command.SourceId}, ";
                outcome = await sender.SendAsync(command, ResponseTimeout, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "감지기 리셋 중 오류 (구역 {ZoneId}, {Bay}연 {Level}단)", location.ZoneId, location.Bay, location.Level);
            outcome = DeviceCommandOutcome.Failed;
        }

        string message = $"[감지기 리셋] {zoneName ?? "알 수 없는 구역"}, {location.Bay}연 {location.Level}단, {device}{ResultText(outcome)}";
        logger.LogInformation("{Message}", message);
        store.RecordOperatorAction(new OperatorAction(
            timeProvider.GetUtcNow(), OperatorActionKind.DetectorReset, location.ZoneId, zoneName, location, message));
        return outcome;
    }

    private static string ResultText(DeviceCommandOutcome outcome) => outcome switch
    {
        DeviceCommandOutcome.Acknowledged => "명령 받음",
        DeviceCommandOutcome.NoResponse => "응답 없음",
        DeviceCommandOutcome.NotConnected => "연결 안 됨 (보내지 않음)",
        _ => "전송 실패",
    };
}
