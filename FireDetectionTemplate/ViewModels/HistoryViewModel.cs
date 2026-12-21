using CommunityToolkit.Mvvm.ComponentModel;
using FireDetectionTemplate.ViewModels.History;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.ViewModels;

/// <summary>조회 화면의 탭</summary>
public enum HistoryTab
{
    Events,
    Trend,
}

/// <summary>
/// 이벤트·온도 추이 조회 화면입니다. 다른 화면에 갔다 와도 조건이 남도록 Singleton으로 등록합니다.
/// </summary>
/// <remarks>화면에 들어올 때마다 <see cref="Activate"/>로 다시 조회합니다.</remarks>
public sealed partial class HistoryViewModel : ObservableObject
{
    private readonly ILogger<HistoryViewModel> _logger;
    private bool _suppressActivate;

    public HistoryViewModel(EventHistoryViewModel events, TrendHistoryViewModel trend, ILogger<HistoryViewModel> logger)
    {
        Events = events;
        Trend = trend;
        _logger = logger;
        events.TrendRequested += (_, e) => ShowDetectorTrend(e.ZoneId, e.ZoneName, e.Bay, e.Level, e.Around);
    }

    public EventHistoryViewModel Events { get; }

    public TrendHistoryViewModel Trend { get; }

    [ObservableProperty]
    private HistoryTab _selectedTab = HistoryTab.Events;

    partial void OnSelectedTabChanged(HistoryTab value)
    {
        if (!_suppressActivate) Activate();
    }

    /// <summary>지금 탭을 다시 조회합니다.</summary>
    public void Activate()
        => Run(SelectedTab == HistoryTab.Events ? Events.ActivateAsync() : Trend.ActivateAsync());

    /// <summary>감지기 하나의 추이를 엽니다 (이벤트의 "추이 보기", 구역 상세의 "온도 추이").</summary>
    /// <param name="around">이 시각(현지) 전후를 봄. null이면 지금 고른 기간</param>
    public void ShowDetectorTrend(int zoneId, string zoneName, int bay, int level, DateTime? around)
    {
        _suppressActivate = true;
        SelectedTab = HistoryTab.Trend;
        _suppressActivate = false;
        Run(Trend.ShowDetectorAsync(zoneId, zoneName, bay, level, around));
    }

    private async void Run(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "조회 화면 갱신 실패");
        }
    }
}
