using System.Globalization;
using System.Text;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Communication.Commands;

namespace FireDetectionTemplate.Services.Communication.Protocols.Crp;

/// <summary>
/// PC에서 CRP 보드로 보내는 명령입니다. <c>[ ]</c>로 감싸 보내면 보드가 같은 내용을 <c>( )</c>로 감싸 응답합니다.
/// </summary>
public static class CrpCommands
{
    /// <summary>
    /// 감지기 개별 리셋 (소프트 리셋): <c>[보드ID RSR 연2 단2]</c>, 예: <c>[007RSR0103]</c>.
    /// </summary>
    /// <remarks>연은 구역이 아니라 보드 기준(1~16)입니다. 구역 17연은 두 번째 보드의 1연입니다.</remarks>
    /// <returns>CRP 구역이 아니거나 위치가 구역 밖이면 null</returns>
    public static DeviceCommand? ResetDetector(MonitoringConfig config, DetectorLocation location)
    {
        var zone = config.Zones.FirstOrDefault(z => z.Id == location.ZoneId);
        if (zone == null
            || ProtocolCatalog.ProtocolFor(zone.DetectorKind) != ProtocolKind.Crp
            || location.Bay < 1 || location.Bay > zone.BayCount
            || location.Level < 0 || location.Level >= Math.Min(zone.LevelCount, CrpLimits.MaxLevels))
        {
            return null;
        }

        int boardIndex = (location.Bay - 1) / CrpLimits.BaysPerBoard;
        if (boardIndex >= zone.BoardIds.Count) return null;

        string boardId = zone.BoardIds[boardIndex];
        int localBay = location.Bay - boardIndex * CrpLimits.BaysPerBoard;
        string content = string.Create(CultureInfo.InvariantCulture, $"{boardId}RSR{localBay:D2}{location.Level:D2}");
        return new DeviceCommand(zone.ChannelId, boardId, Encoding.ASCII.GetBytes($"[{content}]"), content);
    }
}
