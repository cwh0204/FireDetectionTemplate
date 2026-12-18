using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireDetectionTemplate.Models;
using FireDetectionTemplate.Services.Dialogs;
using FireDetectionTemplate.Services.Navigation;

namespace FireDetectionTemplate.ViewModels;

/// <summary>
/// 메인 셸(MainWindow)의 ViewModel입니다. 상단 헤더(화면 전환, 시계, 종료)를 담당합니다.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly IDialogService _dialogService;
    private readonly TimeProvider _timeProvider;
    private readonly ITimer _clockTimer;
    private bool _isClosePromptOpen;

    public INavigationService Navigation { get; }

    public string ProductName => AppInfo.ProductName;

    [ObservableProperty]
    private AppPage _selectedPage;

    [ObservableProperty]
    private string _currentTimeText = string.Empty;

    [ObservableProperty]
    private string _currentDateText = string.Empty;

    /// <summary>창을 닫아도 되는지 여부. 사용자가 종료를 확인했거나 Windows가 종료 중일 때 true입니다.</summary>
    public bool CanClose { get; private set; }

    /// <summary>종료가 확인되어 View에 창 닫기를 요청합니다.</summary>
    public event EventHandler? CloseRequested;

    public MainViewModel(INavigationService navigation, IDialogService dialogService, TimeProvider timeProvider)
    {
        Navigation = navigation;
        _dialogService = dialogService;
        _timeProvider = timeProvider;

        UpdateClock();
        _clockTimer = _timeProvider.CreateTimer(_ => UpdateClock(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));

        NavigateToPage(SelectedPage);
    }

    partial void OnSelectedPageChanged(AppPage value) => NavigateToPage(value);

    private void NavigateToPage(AppPage page)
    {
        switch (page)
        {
            case AppPage.Overview:
                Navigation.NavigateTo<OverviewViewModel>();
                break;
            case AppPage.History:
                Navigation.NavigateTo<HistoryViewModel>();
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
        CurrentDateText = now.ToString("yyyy-MM-dd (ddd)");
    }

    public void Dispose() => _clockTimer.Dispose();
}
