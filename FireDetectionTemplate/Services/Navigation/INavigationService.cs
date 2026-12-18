using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace FireDetectionTemplate.Services.Navigation;

/// <summary>
/// 한 창 안에서 화면 전환과 모달 오버레이를 담당합니다.
/// </summary>
/// <remarks>
/// 화재 경보 팝업은 모달보다 위의 별도 층에 뜨므로 이 서비스의 모달을 쓰지 않습니다 (<c>Docs/설계.md</c> 6절).
/// </remarks>
public interface INavigationService : INotifyPropertyChanged
{
    ObservableObject? CurrentViewModel { get; }
    ObservableObject? CurrentModalViewModel { get; }

    void NavigateTo<TViewModel>() where TViewModel : ObservableObject;
    void OpenModal<TViewModel>() where TViewModel : ObservableObject;
    void OpenModal(ObservableObject viewModel);
    void CloseModal();
}
