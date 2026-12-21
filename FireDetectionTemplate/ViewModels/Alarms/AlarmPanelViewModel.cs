using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireDetectionTemplate.Models.Alarms;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Alarms;
using FireDetectionTemplate.Services.Monitoring;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.ViewModels.Alarms;

/// <summary>화재 경보 목록 한 줄의 표시</summary>
public sealed record FireAlarmRow(
    long Id,
    int ZoneId,
    DetectorLocation Location,
    string TimeText,
    string LocationText,
    string CauseText,
    string TemperatureText,
    string StateText,
    FireRowState State);

public enum FireRowState
{
    /// <summary>발생 중, 확인 전</summary>
    Active,

    /// <summary>확인했지만 아직 발생 중</summary>
    AcknowledgedActive,

    /// <summary>확인 전에 정상으로 돌아옴</summary>
    Cleared,
}

/// <summary>상단 알림 목록 한 줄의 표시</summary>
public sealed record NoticeRow(
    long Id,
    NoticeKind Kind,
    string TimeText,
    string Title,
    string Detail,
    string StateText,
    bool IsActive,
    bool IsAcknowledged,
    int? ZoneId,
    DetectorLocation? Location);

/// <summary>구역 보기를 누름 (MainViewModel이 상태판으로 화면을 바꿔 엶)</summary>
public sealed class ZoneRequestedEventArgs(int zoneId, DetectorLocation? location) : EventArgs
{
    public int ZoneId { get; } = zoneId;
    public DetectorLocation? Location { get; } = location;
}

/// <summary>
/// 화재 경보 팝업(접으면 빨간 띠)과 상단 "알림" 목록입니다. 어느 화면에서든 보이도록 MainWindow 위층에 붙습니다.
/// </summary>
/// <remarks>
/// 경보 변화는 1초를 기다리지 않고 바로 UI 스레드로 넘깁니다. 한꺼번에 몰려오면 한 번에 묶어 반영합니다.
/// <see cref="Start"/>를 UI 스레드에서 불러야 변화를 받기 시작합니다. 테스트는 <see cref="Refresh"/>를 직접 부릅니다.
/// </remarks>
public sealed partial class AlarmPanelViewModel : ObservableObject, IDisposable
{
    private readonly IAlarmService _alarms;
    private readonly ILogger<AlarmPanelViewModel> _logger;
    private SynchronizationContext? _uiContext;
    private int _posted;
    private long _lastFireRaiseCount;

    public AlarmPanelViewModel(IAlarmService alarms, ILogger<AlarmPanelViewModel> logger)
    {
        _alarms = alarms;
        _logger = logger;
        Refresh();
    }

    /// <summary>구역 보기를 누르면 발생합니다.</summary>
    public event EventHandler<ZoneRequestedEventArgs>? ZoneRequested;

    [ObservableProperty]
    private IReadOnlyList<FireAlarmRow> _fires = [];

    [ObservableProperty]
    private IReadOnlyList<NoticeRow> _notices = [];

    /// <summary>화재 팝업을 펼친 상태 (접으면 빨간 띠)</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFirePopupVisible), nameof(IsFireBannerVisible))]
    private bool _isFireExpanded = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFirePopupVisible), nameof(IsFireBannerVisible))]
    private bool _hasFires;

    public bool IsFirePopupVisible => HasFires && IsFireExpanded;

    public bool IsFireBannerVisible => HasFires && !IsFireExpanded;

    [ObservableProperty]
    private string _fireTitle = "";

    /// <summary>빨간 띠에 보여 줄 위치 (앞의 몇 건만)</summary>
    [ObservableProperty]
    private string _fireSummary = "";

    [ObservableProperty]
    private int _unacknowledgedFireCount;

    [ObservableProperty]
    private bool _isBuzzerOn;

    [ObservableProperty]
    private bool _isMuted;

    [ObservableProperty]
    private int _unacknowledgedNoticeCount;

    [ObservableProperty]
    private bool _isNoticePanelOpen;

    public void Start()
    {
        if (_uiContext != null) return;
        _uiContext = SynchronizationContext.Current ?? throw new InvalidOperationException("UI 스레드에서 시작해야 합니다");
        _alarms.Changed += OnAlarmsChanged;
        Refresh();
    }

    private void OnAlarmsChanged(object? sender, EventArgs e)
    {
        if (Interlocked.Exchange(ref _posted, 1) == 1) return;
        _uiContext!.Post(_ =>
        {
            Volatile.Write(ref _posted, 0);
            Refresh();
        }, null);
    }

    /// <summary>경보 서비스의 최신 상태를 반영합니다. UI 스레드에서 부릅니다.</summary>
    public void Refresh()
    {
        try
        {
            var snapshot = _alarms.Current;

            Fires = snapshot.Fires.Select(ToRow).ToList();
            Notices = snapshot.Notices.Select(ToRow).ToList();
            HasFires = Fires.Count > 0;
            UnacknowledgedFireCount = snapshot.Fires.Count(f => !f.IsAcknowledged);
            int active = snapshot.Fires.Count(f => f.IsActive);
            FireTitle = active == Fires.Count ? $"화재 {Fires.Count}건" : $"화재 {Fires.Count}건 (발생 중 {active}건)";
            FireSummary = SummaryOf(Fires);
            IsBuzzerOn = snapshot.BuzzerOn;
            IsMuted = snapshot.Muted;
            UnacknowledgedNoticeCount = snapshot.Notices.Count(n => !n.IsAcknowledged);

            // 새 화재가 나면 접어 둔 팝업을 다시 펼친다.
            if (snapshot.FireRaiseCount != _lastFireRaiseCount)
            {
                _lastFireRaiseCount = snapshot.FireRaiseCount;
                IsFireExpanded = true;
            }
            if (!HasFires) IsFireExpanded = true; // 다음 화재는 펼친 상태로
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "경보 화면 갱신 중 오류");
        }
    }

    /// <summary>발생 중인 화재부터 최대 3건의 위치와 원인. 나머지는 건수로 줄인다.</summary>
    public static string SummaryOf(IReadOnlyList<FireAlarmRow> fires)
    {
        const int max = 3;
        var shown = fires.OrderBy(f => f.State == FireRowState.Cleared).Take(max).Select(f => $"{f.LocationText} {f.CauseText}");
        string text = string.Join("   ", shown);
        return fires.Count > max ? $"{text}   외 {fires.Count - max}건" : text;
    }

    // ------------------------------------------------------------------ 화재

    [RelayCommand]
    private void AcknowledgeFire(FireAlarmRow? row)
    {
        if (row != null) _alarms.AcknowledgeFire(row.Id);
    }

    [RelayCommand]
    private void AcknowledgeAllFires() => _alarms.AcknowledgeAllFires();

    [RelayCommand]
    private void SilenceBuzzer() => _alarms.SilenceBuzzer();

    [RelayCommand]
    private void CollapseFire() => IsFireExpanded = false;

    [RelayCommand]
    private void ExpandFire() => IsFireExpanded = true;

    [RelayCommand]
    private void ShowFireZone(FireAlarmRow? row)
    {
        if (row == null) return;
        IsFireExpanded = false; // 격자를 볼 수 있게 접는다 (빨간 띠는 남음)
        ZoneRequested?.Invoke(this, new ZoneRequestedEventArgs(row.ZoneId, row.Location));
    }

    // ------------------------------------------------------------------ 알림

    [RelayCommand]
    private void ToggleNoticePanel() => IsNoticePanelOpen = !IsNoticePanelOpen;

    [RelayCommand]
    private void CloseNoticePanel() => IsNoticePanelOpen = false;

    [RelayCommand]
    private void AcknowledgeNotice(NoticeRow? row)
    {
        if (row != null) _alarms.AcknowledgeNotice(row.Id);
    }

    [RelayCommand]
    private void AcknowledgeAllNotices() => _alarms.AcknowledgeAllNotices();

    [RelayCommand]
    private void ShowNoticeZone(NoticeRow? row)
    {
        if (row?.ZoneId is not int zoneId) return;
        IsNoticePanelOpen = false;
        ZoneRequested?.Invoke(this, new ZoneRequestedEventArgs(zoneId, row.Location));
    }

    // ------------------------------------------------------------------ 표시 문구

    public static FireAlarmRow ToRow(FireAlarmEntry e)
    {
        var state = !e.IsActive ? FireRowState.Cleared : e.IsAcknowledged ? FireRowState.AcknowledgedActive : FireRowState.Active;
        string stateText = state switch
        {
            FireRowState.Cleared when e.IsRestored => "재시작 전 발생 · 확인 필요",
            FireRowState.Cleared => e.ClearDetail is { Length: > 0 } detail
                ? $"해제 {Time(e.ClearedAt!.Value)} ({detail})"
                : $"복귀됨 {Time(e.ClearedAt!.Value)}",
            FireRowState.AcknowledgedActive => "확인됨 · 발생 중",
            _ => "발생 중",
        };
        if (e.Occurrences > 1) stateText += $" · {e.Occurrences}회째";

        return new FireAlarmRow(
            e.Id,
            e.ZoneId,
            e.Location,
            e.IsRestored ? e.RaisedAt.ToLocalTime().ToString("MM-dd HH:mm:ss") : Time(e.RaisedAt), // 되살린 줄은 다른 날일 수 있음
            $"{e.ZoneName}, {e.Location.Bay}연 {e.Location.Level}단",
            MonitoringEventLogger.CauseText(e.Cause),
            e.Temperature is double t ? $"{t:0.0}℃" : "-",
            stateText,
            state);
    }

    public static NoticeRow ToRow(NoticeEntry e)
    {
        string state = e.IsActive
            ? e.IsAcknowledged ? "확인됨 · 계속 중" : "발생 중"
            : $"복구됨 {Time(e.ClearedAt!.Value)}";
        return new NoticeRow(e.Id, e.Kind, Time(e.RaisedAt), e.Title, e.Detail, state, e.IsActive, e.IsAcknowledged, e.ZoneId, e.Location);
    }

    private static string Time(DateTimeOffset time) => time.ToLocalTime().ToString("HH:mm:ss");

    public void Dispose() => _alarms.Changed -= OnAlarmsChanged;
}
