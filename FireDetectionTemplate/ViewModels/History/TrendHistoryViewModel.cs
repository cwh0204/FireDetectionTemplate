using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireDetectionTemplate.Models.History;
using FireDetectionTemplate.Services.Configuration;
using FireDetectionTemplate.Services.History;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.ViewModels.History;

/// <summary>추이 조회 기간</summary>
public enum TrendPeriod
{
    Hour,
    Day,
    Week,
    Month,
    Custom,

    /// <summary>이벤트의 "추이 보기"로 들어온 발생 전후 30분</summary>
    AroundEvent,
}

/// <summary>추이를 볼 구역</summary>
/// <param name="BayCount">연 수. 지운 구역이라 모르면 null (범위 검사 안 함)</param>
/// <param name="LevelCount">단 수. 지운 구역이라 모르면 null</param>
public sealed record TrendZone(int Id, string Name, int? BayCount, int? LevelCount)
{
    /// <summary>화면 읽기 도구가 항목 이름으로 읽는 값</summary>
    public override string ToString() => Name;
}

/// <summary>
/// 조회 화면의 "온도 추이" 탭입니다. 조건을 바꾸면 진행 중인 조회를 취소하고 다시 조회합니다.
/// </summary>
public sealed partial class TrendHistoryViewModel : ObservableObject
{
    public static readonly TimeSpan EventMargin = TimeSpan.FromMinutes(30);

    private readonly ITrendHistoryService _history;
    private readonly IMonitoringConfigService _config;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<TrendHistoryViewModel> _logger;

    private CancellationTokenSource? _running;
    private bool _suppressReload;

    public TrendHistoryViewModel(ITrendHistoryService history, IMonitoringConfigService config, TimeProvider timeProvider, ILogger<TrendHistoryViewModel> logger)
    {
        _history = history;
        _config = config;
        _timeProvider = timeProvider;
        _logger = logger;
        _fromDate = Now.Date;
        _toDate = Now.Date;
    }

    [ObservableProperty]
    private IReadOnlyList<TrendZone> _zones = [];

    [ObservableProperty]
    private TrendZone? _selectedZone;

    /// <summary>true면 감지기 하나, false면 구역 전체</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsZoneTarget))]
    private bool _isDetectorTarget;

    public bool IsZoneTarget
    {
        get => !IsDetectorTarget;
        set => IsDetectorTarget = !value;
    }

    [ObservableProperty]
    private string _bayText = "1";

    [ObservableProperty]
    private string _levelText = "0";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomPeriod))]
    private TrendPeriod _period = TrendPeriod.Day;

    [ObservableProperty]
    private DateTime? _fromDate;

    [ObservableProperty]
    private DateTime? _toDate;

    /// <summary>발생 전후로 볼 이벤트 시각 (있을 때만 기간에 "발생 전후"가 나옴)</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEventTime))]
    private DateTime? _eventTime;

    public bool HasEventTime => EventTime != null;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private TrendSeries? _series;

    [ObservableProperty]
    private double _warningTemperature;

    [ObservableProperty]
    private double _highTemperature;

    [ObservableProperty]
    private string _titleText = string.Empty;

    /// <summary>최고값과 묶음 단위</summary>
    [ObservableProperty]
    private string _summaryText = string.Empty;

    /// <summary>기록이 없거나 읽지 못한 달 안내 (없으면 null)</summary>
    [ObservableProperty]
    private string? _noticeText;

    /// <summary>그래프 대신 보여 줄 안내 (없으면 null)</summary>
    [ObservableProperty]
    private string? _emptyText;

    /// <summary>정밀 기록 점이 있는지 (범례 표시)</summary>
    [ObservableProperty]
    private bool _hasSamples;

    /// <summary>평균 선이 있는지 (구역 전체일 때, 범례 표시)</summary>
    [ObservableProperty]
    private bool _hasAverage;

    public bool IsCustomPeriod => Period == TrendPeriod.Custom;

    private DateTime Now => _timeProvider.GetLocalNow().DateTime;

    partial void OnSelectedZoneChanged(TrendZone? value) => ReloadOnChange(value != null);

    partial void OnIsDetectorTargetChanged(bool value) => ReloadOnChange(true);

    partial void OnPeriodChanged(TrendPeriod value) => ReloadOnChange(true);

    partial void OnFromDateChanged(DateTime? value) => ReloadOnChange(IsCustomPeriod);

    partial void OnToDateChanged(DateTime? value) => ReloadOnChange(IsCustomPeriod);

    private void ReloadOnChange(bool relevant)
    {
        if (relevant && !_suppressReload) _ = ReloadAsync();
    }

    /// <summary>탭을 열 때 부릅니다: 구역 목록을 설정에 맞추고 다시 조회합니다.</summary>
    public Task ActivateAsync()
    {
        Batch(() => RefreshZones(null));
        return ReloadAsync();
    }

    /// <summary>감지기 하나의 추이를 엽니다.</summary>
    /// <param name="around">이 시각(현지) 전후 30분. null이면 지금 고른 기간을 그대로 씀</param>
    public Task ShowDetectorAsync(int zoneId, string zoneName, int bay, int level, DateTime? around)
    {
        Batch(() =>
        {
            RefreshZones(new TrendZone(zoneId, zoneName, null, null));
            IsDetectorTarget = true;
            BayText = bay.ToString(CultureInfo.InvariantCulture);
            LevelText = level.ToString(CultureInfo.InvariantCulture);
            if (around != null)
            {
                EventTime = around;
                Period = TrendPeriod.AroundEvent;
            }
            else if (Period == TrendPeriod.AroundEvent)
            {
                Period = TrendPeriod.Day; // 다른 감지기의 발생 시각은 의미가 없음
                EventTime = null;
            }
        });
        return ReloadAsync();
    }

    /// <summary>여러 조건을 한 번에 바꿀 때 조회를 한 번만 하게 합니다.</summary>
    private void Batch(Action change)
    {
        _suppressReload = true;
        try
        {
            change();
        }
        finally
        {
            _suppressReload = false;
        }
    }

    /// <param name="select">고를 구역 (설정에 없으면 지운 구역으로 목록에 더함). null이면 지금 선택 유지</param>
    private void RefreshZones(TrendZone? select)
    {
        var zones = _config.Current.Zones.Select(z => new TrendZone(z.Id, z.Name, z.BayCount, z.LevelCount)).ToList();
        var wanted = select ?? SelectedZone;
        if (select != null && zones.All(z => z.Id != select.Id))
        {
            zones.Add(select with { Name = $"{select.Name} (지운 구역)" });
        }
        else if (select == null && wanted is { BayCount: null } && zones.All(z => z.Id != wanted.Id))
        {
            zones.Add(wanted); // 보고 있던 지운 구역
        }

        Zones = zones;
        SelectedZone = zones.FirstOrDefault(z => z.Id == wanted?.Id) ?? zones.FirstOrDefault();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    public async Task ReloadAsync()
    {
        _running?.Cancel();
        _running = null;

        if (!TryBuildQuery(out var query, out string error))
        {
            ShowNothing(error);
            return;
        }

        var cancellation = new CancellationTokenSource();
        _running = cancellation;
        IsLoading = true;
        try
        {
            var series = await Task.Run(() => _history.Query(query, cancellation.Token), cancellation.Token);
            if (_running == cancellation) Show(series);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // 조건이 바뀌어 새 조회가 시작됨
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "온도 추이 조회 실패");
            if (_running == cancellation) ShowNothing("온도 추이를 읽지 못했습니다. 자세한 내용은 로그를 확인하세요.");
        }
        finally
        {
            if (_running == cancellation)
            {
                _running = null;
                IsLoading = false;
            }
            cancellation.Dispose();
        }
    }

    private bool TryBuildQuery(out TrendQuery query, out string error)
    {
        query = null!;
        error = string.Empty;

        if (SelectedZone is not { } zone)
        {
            error = "감시 구역이 없습니다. 설정 화면에서 구역을 추가하세요.";
            return false;
        }

        int? bay = null, level = null;
        if (IsDetectorTarget)
        {
            if (!int.TryParse(BayText, NumberStyles.None, CultureInfo.InvariantCulture, out int b) || b < 1 || b > (zone.BayCount ?? int.MaxValue))
                error = zone.BayCount is int bays ? $"연은 1~{bays} 사이로 입력하세요" : "연은 1 이상으로 입력하세요";
            else if (!int.TryParse(LevelText, NumberStyles.None, CultureInfo.InvariantCulture, out int l) || l >= (zone.LevelCount ?? int.MaxValue))
                error = zone.LevelCount is int levels ? $"단은 0~{levels - 1} 사이로 입력하세요" : "단은 0 이상으로 입력하세요";
            else
                (bay, level) = (b, l);
            if (error.Length > 0) return false;
        }

        var now = Now;
        DateTime from, to = now;
        switch (Period)
        {
            case TrendPeriod.Hour:
                from = now.AddHours(-1);
                break;
            case TrendPeriod.Week:
                from = now.AddDays(-7);
                break;
            case TrendPeriod.Month:
                from = now.AddDays(-30);
                break;
            case TrendPeriod.AroundEvent when EventTime is DateTime at:
                from = at - EventMargin;
                to = at + EventMargin;
                break;
            case TrendPeriod.Custom:
                if (FromDate == null || ToDate == null) error = "조회할 날짜를 입력하세요";
                else if (FromDate.Value.Date > ToDate.Value.Date) error = "시작 날짜가 끝 날짜보다 늦습니다";
                if (error.Length > 0) return false;
                from = FromDate!.Value.Date;
                to = ToDate!.Value.Date.AddDays(1);
                break;
            default:
                from = now.AddDays(-1);
                break;
        }

        query = new TrendQuery(zone.Id, bay, level, from, to);
        return true;
    }

    private void Show(TrendSeries series)
    {
        var thresholds = _config.Current.Thresholds;
        WarningTemperature = thresholds.WarningTemperature;
        HighTemperature = thresholds.HighTemperature;

        var query = series.Query;
        string zone = SelectedZone?.Name ?? "";
        TitleText = query.IsDetector ? $"{zone} · {query.Bay}연 {query.Level}단" : $"{zone} · 구역 전체";
        HasSamples = series.Samples.Count > 0;
        HasAverage = series.Points.Any(p => p.Average != null);
        SummaryText = BuildSummary(series);
        NoticeText = BuildNotice(series);
        EmptyText = series.Samples.Count > 0 || series.Points.Any(p => p.Max != null || p.Average != null)
            ? null
            : "이 기간에 저장된 온도 기록이 없습니다";
        Series = EmptyText == null ? series : null;
    }

    private void ShowNothing(string message)
    {
        IsLoading = false;
        Series = null;
        TitleText = string.Empty;
        SummaryText = string.Empty;
        NoticeText = null;
        HasSamples = false;
        HasAverage = false;
        EmptyText = message;
    }

    public static string BuildSummary(TrendSeries series)
    {
        DateTime time = default;
        double? highest = null;
        bool exact = false;
        foreach (var p in series.Points)
        {
            if (p.Max is double m && (highest == null || m > highest)) (highest, time) = (m, p.Time);
        }
        foreach (var s in series.Samples)
        {
            // 같은 값이면 정확한 시각을 아는 정밀 기록을 쓴다
            if (highest == null || s.Temperature > highest || (!exact && s.Temperature >= highest)) (highest, time, exact) = (s.Temperature, s.Time, true);
        }

        string unit = $"{BucketText(series.Bucket)}마다 최고 온도";
        return highest is double h
            ? $"기간 중 최고 {h:0.0}℃ ({time.ToString(exact ? "MM-dd HH:mm:ss" : "MM-dd HH:mm")})  ·  {unit}"
            : unit;
    }

    public static string BucketText(TimeSpan bucket)
        => bucket.TotalMinutes < 60 ? $"{bucket.TotalMinutes:0}분" : bucket.TotalHours < 24 ? $"{bucket.TotalHours:0}시간" : $"{bucket.TotalDays:0}일";

    private static string? BuildNotice(TrendSeries series)
    {
        var parts = new List<string>();
        if (series.MissingMonths.Count > 0) parts.Add($"{MonthsText(series.MissingMonths)} 기록 파일이 없습니다");
        if (series.UnreadableMonths.Count > 0) parts.Add($"{MonthsText(series.UnreadableMonths)} 기록 파일을 읽지 못했습니다");
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    private static string MonthsText(IReadOnlyList<string> months)
        => months.Count <= 3 ? string.Join(", ", months) : $"{months[0]} ~ {months[^1]} 중 {months.Count}개월";
}
