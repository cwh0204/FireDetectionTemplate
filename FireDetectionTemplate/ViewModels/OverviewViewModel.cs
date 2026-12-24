using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Communication.Commands;
using FireDetectionTemplate.Services.Dialogs;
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
    bool DeviceOffline,
    string DeltaText);

/// <summary>
/// 전체 상태판과 구역 상세 화면입니다. 감시 상태를 계속 유지해야 하므로 Singleton으로 등록합니다.
/// </summary>
/// <remarks>
/// 상태판(구역 카드)과 구역 상세는 같은 탭 안에서 오갑니다 (<see cref="DetailZone"/>가 null이면 상태판).
/// </remarks>
public sealed partial class OverviewViewModel : ObservableObject
{
    private readonly TimeProvider _timeProvider;
    private readonly IDetectorResetService _resetService;
    private readonly IDialogService _dialog;
    private readonly IDetectorPickerService _picker;

    public OverviewViewModel(
        MonitoringBoardViewModel board,
        TimeProvider timeProvider,
        IDetectorResetService resetService,
        IDialogService dialog,
        IDetectorPickerService picker)
    {
        _picker = picker;
        Board = board;
        _resetService = resetService;
        _dialog = dialog;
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

    /// <summary>범위 전체를 표시할 보드 (0부터, 없으면 -1). 확인할 곳에서 보드로 묶인 줄을 눌렀을 때 켜집니다.</summary>
    [ObservableProperty]
    private int _highlightedBoard = -1;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResetDetectorCommand))]
    private SelectedCellInfo? _selectedCell;

    /// <summary>마지막 감지기 리셋의 진행·결과 (없으면 null). 다른 칸을 골라도 헷갈리지 않게 위치를 함께 적습니다.</summary>
    [ObservableProperty]
    private string? _resetStatusText;

    /// <summary>여러 개 리셋의 진행·결과 (없으면 null)</summary>
    [ObservableProperty]
    private string? _resetManyStatusText;

    /// <summary>리셋 명령을 보내는 중 (하나씩 리셋과 여러 개 리셋이 겹치지 않게)</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResetDetectorCommand), nameof(ResetManyCommand))]
    private bool _isResetting;

    [RelayCommand]
    public void OpenZone(ZoneMonitorViewModel? zone)
    {
        if (zone == null) return;
        if (ReferenceEquals(zone, DetailZone)) return;

        SelectedIndex = -1;
        DetailZone = zone;
        GotoError = "";
        if (!IsResetting) ResetManyStatusText = null;
        UpdateDetailIssues();
        if (zone.Issues.Count > 0) SelectIssue(zone.Issues[0]); // 가장 급한 칸부터 보여 준다
    }

    private void SelectIssue(ZoneIssue issue)
    {
        SelectedIndex = issue.CellIndex;
        HighlightedBoard = issue.Board ?? -1; // 칸을 바꾸면 꺼지므로 나중에 켠다
    }

    /// <summary>보고 있는 구역의 확인할 곳</summary>
    public ObservableCollection<IssueRow> DetailIssues { get; } = [];

    [ObservableProperty]
    private string _detailIssueTitle = "";

    /// <summary>확인할 곳 목록에서 한 줄을 누름: 그 구역 상세를 열고 칸을 선택합니다.</summary>
    [RelayCommand]
    public void OpenIssue(IssueRow? row)
    {
        if (row == null || Board.Find(row.Issue.ZoneId) is not { } zone) return;
        OpenZone(zone);
        if (row.Issue.CellIndex < zone.Cells.Length) SelectIssue(row.Issue);
    }

    /// <summary>구역 상세를 열고 칸을 선택합니다 (구역이 하나일 때 상태판의 칸 클릭).</summary>
    [RelayCommand]
    public void OpenCell(ZoneCell? cell)
    {
        if (cell == null) return;
        OpenZone(cell.Zone);
        if (cell.Index >= 0 && cell.Index < cell.Zone.Cells.Length) SelectedIndex = cell.Index;
    }

    /// <summary>위치 찾기: 연 번호 입력</summary>
    [ObservableProperty]
    private string _gotoBay = "";

    /// <summary>위치 찾기: 단 번호 입력</summary>
    [ObservableProperty]
    private string _gotoLevel = "";

    /// <summary>위치 찾기 입력이 잘못됐을 때의 안내 (없으면 빈 문자열)</summary>
    [ObservableProperty]
    private string _gotoError = "";

    /// <summary>입력한 연·단의 칸을 선택합니다.</summary>
    [RelayCommand]
    public void GotoCell()
    {
        if (DetailZone is not { } zone) return;
        if (int.TryParse(GotoBay, out int bay) && int.TryParse(GotoLevel, out int level)
            && bay >= 1 && bay <= zone.BayCount && level >= 0 && level < zone.LevelCount)
        {
            GotoError = "";
            SelectedIndex = zone.IndexOf(bay, level);
        }
        else
        {
            GotoError = $"1~{zone.BayCount}연, 0~{zone.LevelCount - 1}단";
        }
    }

    partial void OnGotoBayChanged(string value) => GotoError = "";

    partial void OnGotoLevelChanged(string value) => GotoError = "";

    private void UpdateDetailIssues()
    {
        IReadOnlyList<IssueRow> rows = [];
        if (DetailZone is { } zone)
        {
            int index = SelectedIndex;
            bool selected = index >= 0 && index < zone.Cells.Length;
            rows = [.. Board.Issues
                .Where(r => r.Issue.ZoneId == zone.ZoneId)
                .Select(r => r with { IsSelected = selected && r.Issue.Covers(index, zone.Cells[index]) })];
        }
        if (HighlightedBoard >= 0 && !rows.Any(r => r.Issue.Board == HighlightedBoard)) HighlightedBoard = -1; // 복구됨
        IssueRow.Sync(DetailIssues, rows);
        DetailIssueTitle = rows.Count == 0 ? "확인할 곳 없음" : $"확인할 곳 {rows.Count:N0}건";
        ResetManyCommand.NotifyCanExecuteChanged();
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

    /// <summary>
    /// 선택한 감지기에 리셋 명령을 보냅니다. 화면의 상태는 바꾸지 않습니다 (감지기가 정상 값을 보내야 화재가 풀림).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanResetDetector))]
    private async Task ResetDetectorAsync()
    {
        if (DetailZone is not { } zone || SelectedIndex < 0 || SelectedIndex >= zone.Cells.Length) return;

        // 확인 창이 떠 있는 동안 선택이나 구역 설정이 바뀌어도, 확인한 그 감지기에만 보낸다.
        var cell = zone.Cells[SelectedIndex];
        var config = zone.Config;
        var location = new DetectorLocation(zone.ZoneId, cell.Bay, cell.Level);
        string place = $"{cell.Bay}연 {cell.Level}단";

        string warning = cell.Status == DetectorStatus.Alarm
            ? "지금 화재 상태입니다. 현장을 먼저 확인하세요.\n"
            : "";
        bool confirmed = await _dialog.ShowConfirmAsync(
            "감지기 리셋",
            $"{zone.Name}, {place} 감지기를 리셋할까요?\n\n{warning}리셋하는 동안에는 이 감지기가 화재를 감지하지 못할 수 있습니다.",
            confirmText: "리셋",
            isDanger: true);
        if (!confirmed) return;

        if (Board.Find(location.ZoneId) is not { } current || !HasSamePlacement(current.Config, config))
        {
            ResetStatusText = $"{place}: 구역 설정이 바뀌어 보내지 않았습니다.";
            return;
        }

        ResetStatusText = $"{place}: 리셋 명령을 보내고 응답을 기다리는 중…";
        IsResetting = true;
        DeviceCommandOutcome outcome;
        try
        {
            outcome = await _resetService.ResetAsync(location);
        }
        finally
        {
            IsResetting = false;
        }

        ResetStatusText = $"{place}: " + outcome switch
        {
            DeviceCommandOutcome.Acknowledged => "CRP가 리셋 명령을 받았습니다. 감지기가 정상 값을 보내면 상태가 바뀝니다.",
            DeviceCommandOutcome.NoResponse => "CRP가 응답하지 않습니다. 리셋됐는지 알 수 없습니다.",
            DeviceCommandOutcome.NotConnected => "CRP가 연결되어 있지 않아 보내지 않았습니다.",
            _ => "리셋 명령을 보내지 못했습니다. 자세한 내용은 로그를 확인하세요.",
        };
    }

    private bool CanResetDetector() => !IsResetting && SelectedCell is { DeviceOffline: false, Status: not DetectorStatus.Unknown };

    /// <summary>
    /// 이상 감지기 목록에서 고른 감지기들을 하나씩 차례로 리셋합니다 (앞 감지기의 응답을 받고 다음으로).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanResetMany))]
    private async Task ResetManyAsync()
    {
        if (DetailZone is not { } zone) return;

        // 창이 떠 있는 동안 다른 구역으로 옮겨도, 고른 그 감지기에만 보낸다.
        var (config, zoneId, zoneName) = (zone.Config, zone.ZoneId, zone.Name);
        var picked = await _picker.PickForResetAsync(zoneName, ZoneIssues.BuildResetChoices(config, zone.Cells));
        if (picked.Count == 0) return;

        int fires = picked.Count(c => c.Status == DetectorStatus.Alarm);
        string warning = fires > 0 ? $"화재 상태인 감지기가 {fires:N0}개 있습니다. 현장을 먼저 확인하세요.\n" : "";
        bool confirmed = await _dialog.ShowConfirmAsync(
            "여러 감지기 리셋",
            $"{zoneName}, 감지기 {picked.Count:N0}개를 차례로 리셋할까요?\n\n{warning}리셋하는 동안에는 이 감지기들이 화재를 감지하지 못할 수 있습니다.",
            confirmText: $"{picked.Count:N0}개 리셋",
            isDanger: true);
        if (!confirmed) return;

        IsResetting = true;
        try
        {
            ResetManyStatusText = await SendResetsAsync(zoneId, zoneName, config, picked);
        }
        finally
        {
            IsResetting = false;
        }
    }

    private bool CanResetMany() => !IsResetting && DetailZone is { } zone && zone.Cells.Any(ZoneIssues.IsResettable);

    /// <returns>결과 요약</returns>
    private async Task<string> SendResetsAsync(int zoneId, string zoneName, ZoneConfig config, IReadOnlyList<DetectorChoice> picked)
    {
        int acknowledged = 0;
        var notDone = new List<(string Reason, string Place)>();
        var silentDevices = new HashSet<string>();

        for (int i = 0; i < picked.Count; i++)
        {
            var choice = picked[i];
            if (Board.Find(zoneId) is not { } current || !HasSamePlacement(current.Config, config))
            {
                notDone.AddRange(picked.Skip(i).Select(c => ("구역 설정이 바뀌어 보내지 않음", c.Place)));
                break;
            }

            // 고른 뒤에 상태가 바뀌었으면 보내지 않는다: 새로 난 화재를 확인 없이 지우지 않고, 정상으로 돌아온 감지기는 멈추지 않게.
            var now = current.Cells[current.IndexOf(choice.Location.Bay, choice.Location.Level)].Status;
            if (now == DetectorStatus.Normal || (now == DetectorStatus.Alarm && choice.Status != DetectorStatus.Alarm))
            {
                notDone.Add(("상태가 바뀌어 보내지 않음", choice.Place));
                continue;
            }

            if (silentDevices.Contains(choice.Device))
            {
                notDone.Add(("CRP가 응답하지 않아 건너뜀", choice.Place));
                continue;
            }

            ResetManyStatusText = $"{zoneName}: {picked.Count:N0}개 중 {i + 1:N0}번째, {choice.Place} 응답을 기다리는 중…";
            var outcome = await _resetService.ResetAsync(choice.Location);
            if (outcome == DeviceCommandOutcome.Acknowledged)
            {
                acknowledged++;
                continue;
            }

            silentDevices.Add(choice.Device);
            notDone.Add((outcome switch
            {
                DeviceCommandOutcome.NoResponse => "응답 없음",
                DeviceCommandOutcome.NotConnected => "CRP 연결 안 됨",
                _ => "전송 실패",
            }, choice.Place));
        }

        var lines = new List<string> { $"{zoneName}: {picked.Count:N0}개 중 {acknowledged:N0}개를 CRP가 받았습니다." };
        lines.AddRange(notDone.GroupBy(x => x.Reason).Select(g => $"{g.Key} {g.Count():N0}개: {Places([.. g.Select(x => x.Place)])}"));
        if (acknowledged > 0) lines.Add("감지기가 정상 값을 보내면 상태가 바뀝니다.");
        return string.Join("\n", lines);
    }

    private static string Places(IReadOnlyList<string> places)
    {
        const int max = 4;
        string more = places.Count > max ? $" 외 {places.Count - max:N0}개" : "";
        return string.Join(", ", places.Take(max)) + more;
    }

    private static bool HasSamePlacement(ZoneConfig a, ZoneConfig b)
        => a.BayCount == b.BayCount && a.LevelCount == b.LevelCount && a.ChannelId == b.ChannelId && a.BoardIds.SequenceEqual(b.BoardIds);

    [RelayCommand]
    private void ShowBoard()
    {
        DetailZone = null;
        SelectedIndex = -1;
    }

    /// <summary>Esc: 전체 구역으로 돌아갑니다. 리셋 확인 창이 떠 있거나 응답을 기다리는 중에는 무시합니다.</summary>
    [RelayCommand]
    private void GoBack()
    {
        if (!ResetDetectorCommand.IsRunning && !ResetManyCommand.IsRunning) ShowBoard();
    }

    partial void OnSelectedIndexChanged(int value)
    {
        HighlightedBoard = -1;
        UpdateSelectedCell();
        UpdateDetailIssues();
        if (!ResetDetectorCommand.IsRunning) ResetStatusText = null;
    }

    private void OnBoardRefreshed()
    {
        if (DetailZone != null && Board.Find(DetailZone.ZoneId) == null)
        {
            ShowBoard(); // 설정에서 구역을 지움
            return;
        }

        if (DetailZone != null && SelectedIndex >= DetailZone.Cells.Length) SelectedIndex = -1; // 구역 크기가 줄어듦
        UpdateSelectedCell();
        UpdateDetailIssues();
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

        var info = Describe(zone.Config, zone.Cells[SelectedIndex], _timeProvider.GetUtcNow(), zone.Average);
        if (info != SelectedCell) SelectedCell = info;
    }

    public static SelectedCellInfo Describe(ZoneConfig zone, DetectorCellView cell, DateTimeOffset now, double? average = null)
    {
        string delta = "";
        if (cell.Temperature is double t && average is double mean
            && cell.Status is (DetectorStatus.Normal or DetectorStatus.Warning or DetectorStatus.Alarm))
        {
            double diff = Math.Round(t - mean, 1);
            delta = diff == 0 ? "구역 평균과 같음" : $"구역 평균보다 {Math.Abs(diff):0.0}℃ {(diff > 0 ? "높음" : "낮음")}";
        }

        string cause = cell.Cause == DetectorCause.None ? "-" : MonitoringEventLogger.CauseText(cell.Cause);
        string temperature = ZoneMonitorViewModel.TemperatureText(cell.Temperature);
        if (cell.Temperature != null && cell.Status == DetectorStatus.Offline)
        {
            // 끊기기 전 온도를 지금 온도로 오해하지 않게 작은 글자로만 보여 준다.
            delta = $"마지막 값 {temperature}";
            temperature = "-";
        }
        else if (cell.Temperature != null && cell.DeviceOffline)
        {
            delta = "통신이 끊기기 전 마지막 값"; // 화재로 남은 칸: 온도는 그대로 두고 오래된 값임을 알린다
        }

        string lastReceived = "-";
        if (cell.LastReceivedAt is DateTimeOffset at)
        {
            var ago = now - at;
            string agoText = ago.TotalSeconds < 1 ? "방금" : ago.TotalMinutes < 1 ? $"{ago.TotalSeconds:0}초 전" : ago.TotalHours < 1 ? $"{ago.TotalMinutes:0}분 전" : $"{ago.TotalHours:0}시간 전";
            lastReceived = $"{at.ToLocalTime():HH:mm:ss} ({agoText})";
        }

        int boardIndex = (cell.Bay - 1) / CrpLimits.BaysPerBoard;
        string device = boardIndex < zone.BoardIds.Count
            ? $"CRP {zone.BoardIds[boardIndex]} ({CrpLimits.BayRangeOfBoard(boardIndex, zone.BayCount).FirstBay}~{CrpLimits.BayRangeOfBoard(boardIndex, zone.BayCount).LastBay}연)"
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
            cell.DeviceOffline,
            delta);
    }
}
