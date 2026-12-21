using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireDetectionTemplate.Models.History;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Storage;
using FireDetectionTemplate.Services.Configuration;
using FireDetectionTemplate.Services.Dialogs;
using FireDetectionTemplate.Services.History;
using FireDetectionTemplate.ViewModels.Monitoring;
using FireDetectionTemplate.ViewModels.Settings;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.ViewModels.History;

/// <summary>이벤트 조회 기간</summary>
public enum EventPeriod
{
    Today,
    Week,
    Month,
    Custom,
}

/// <summary>이벤트 목록 한 줄</summary>
/// <param name="Badge">종류 표시 (예: "화재 발생"). 해제·복구는 정상 색</param>
/// <param name="CanShowTrend">감지기 하나의 화재·주의라서 추이로 넘어갈 수 있음</param>
public sealed record EventRow(StoredEvent Event, string TimeText, StatusBadge Badge, string ZoneText, string LocationText, string Content, bool CanShowTrend);

/// <summary>이벤트에서 추이로 넘어가는 요청</summary>
public sealed class DetectorTrendRequestedEventArgs(int zoneId, string zoneName, int bay, int level, DateTime around) : EventArgs
{
    public int ZoneId { get; } = zoneId;
    public string ZoneName { get; } = zoneName;
    public int Bay { get; } = bay;
    public int Level { get; } = level;

    /// <summary>이 시각(현지) 앞뒤를 봄</summary>
    public DateTime Around { get; } = around;
}

/// <summary>
/// 조회 화면의 "이벤트" 탭입니다. 조건을 바꾸면 바로 다시 조회하고, 앞서 하던 조회 결과는 버립니다.
/// </summary>
public sealed partial class EventHistoryViewModel : ObservableObject
{
    public const int PageSize = 200;

    private static readonly OptionItem<int?> AllZones = new(null, "전체 구역");

    private readonly IEventHistoryService _history;
    private readonly IMonitoringConfigService _config;
    private readonly IDialogService _dialog;
    private readonly IPasswordPromptService _password;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<EventHistoryViewModel> _logger;

    private int _queryVersion;
    private EventQuery? _query;
    private EventCursor? _next;
    private bool _suppressReload;

    public EventHistoryViewModel(
        IEventHistoryService history,
        IMonitoringConfigService config,
        IDialogService dialog,
        IPasswordPromptService password,
        TimeProvider timeProvider,
        ILogger<EventHistoryViewModel> logger)
    {
        _history = history;
        _config = config;
        _dialog = dialog;
        _password = password;
        _timeProvider = timeProvider;
        _logger = logger;

        _selectedKind = Kinds[0];
        _fromDate = Today;
        _toDate = Today;
    }

    /// <summary>"추이 보기"를 눌렀습니다.</summary>
    public event EventHandler<DetectorTrendRequestedEventArgs>? TrendRequested;

    public IReadOnlyList<OptionItem<EventKind>> Kinds { get; } =
    [
        new(EventKind.All, "전체 종류"),
        new(EventKind.Alarm, "화재"),
        new(EventKind.Warning, "주의"),
        new(EventKind.Fault, "고장"),
        new(EventKind.Offline, "두절"),
        new(EventKind.Operator, "사용자 조작"),
    ];

    public ObservableCollection<EventRow> Rows { get; } = [];

    [ObservableProperty]
    private IReadOnlyList<OptionItem<int?>> _zones = [AllZones];

    [ObservableProperty]
    private OptionItem<int?>? _selectedZone = AllZones;

    [ObservableProperty]
    private OptionItem<EventKind>? _selectedKind;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomPeriod))]
    private EventPeriod _period = EventPeriod.Today;

    /// <summary>직접 지정한 첫날</summary>
    [ObservableProperty]
    private DateTime? _fromDate;

    /// <summary>직접 지정한 마지막 날 (그날까지 포함)</summary>
    [ObservableProperty]
    private DateTime? _toDate;

    /// <summary>이 날짜 전의 이벤트를 삭제 (그날은 남김)</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteOldCommand))]
    private DateTime? _deleteBeforeDate;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadMoreCommand))]
    private bool _hasMore;

    [ObservableProperty]
    private string _statusText = string.Empty;

    /// <summary>목록 대신 보여 줄 안내 (없으면 null)</summary>
    [ObservableProperty]
    private string? _emptyText;

    public bool IsCustomPeriod => Period == EventPeriod.Custom;

    private DateTime Today => _timeProvider.GetLocalNow().Date;

    partial void OnSelectedZoneChanged(OptionItem<int?>? value) => ReloadOnChange(value != null);

    partial void OnSelectedKindChanged(OptionItem<EventKind>? value) => ReloadOnChange(value != null);

    partial void OnPeriodChanged(EventPeriod value) => ReloadOnChange(true);

    partial void OnFromDateChanged(DateTime? value) => ReloadOnChange(IsCustomPeriod);

    partial void OnToDateChanged(DateTime? value) => ReloadOnChange(IsCustomPeriod);

    private void ReloadOnChange(bool relevant)
    {
        if (relevant && !_suppressReload) _ = ReloadAsync();
    }

    /// <summary>조회 화면에 들어올 때 부릅니다: 구역 목록을 새로 읽고 다시 조회합니다.</summary>
    public async Task ActivateAsync()
    {
        await RefreshZonesAsync();
        await ReloadAsync();
    }

    /// <summary>설정에 있는 구역 + 이벤트에만 남은(지운) 구역</summary>
    private async Task RefreshZonesAsync()
    {
        try
        {
            var stored = await Task.Run(_history.GetZones);
            var current = _config.Current.Zones;
            var options = new List<OptionItem<int?>> { AllZones };
            options.AddRange(current.Select(z => new OptionItem<int?>(z.Id, z.Name)));
            options.AddRange(stored.Where(s => current.All(z => z.Id != s.ZoneId)).Select(s => new OptionItem<int?>(s.ZoneId, $"{s.Name} (지운 구역)")));

            int? selectedId = SelectedZone?.Value;
            _suppressReload = true;
            Zones = options;
            SelectedZone = options.FirstOrDefault(o => o.Value == selectedId) ?? AllZones;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "이벤트 구역 목록을 읽지 못했습니다");
        }
        finally
        {
            _suppressReload = false;
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    public async Task ReloadAsync()
    {
        int version = ++_queryVersion;
        _query = null;
        _next = null;
        HasMore = false;

        if (!TryBuildQuery(out var query, out string error))
        {
            Rows.Clear();
            IsLoading = false;
            StatusText = string.Empty;
            EmptyText = error;
            return;
        }

        IsLoading = true;
        try
        {
            var page = await Task.Run(() => _history.Query(query, null, PageSize));
            if (version != _queryVersion) return; // 그사이 조건이 바뀜

            Rows.Clear();
            _query = query;
            Append(page);
            EmptyText = Rows.Count == 0 ? "조건에 맞는 이벤트가 없습니다" : null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "이벤트 조회 실패");
            if (version != _queryVersion) return;
            Rows.Clear();
            StatusText = string.Empty;
            EmptyText = "이벤트를 읽지 못했습니다. 자세한 내용은 로그를 확인하세요.";
        }
        finally
        {
            if (version == _queryVersion) IsLoading = false;
        }
    }

    [RelayCommand(CanExecute = nameof(HasMore))]
    private async Task LoadMoreAsync()
    {
        if (_query is not { } query || _next is not { } next) return;

        int version = _queryVersion;
        IsLoading = true;
        try
        {
            var page = await Task.Run(() => _history.Query(query, next, PageSize));
            if (version == _queryVersion) Append(page);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "이벤트 이어서 조회 실패");
            if (version == _queryVersion) StatusText = "이어서 읽지 못했습니다. 다시 시도하세요.";
        }
        finally
        {
            if (version == _queryVersion) IsLoading = false;
        }
    }

    private void Append(EventPage page)
    {
        foreach (var e in page.Events) Rows.Add(ToRow(e));
        _next = page.Next;
        HasMore = page.Next != null;
        StatusText = Rows.Count == 0 ? string.Empty : HasMore ? $"최근 {Rows.Count:N0}건 표시 (더 있음)" : $"모두 {Rows.Count:N0}건";
    }

    private bool TryBuildQuery(out EventQuery query, out string error)
    {
        var today = Today;
        var (from, last) = Period switch
        {
            EventPeriod.Today => (today, today),
            EventPeriod.Week => (today.AddDays(-6), today),
            EventPeriod.Month => (today.AddDays(-29), today),
            _ => (FromDate?.Date ?? DateTime.MinValue, ToDate?.Date ?? DateTime.MinValue),
        };

        query = null!;
        error = string.Empty;
        if (IsCustomPeriod && (FromDate == null || ToDate == null)) error = "조회할 날짜를 입력하세요";
        else if (from > last) error = "시작 날짜가 끝 날짜보다 늦습니다";
        if (error.Length > 0) return false;

        query = new EventQuery(from, last.AddDays(1), SelectedZone?.Value, SelectedKind?.Value ?? EventKind.All);
        return true;
    }

    [RelayCommand]
    private void ShowTrend(EventRow? row)
    {
        if (row is not { CanShowTrend: true, Event: { ZoneId: int zoneId, Bay: int bay, Level: int level } e }) return;
        TrendRequested?.Invoke(this, new DetectorTrendRequestedEventArgs(zoneId, e.ZoneName ?? $"구역 {zoneId}", bay, level, e.Time));
    }

    // ------------------------------------------------------------------ 삭제

    private bool CanDeleteOld => DeleteBeforeDate != null;

    [RelayCommand(CanExecute = nameof(CanDeleteOld))]
    private async Task DeleteOldAsync()
    {
        if (DeleteBeforeDate?.Date is not DateTime before) return;

        try
        {
            if (before > Today)
            {
                await _dialog.ShowAlertAsync("이벤트 삭제", "오늘 이벤트는 삭제할 수 없습니다.\n오늘 또는 그 전 날짜를 고르세요.");
                return;
            }

            long count = await Task.Run(() => _history.CountBefore(before));
            if (count == 0)
            {
                await _dialog.ShowAlertAsync("이벤트 삭제", $"{before:yyyy-MM-dd} 전의 이벤트가 없습니다.");
                return;
            }

            if (!await _password.RequestAsync("이벤트 삭제 인증", "지난 이벤트를 삭제하려면 설정 비밀번호를 입력하세요.")) return;
            if (!await _dialog.ShowConfirmAsync(
                    "이벤트 삭제",
                    $"{before:yyyy-MM-dd} 전의 이벤트 {count:N0}건을 삭제합니다.\n경보 이력도 함께 지워지며 되돌릴 수 없습니다.",
                    confirmText: "삭제",
                    isDanger: true))
                return;

            int deleted = await Task.Run(() => _history.DeleteBefore(before));
            _logger.LogWarning("사용자가 {Before:yyyy-MM-dd} 전의 이벤트 {Count}건을 삭제했습니다", before, deleted);
            DeleteBeforeDate = null;
            await ActivateAsync();
            await _dialog.ShowAlertAsync("이벤트 삭제", $"이벤트 {deleted:N0}건을 삭제했습니다.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "이벤트 삭제 실패");
            await _dialog.ShowAlertAsync("이벤트 삭제", "이벤트를 삭제하지 못했습니다.\n자세한 내용은 로그를 확인하세요.");
        }
    }

    // ------------------------------------------------------------------ 표시

    /// <summary>저장된 문구 "[화재 발생] 1라인, 3연 1단, 원인 …"에서 종류와 내용을 나눕니다 (구역·위치는 따로 보여 주므로 뺌).</summary>
    public static EventRow ToRow(StoredEvent e)
    {
        string kind = e.Category;
        string content = e.Message;
        int close = content.IndexOf(']');
        if (content.StartsWith('[') && close > 1)
        {
            kind = content[1..close];
            content = content[(close + 1)..].TrimStart();
        }

        string location = e is { Bay: int bay, Level: int level } ? $"{bay}연 {level}단" : "";
        if (e.ZoneName != null) content = TrimLeading(content, e.ZoneName);
        if (location.Length > 0) content = TrimLeading(content, location);

        bool isDetectorEvent = e.Category is nameof(MonitoringEventCategory.Alarm) or nameof(MonitoringEventCategory.Warning);
        return new EventRow(
            e,
            e.Time.ToString("yyyy-MM-dd HH:mm:ss"),
            new StatusBadge(StatusOf(e), 0, kind),
            e.ZoneName ?? "-",
            location.Length > 0 ? location : "-",
            content,
            isDetectorEvent && e is { ZoneId: not null, Bay: not null, Level: not null });
    }

    private static string TrimLeading(string text, string part)
        => text == part ? "" : text.StartsWith(part + ", ", StringComparison.Ordinal) ? text[(part.Length + 2)..] : text;

    private static DetectorStatus StatusOf(StoredEvent e)
    {
        if (e.Category == EventRecord.OperatorCategory) return DetectorStatus.Unknown;
        if (e.Change == nameof(MonitoringEventChange.Cleared)) return DetectorStatus.Normal;
        return e.Category switch
        {
            nameof(MonitoringEventCategory.Alarm) => DetectorStatus.Alarm,
            nameof(MonitoringEventCategory.Warning) => DetectorStatus.Warning,
            nameof(MonitoringEventCategory.Fault) => DetectorStatus.Fault,
            _ => DetectorStatus.Offline,
        };
    }
}
