using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireDetectionTemplate.Models;
using FireDetectionTemplate.Services.Dialogs;
using FireDetectionTemplate.Services.Navigation;
using FireDetectionTemplate.ViewModels.Alarms;
using FireDetectionTemplate.ViewModels.Display;
using FireDetectionTemplate.ViewModels.Monitoring;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.ViewModels;

/// <summary>
/// 메인 셸(MainWindow)의 ViewModel입니다. 상단 헤더(화면 전환, 구역 상태 요약, 시계, 종료)를 담당합니다.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private static readonly CultureInfo s_korean = CultureInfo.GetCultureInfo("ko-KR");

    private readonly IDialogService _dialogService;
    private readonly IPasswordPromptService _passwordPrompt;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MainViewModel> _logger;
    private readonly OverviewViewModel _overview;
    private readonly HistoryViewModel _history;
    private readonly ITimer _clockTimer;
    private bool _isClosePromptOpen;
    private bool _isNavigating;
    private AppPage _selectedPage = AppPage.Overview;

    public INavigationService Navigation { get; }

    /// <summary>구역 목록과 전체 현황 (조회·설정 화면에서도 상단에 전체 상태 수를 표시)</summary>
    public MonitoringBoardViewModel Board { get; }

    /// <summary>화재 경보 팝업·상단 알림 (모든 화면 위)</summary>
    public AlarmPanelViewModel Alarms { get; }

    /// <summary>상단 바 로고·시스템 이름 (창 제목에도 씀)</summary>
    public BrandViewModel Brand { get; }

    [ObservableProperty]
    private string _currentTimeText = string.Empty;

    [ObservableProperty]
    private string _currentDateText = string.Empty;

    /// <summary>창을 닫아도 되는지 여부. 사용자가 종료를 확인했거나 Windows가 종료 중일 때 true입니다.</summary>
    public bool CanClose { get; private set; }

    /// <summary>종료가 확인되어 View에 창 닫기를 요청합니다.</summary>
    public event EventHandler? CloseRequested;

    public MainViewModel(
        INavigationService navigation,
        MonitoringBoardViewModel board,
        OverviewViewModel overview,
        HistoryViewModel history,
        AlarmPanelViewModel alarms,
        BrandViewModel brand,
        IDialogService dialogService,
        IPasswordPromptService passwordPrompt,
        TimeProvider timeProvider,
        ILogger<MainViewModel> logger)
    {
        Navigation = navigation;
        Board = board;
        _overview = overview;
        overview.TrendRequested += OnDetectorTrendRequested;
        _history = history;
        Alarms = alarms;
        Brand = brand;
        alarms.ZoneRequested += OnAlarmZoneRequested;
        _dialogService = dialogService;
        _passwordPrompt = passwordPrompt;
        _timeProvider = timeProvider;
        _logger = logger;

        UpdateClock();
        _clockTimer = _timeProvider.CreateTimer(_ => UpdateClock(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));

        NavigateToPage(_selectedPage);
    }

    /// <summary>
    /// 현재 화면. 헤더 탭(RadioButton)과 양방향 바인딩됩니다.
    /// </summary>
    /// <remarks>
    /// 탭을 누르면 바로 바뀌지 않고 <see cref="RequestNavigateAsync"/>에서 확인(저장 안 한 변경, 설정 비밀번호)을 거친 뒤 바뀝니다.
    /// 취소되면 PropertyChanged로 탭 선택을 원래 화면으로 되돌립니다.
    /// </remarks>
    public AppPage SelectedPage
    {
        get => _selectedPage;
        set
        {
            if (value != _selectedPage)
            {
                _ = RequestNavigateAsync(value);
            }
        }
    }

    /// <summary>조회·설정 화면 상단의 전체 상태 표시: 상태판으로 갑니다.</summary>
    [RelayCommand]
    private void ShowOverview() => SelectedPage = AppPage.Overview;

    /// <summary>경보 목록의 구역 보기: 상태판으로 가서 그 칸을 선택합니다.</summary>
    private async void OnAlarmZoneRequested(object? sender, ZoneRequestedEventArgs e)
    {
        try
        {
            if (_selectedPage == AppPage.Overview || await RequestNavigateAsync(AppPage.Overview))
            {
                _overview.ShowCell(e.ZoneId, e.Location);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "경보 구역 보기 실패 (구역 {ZoneId})", e.ZoneId);
        }
    }

    /// <summary>구역 상세의 "온도 추이 보기": 조회 화면으로 가서 그 감지기의 추이를 엽니다.</summary>
    private async void OnDetectorTrendRequested(object? sender, ZoneRequestedEventArgs e)
    {
        try
        {
            if (e.Location is { } location && await RequestNavigateAsync(AppPage.History))
            {
                string zoneName = Board.Find(e.ZoneId)?.Name ?? $"구역 {e.ZoneId}";
                _history.ShowDetectorTrend(e.ZoneId, zoneName, location.Bay, location.Level, around: null);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "온도 추이 열기 실패 (구역 {ZoneId})", e.ZoneId);
        }
    }

    /// <returns>화면을 바꿨으면 true (확인 창에서 취소하면 false)</returns>
    private async Task<bool> RequestNavigateAsync(AppPage target)
    {
        if (_isNavigating)
        {
            OnPropertyChanged(nameof(SelectedPage));
            return false;
        }

        _isNavigating = true;
        try
        {
            if (Navigation.CurrentViewModel is INavigationGuard guard && !await guard.CanLeaveAsync())
                return false;

            if (target == AppPage.Settings && !await _passwordPrompt.RequestSettingsAccessAsync())
                return false;

            _selectedPage = target;
            NavigateToPage(target);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Page} 화면으로 전환하지 못했습니다", target);
            return false;
        }
        finally
        {
            _isNavigating = false;
            OnPropertyChanged(nameof(SelectedPage));
        }
    }

    private void NavigateToPage(AppPage page)
    {
        switch (page)
        {
            case AppPage.Overview:
                Navigation.NavigateTo<OverviewViewModel>();
                break;
            case AppPage.History:
                Navigation.NavigateTo<HistoryViewModel>();
                _history.Activate(); // 들어올 때마다 새로 조회
                break;
            case AppPage.Settings:
                Navigation.NavigateTo<SettingsViewModel>();
                break;
        }
    }

    /// <summary>
    /// 종료 확인 후 창 닫기를 요청합니다. 관제 프로그램이 실수로 꺼지지 않도록 항상 확인을 받습니다.
    /// </summary>
    [RelayCommand]
    private async Task RequestCloseAsync()
    {
        if (_isClosePromptOpen) return;
        _isClosePromptOpen = true;

        try
        {
            bool confirmed = await _dialogService.ShowConfirmAsync(
                "프로그램 종료",
                "종료하면 화재 감시가 중단됩니다.\n종료하시겠습니까?",
                confirmText: "종료",
                cancelText: "취소",
                isDanger: true);

            if (!confirmed) return;

            AllowClose();
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            _isClosePromptOpen = false;
        }
    }

    /// <summary>
    /// 확인 없이 닫을 수 있게 합니다. Windows 종료·로그오프처럼 확인 창을 띄울 수 없을 때 사용합니다.
    /// </summary>
    public void AllowClose() => CanClose = true;

    private void UpdateClock()
    {
        var now = _timeProvider.GetLocalNow();
        CurrentTimeText = now.ToString("HH:mm:ss");
        CurrentDateText = now.ToString("M월 d일 dddd", s_korean);
    }

    public void Dispose() => _clockTimer.Dispose();
}
