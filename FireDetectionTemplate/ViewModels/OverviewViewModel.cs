using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Services.Monitoring;
using FireDetectionTemplate.ViewModels.Alarms;
using FireDetectionTemplate.ViewModels.Monitoring;

namespace FireDetectionTemplate.ViewModels;

/// <summary>선택한 칸의 상세 표시</summary>
public sealed record SelectedCellInfo(
    string Title,
    DetectorStatus Status,
    string StatusText,
    string CauseText,
    string TemperatureText,
    string LastReceivedText,
    string DeviceText,
    bool DeviceOffline);

/// <summary>
/// 전체 상태판과 구역 상세 화면입니다. 감시 상태를 계속 유지해야 하므로 Singleton으로 등록합니다.
/// </summary>
/// <remarks>
/// 상태판(구역 카드)과 구역 상세는 같은 탭 안에서 오갑니다 (<see cref="DetailZone"/>가 null이면 상태판).
/// </remarks>
public sealed partial class OverviewViewModel : ObservableObject
{
    private readonly TimeProvider _timeProvider;

    public OverviewViewModel(MonitoringBoardViewModel board, TimeProvider timeProvider)
    {
        Board = board;
        _timeProvider = timeProvider;
        board.Refreshed += (_, _) => OnBoardRefreshed();
    }

    public MonitoringBoardViewModel Board { get; }

    /// <summary>상세로 보고 있는 구역 (null이면 상태판)</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDetailOpen), nameof(TabZone))]
    private ZoneMonitorViewModel? _detailZone;

    public bool IsDetailOpen => DetailZone != null;

    /// <summary>
    /// 구역 상세 위쪽 탭의 선택. 구역 목록을 다시 만들 때 목록이 선택을 null로 돌려도 상세가 닫히지 않게 null은 무시합니다.
    /// </summary>
    public ZoneMonitorViewModel? TabZone
    {
        get => DetailZone;
        set
        {
            if (value != null) OpenZone(value);
            else OnPropertyChanged();
        }
    }

    /// <summary>구역 상세에서 선택한 칸 인덱스 ((연-1) × 단 수 + 단, 없으면 -1). 격자 컨트롤과 양방향 바인딩됩니다.</summary>
    [ObservableProperty]
    private int _selectedIndex = -1;

    [ObservableProperty]
    private SelectedCellInfo? _selectedCell;

    [RelayCommand]
    public void OpenZone(ZoneMonitorViewModel? zone)
    {
        if (zone == null) return;
        if (!ReferenceEquals(zone, DetailZone)) SelectedIndex = -1;
        DetailZone = zone;
    }

    /// <summary>구역 상세를 열고 칸을 선택합니다 (경보 목록의 "구역 보기").</summary>
    /// <returns>구역을 찾았으면 true</returns>
    public bool ShowCell(int zoneId, Models.Reception.DetectorLocation? location)
    {
        var zone = Board.Find(zoneId);
        if (zone == null) return false;

        OpenZone(zone);
        SelectedIndex = location is { } l && l.Bay >= 1 && l.Bay <= zone.BayCount && l.Level >= 0 && l.Level < zone.LevelCount
            ? zone.IndexOf(l.Bay, l.Level)
            : -1;
        return true;
    }

    /// <summary>선택한 칸의 "온도 추이 보기"를 눌렀습니다.</summary>
    public event EventHandler<ZoneRequestedEventArgs>? TrendRequested;

    [RelayCommand]
    private void ShowTrend()
    {
        if (DetailZone is not { } zone || SelectedIndex < 0 || SelectedIndex >= zone.Cells.Length) return;
        var cell = zone.Cells[SelectedIndex];
        TrendRequested?.Invoke(this, new ZoneRequestedEventArgs(zone.ZoneId, new Models.Reception.DetectorLocation(zone.ZoneId, cell.Bay, cell.Level)));
    }

    [RelayCommand]
    private void ShowBoard()
    {
        DetailZone = null;
        SelectedIndex = -1;
    }

    partial void OnSelectedIndexChanged(int value) => UpdateSelectedCell();

    private void OnBoardRefreshed()
    {
        if (DetailZone != null && Board.Find(DetailZone.ZoneId) == null)
        {
            ShowBoard(); // 설정에서 구역을 지움
            return;
        }

        if (DetailZone != null && SelectedIndex >= DetailZone.Cells.Length) SelectedIndex = -1; // 구역 크기가 줄어듦
        UpdateSelectedCell();
        if (DetailZone != null) OnPropertyChanged(nameof(TabZone)); // 구역 목록을 다시 만든 뒤 탭 선택 되살리기
    }

    private void UpdateSelectedCell()
    {
        var zone = DetailZone;
        if (zone == null || SelectedIndex < 0 || SelectedIndex >= zone.Cells.Length)
        {
            SelectedCell = null;
            return;
        }

        var info = Describe(zone.Config, zone.Cells[SelectedIndex], _timeProvider.GetUtcNow());
        if (info != SelectedCell) SelectedCell = info;
    }

    public static SelectedCellInfo Describe(ZoneConfig zone, DetectorCellView cell, DateTimeOffset now)
    {
        string cause = cell.Cause == DetectorCause.None ? "-" : MonitoringEventLogger.CauseText(cell.Cause);
        string temperature = ZoneMonitorViewModel.TemperatureText(cell.Temperature);

        string lastReceived = "-";
        if (cell.LastReceivedAt is DateTimeOffset at)
        {
            var ago = now - at;
            string agoText = ago.TotalSeconds < 1 ? "방금" : ago.TotalMinutes < 1 ? $"{ago.TotalSeconds:0}초 전" : ago.TotalHours < 1 ? $"{ago.TotalMinutes:0}분 전" : $"{ago.TotalHours:0}시간 전";
            lastReceived = $"{at.ToLocalTime():HH:mm:ss} ({agoText})";
        }

        int boardIndex = (cell.Bay - 1) / CrpLimits.BaysPerBoard;
        string device = boardIndex < zone.BoardIds.Count
            ? $"{zone.BoardIds[boardIndex]} ({CrpLimits.BayRangeOfBoard(boardIndex, zone.BayCount).FirstBay}~{CrpLimits.BayRangeOfBoard(boardIndex, zone.BayCount).LastBay}연)"
            : "-";
        if (cell.DeviceOffline) device += " · 통신 두절";

        return new SelectedCellInfo(
            $"{cell.Bay}연 {cell.Level}단",
            cell.Status,
            StatusNames.Of(cell.Status),
            cause,
            temperature,
            lastReceived,
            device,
            cell.DeviceOffline);
    }
}
