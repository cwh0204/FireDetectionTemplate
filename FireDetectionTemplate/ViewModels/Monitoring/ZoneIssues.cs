using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Dialogs;
using FireDetectionTemplate.Services.Monitoring;

namespace FireDetectionTemplate.ViewModels.Monitoring;

/// <summary>
/// "확인할 곳" 하나입니다 (감지기 하나, 또는 보드 단위로 묶은 여러 개).
/// </summary>
/// <param name="Key">같은 문제인지 구분하는 값 (처음 본 시각을 기억하는 데 씀)</param>
/// <param name="CellIndex">누르면 선택할 칸 ((연-1) × 단 수 + 단)</param>
/// <param name="Place">구역 안 위치 (예: "21연 6단", "보드 603")</param>
/// <param name="Rank">급한 순서 (작을수록 급함)</param>
/// <param name="Board">보드 단위로 묶은 줄이면 그 보드 (0부터), 감지기 하나면 null</param>
public sealed record ZoneIssue(
    string Key,
    int ZoneId,
    DetectorStatus Status,
    int CellIndex,
    string Place,
    string Detail,
    string ValueText,
    int Rank,
    int? Board = null)
{
    /// <summary>선택한 칸이 이 줄에 해당하는지 (보드로 묶은 줄은 그 보드의 같은 상태 칸 모두)</summary>
    public bool Covers(int cellIndex, DetectorCellView cell) => Board is int board
        ? board == (cell.Bay - 1) / CrpLimits.BaysPerBoard && cell.Status == Status
            && (Status != DetectorStatus.Offline || cell.DeviceOffline == (Rank == ZoneIssues.DeviceOfflineRank))
        : cellIndex == CellIndex;
}

/// <summary>
/// 축소 격자 위에 붙이는 위치 표시 하나입니다. 붙어 있는 같은 상태의 칸은 하나로 묶습니다.
/// </summary>
public sealed record ZoneCallout(
    DetectorStatus Status,
    int FirstBay,
    int LastBay,
    int FirstLevel,
    int LastLevel,
    int Count,
    string Text);

/// <summary>
/// 칸 상태에서 "확인할 곳" 목록과 격자 위 위치 표시를 만듭니다.
/// </summary>
/// <remarks>
/// 화재와 주의는 감지기마다 한 줄입니다. 장비 통신 두절은 보드마다 한 줄이고,
/// 고장·감지기 두절은 한 보드에 <see cref="MaxRowsPerBoard"/>개를 넘으면 보드 한 줄로 묶습니다 (목록이 수백 줄로 덮이지 않게).
/// </remarks>
public static class ZoneIssues
{
    public const int MaxRowsPerBoard = 5;

    /// <summary>보드 통신 두절의 급한 순서</summary>
    internal const int DeviceOfflineRank = 2;

    public static IReadOnlyList<ZoneIssue> Build(ZoneConfig zone, ReadOnlySpan<DetectorCellView> cells)
    {
        var issues = new List<ZoneIssue>();
        var groups = new Dictionary<(int Board, DetectorStatus Status, bool Device), List<int>>();

        for (int i = 0; i < cells.Length; i++)
        {
            var cell = cells[i];
            switch (cell.Status)
            {
                case DetectorStatus.Alarm:
                case DetectorStatus.Warning:
                    issues.Add(new ZoneIssue(CellKey(zone, cell), zone.Id, cell.Status, i, PlaceOf(cell),
                        MonitoringEventLogger.CauseText(cell.Cause), ValueOf(cell), cell.Status == DetectorStatus.Alarm ? 0 : 1));
                    break;
                case DetectorStatus.Fault:
                case DetectorStatus.Offline:
                    var key = (BoardOf(cell), cell.Status, cell.Status == DetectorStatus.Offline && cell.DeviceOffline);
                    if (!groups.TryGetValue(key, out var list)) groups[key] = list = [];
                    list.Add(i);
                    break;
            }
        }

        foreach (var ((board, status, device), indexes) in groups)
        {
            int rank = device ? DeviceOfflineRank : status == DetectorStatus.Fault ? 3 : 4;
            string detail = device ? "CRP 통신 두절" : status == DetectorStatus.Fault ? "감지기 고장" : "감지기 두절";
            if (device || indexes.Count > MaxRowsPerBoard)
            {
                issues.Add(new ZoneIssue($"{zone.Id}/{status}/{device}/board{board}", zone.Id, status, indexes[0],
                    $"CRP {BoardName(zone, board)}", detail, $"{indexes.Count:N0}개", rank, board));
            }
            else
            {
                foreach (int i in indexes)
                    issues.Add(new ZoneIssue(CellKey(zone, cells[i]), zone.Id, status, i, PlaceOf(cells[i]), detail, StatusNames.Of(status), rank));
            }
        }

        return [.. issues.OrderBy(x => x.Rank).ThenBy(x => x.CellIndex)];
    }

    /// <summary>여러 개 리셋에서 고를 수 있는 칸. 두절은 설치하지 않은 칸까지 섞이므로 빼고, 보드 통신이 끊긴 칸은 명령을 보낼 수 없어 뺍니다.</summary>
    public static bool IsResettable(DetectorCellView cell)
        => !cell.DeviceOffline && cell.Status is DetectorStatus.Alarm or DetectorStatus.Warning or DetectorStatus.Fault;

    /// <summary>여러 개 리셋 목록 (화재 → 주의 → 고장, 같은 상태는 위치 순서)</summary>
    public static IReadOnlyList<DetectorChoice> BuildResetChoices(ZoneConfig zone, IEnumerable<DetectorCellView> cells)
        => [.. cells
            .Where(IsResettable)
            .OrderBy(c => c.Status switch { DetectorStatus.Alarm => 0, DetectorStatus.Warning => 1, _ => 2 })
            .Select(c => new DetectorChoice(
                new DetectorLocation(zone.Id, c.Bay, c.Level),
                c.Status,
                PlaceOf(c),
                c.Status == DetectorStatus.Fault ? "감지기 고장" : ValueOf(c),
                BoardName(zone, BoardOf(c))))];

    /// <summary>
    /// 격자 위 위치 표시. 두절은 만들지 않습니다 (회색 칸과 "확인할 곳" 목록으로 알 수 있고, 표시가 다른 칸의 상태를 가림).
    /// </summary>
    public static IReadOnlyList<ZoneCallout> BuildCallouts(ZoneConfig zone, ReadOnlySpan<DetectorCellView> cells)
    {
        int levels = zone.LevelCount;
        var visited = new bool[cells.Length];
        var callouts = new List<ZoneCallout>();
        var stack = new Stack<int>();

        for (int start = 0; start < cells.Length; start++)
        {
            if (visited[start] || cells[start].Status is DetectorStatus.Normal or DetectorStatus.Unknown or DetectorStatus.Offline) continue;

            // 붙어 있는(대각선 포함) 같은 상태의 칸을 모은다.
            var first = cells[start];
            int minBay = first.Bay, maxBay = first.Bay, minLevel = first.Level, maxLevel = first.Level, count = 0;
            double? hottest = null;
            var cause = DetectorCause.None;

            visited[start] = true;
            stack.Push(start);
            while (stack.TryPop(out int index))
            {
                var cell = cells[index];
                count++;
                minBay = Math.Min(minBay, cell.Bay);
                maxBay = Math.Max(maxBay, cell.Bay);
                minLevel = Math.Min(minLevel, cell.Level);
                maxLevel = Math.Max(maxLevel, cell.Level);
                cause |= cell.Cause;
                if (cell.Temperature is double t && !(t <= hottest)) hottest = t;

                for (int bay = cell.Bay - 1; bay <= cell.Bay + 1; bay++)
                {
                    for (int level = cell.Level - 1; level <= cell.Level + 1; level++)
                    {
                        if (bay < 1 || bay > zone.BayCount || level < 0 || level >= levels) continue;
                        int next = (bay - 1) * levels + level;
                        if (visited[next] || cells[next].Status != first.Status) continue;
                        visited[next] = true;
                        stack.Push(next);
                    }
                }
            }

            string place = $"{Range(minBay, maxBay)}연 {Range(minLevel, maxLevel)}단";
            string text = first.Status switch
            {
                DetectorStatus.Alarm or DetectorStatus.Warning => $"{place} {ValueOf(first with { Cause = cause, Temperature = hottest })}",
                _ when count == 1 => $"{place} {StatusNames.Of(first.Status)}",
                _ => $"{StatusNames.Of(first.Status)} {count:N0}개",
            };
            callouts.Add(new ZoneCallout(first.Status, minBay, maxBay, minLevel, maxLevel, count, text));
        }

        return [.. callouts.OrderBy(c => c.Status switch
        {
            DetectorStatus.Alarm => 0,
            DetectorStatus.Warning => 1,
            _ => 2,
        }).ThenByDescending(c => c.Count)];
    }

    /// <summary>화재는 온도 때문일 때만 온도를, 연기·가스 때문이면 원인을 보여 준다 (정상 온도가 화재 온도처럼 보이지 않게).</summary>
    private static string ValueOf(DetectorCellView cell)
    {
        bool byTemperature = cell.Status == DetectorStatus.Warning || cell.Cause.HasFlag(DetectorCause.HighTemperature);
        return byTemperature && cell.Temperature is double t
            ? ZoneMonitorViewModel.TemperatureText(t)
            : MonitoringEventLogger.CauseText(cell.Cause);
    }

    private static string CellKey(ZoneConfig zone, DetectorCellView cell) => $"{zone.Id}/{cell.Status}/{cell.Bay}-{cell.Level}";

    private static string PlaceOf(DetectorCellView cell) => $"{cell.Bay}연 {cell.Level}단";

    private static int BoardOf(DetectorCellView cell) => (cell.Bay - 1) / CrpLimits.BaysPerBoard;

    private static string BoardName(ZoneConfig zone, int board) => board < zone.BoardIds.Count ? zone.BoardIds[board] : $"{board + 1}번째";

    private static string Range(int from, int to) => from == to ? $"{from}" : $"{from}~{to}";
}