using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Reception;

namespace FireDetectionTemplate.Services.Communication.Protocols.Crp;

/// <summary>
/// CRP 보드 ID와 보드 안의 칸 위치를 구역의 연·단으로 바꿉니다.
/// </summary>
/// <remarks>
/// 구역의 n번째(0부터) 보드는 n×16+1 ~ (n+1)×16연을 맡습니다 (Docs/설계.md 3절).
/// 보드가 보낸 연·단이 구역 범위를 넘으면 그 칸은 버리고 <see cref="MapResult.OutsideCount"/>에 셉니다.
/// </remarks>
public sealed class CrpLocationMapper : ILocationMapper
{
    private readonly Dictionary<(int ChannelId, string BoardId), BoardPlacement> _boards = [];
    private readonly List<DeviceCoverage> _devices = [];

    public CrpLocationMapper(MonitoringConfig config)
    {
        foreach (var zone in config.Zones)
        {
            if (ProtocolCatalog.ProtocolFor(zone.DetectorKind) != ProtocolKind.Crp) continue;

            for (int i = 0; i < zone.BoardIds.Count; i++)
            {
                // 같은 채널의 보드 ID 중복은 저장 전 검사에서 막는다. 만약 있으면 먼저 나온 구역을 쓴다.
                if (!_boards.TryAdd(
                    (zone.ChannelId, zone.BoardIds[i]),
                    new BoardPlacement(zone.Id, i, zone.BayCount, zone.LevelCount)))
                {
                    continue;
                }

                var (firstBay, lastBay) = CrpLimits.BayRangeOfBoard(i, zone.BayCount);
                if (firstBay > lastBay || zone.LevelCount < 1) continue; // 연 수보다 보드가 많은 잘못된 설정

                _devices.Add(new DeviceCoverage(zone.ChannelId, zone.BoardIds[i], zone.Id, firstBay, lastBay, 0, zone.LevelCount - 1));
            }
        }
    }

    public int BoardCount => _boards.Count;

    public IReadOnlyList<DeviceCoverage> Devices => _devices;

    public MapResult Map(int channelId, DeviceMessage message)
    {
        if (!_boards.TryGetValue((channelId, message.SourceId), out var board))
            return MapResult.UnknownSource;

        var readings = new List<DetectorReading>(message.Points.Count);
        int outside = 0;

        foreach (var point in message.Points)
        {
            if (point.LocalBay is not int localBay || point.LocalLevel is not int level
                || localBay < 1 || localBay > CrpLimits.BaysPerBoard)
            {
                outside++;
                continue;
            }

            int bay = board.BoardIndex * CrpLimits.BaysPerBoard + localBay;
            if (bay > board.BayCount || level < 0 || level >= board.LevelCount)
            {
                outside++;
                continue;
            }

            readings.Add(new DetectorReading(
                new DetectorLocation(board.ZoneId, bay, level),
                point.Temperature,
                point.Smoke,
                point.Gas,
                point.Condition));
        }

        return new MapResult(board.ZoneId, readings, outside);
    }

    private sealed record BoardPlacement(int ZoneId, int BoardIndex, int BayCount, int LevelCount);
}
