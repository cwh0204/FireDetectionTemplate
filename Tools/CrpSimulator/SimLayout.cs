using FireDetectionTemplate.Models.Configuration;

namespace CrpSimulator;

/// <summary>
/// 가짜 보드 1대의 배치입니다.
/// </summary>
/// <param name="ZoneNumber">구역 번호 (1부터, 프로필 순서)</param>
/// <param name="BoardIndex">구역 안 보드 순서 (0부터)</param>
/// <param name="FirstBay">이 보드가 맡는 첫 연 (구역 기준, 1부터)</param>
/// <param name="BayCount">이 보드가 맡는 연 수 (마지막 보드는 16보다 적을 수 있음). 프레임 헤더의 연 수로 보낸다.</param>
public sealed record SimBoard(string BoardId, int ZoneNumber, int BoardIndex, int FirstBay, int BayCount, int LevelCount)
{
    public int PointCount => BayCount * LevelCount;
}

/// <summary>구역·연·단을 보드와 보드 안 칸 번호로 바꾼 결과</summary>
/// <param name="PointIndex">프레임 안 칸 번호 (1연 0단, 1연 1단, ... 순서)</param>
public readonly record struct SimPointAddress(SimBoard Board, int LocalBay, int Level, int PointIndex);

/// <summary>
/// 프로필의 구역을 보드 단위로 나눕니다. 구역의 n번째(0부터) 보드는 n×16+1 ~ (n+1)×16연을 맡습니다 (앱의 <see cref="CrpLimits"/>와 같은 규칙).
/// </summary>
public sealed class SimLayout
{
    private readonly Dictionary<string, SimBoard> _byId;

    public SimLayout(SimulatorProfile profile)
    {
        Profile = profile;

        var boards = new List<SimBoard>();
        for (int z = 0; z < profile.Zones.Count; z++)
        {
            var zone = profile.Zones[z];
            for (int b = 0; b < zone.BoardIds.Count; b++)
            {
                var (first, last) = CrpLimits.BayRangeOfBoard(b, zone.BayCount);
                boards.Add(new SimBoard(zone.BoardIds[b], z + 1, b, first, last - first + 1, zone.LevelCount));
            }
        }

        Boards = boards;
        _byId = boards.ToDictionary(b => b.BoardId);
    }

    public SimulatorProfile Profile { get; }

    public IReadOnlyList<SimBoard> Boards { get; }

    public SimBoard? FindBoard(string boardId) => _byId.GetValueOrDefault(boardId);

    /// <summary>
    /// 구역 번호(1부터)·연(1부터)·단(0부터)을 보드 칸으로 바꿉니다.
    /// </summary>
    /// <param name="error">범위를 벗어났을 때 사용자에게 보여 줄 이유</param>
    public bool TryLocate(int zoneNumber, int bay, int level, out SimPointAddress address, out string error)
    {
        address = default;

        if (zoneNumber < 1 || zoneNumber > Profile.Zones.Count)
        {
            error = $"구역 번호는 1~{Profile.Zones.Count}입니다.";
            return false;
        }

        var zone = Profile.Zones[zoneNumber - 1];
        if (bay < 1 || bay > zone.BayCount)
        {
            error = $"{zone.Name}의 연은 1~{zone.BayCount}입니다.";
            return false;
        }

        if (level < 0 || level >= zone.LevelCount)
        {
            error = $"{zone.Name}의 단은 0~{zone.LevelCount - 1}입니다.";
            return false;
        }

        int boardIndex = (bay - 1) / CrpLimits.BaysPerBoard;
        var board = _byId[zone.BoardIds[boardIndex]];
        int localBay = bay - board.FirstBay + 1;

        address = new SimPointAddress(board, localBay, level, (localBay - 1) * board.LevelCount + level);
        error = string.Empty;
        return true;
    }
}
