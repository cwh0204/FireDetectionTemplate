using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using FireDetectionTemplate.Services.Navigation;

namespace FireDetectionTemplate.ViewModels.Dialogs;

/// <summary>모달 창을 띄우고 답을 기다립니다.</summary>
internal static class ModalNavigationExtensions
{
    /// <param name="create">닫기 동작을 받아 창 ViewModel을 만듦</param>
    /// <param name="dismissed">
    /// 답하기 전에 다른 창이 뜨거나 화면이 바뀌어 창이 사라졌을 때의 답.
    /// 답을 주지 않으면 기다리던 명령이 끝나지 않아 그 버튼을 다시 누를 수 없게 된다.
    /// </param>
    public static Task<T> ShowModalAsync<T>(this INavigationService navigation, Func<Action<T>, ObservableObject> create, T dismissed)
    {
        var tcs = new TaskCompletionSource<T>();
        ObservableObject? modal = null;
        modal = create(Close);
        navigation.OpenModal(modal);
        navigation.PropertyChanged += OnNavigationChanged;
        return tcs.Task;

        void Close(T result)
        {
            navigation.PropertyChanged -= OnNavigationChanged;
            if (ReferenceEquals(navigation.CurrentModalViewModel, modal)) navigation.CloseModal();
            tcs.TrySetResult(result);
        }

        void OnNavigationChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(INavigationService.CurrentModalViewModel) || ReferenceEquals(navigation.CurrentModalViewModel, modal)) return;
            navigation.PropertyChanged -= OnNavigationChanged;
            tcs.TrySetResult(dismissed);
        }
    }
}