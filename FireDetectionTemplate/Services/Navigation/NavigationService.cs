using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;

namespace FireDetectionTemplate.Services.Navigation;

/// <summary>
/// DI 컨테이너에서 ViewModel을 받아 화면·모달을 전환합니다.
/// </summary>
/// <remarks>
/// 상태를 계속 유지해야 하는 화면(상태판 등)의 ViewModel은 Singleton으로, 들어갈 때마다 새로 읽는 화면은 Transient로 등록합니다.
/// </remarks>
public sealed partial class NavigationService : ObservableObject, INavigationService
{
    private readonly IServiceProvider _serviceProvider;

    [ObservableProperty]
    private ObservableObject? _currentViewModel;

    [ObservableProperty]
    private ObservableObject? _currentModalViewModel;

    public NavigationService(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider;
    }

    public void NavigateTo<TViewModel>() where TViewModel : ObservableObject
    {
        CurrentModalViewModel = null;
        CurrentViewModel = _serviceProvider.GetRequiredService<TViewModel>();
    }

    public void OpenModal<TViewModel>() where TViewModel : ObservableObject
    {
        CurrentModalViewModel = _serviceProvider.GetRequiredService<TViewModel>();
    }

    public void OpenModal(ObservableObject viewModel)
    {
        CurrentModalViewModel = viewModel;
    }

    public void CloseModal()
    {
        CurrentModalViewModel = null;
    }
}
