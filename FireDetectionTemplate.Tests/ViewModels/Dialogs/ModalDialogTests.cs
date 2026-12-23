using CommunityToolkit.Mvvm.ComponentModel;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Models.Reception;
using FireDetectionTemplate.Services.Dialogs;
using FireDetectionTemplate.Services.Navigation;
using FireDetectionTemplate.ViewModels.Dialogs;

namespace FireDetectionTemplate.Tests.ViewModels.Dialogs;

public class ModalDialogTests
{
    private readonly NavigationService _navigation = new(new Services());

    private static DetectorChoice Choice(int bay, DetectorStatus status = DetectorStatus.Fault)
        => new(new DetectorLocation(1, bay, 0), status, $"{bay}연 0단", "감지기 고장", "001");

    private T Modal<T>() where T : ObservableObject => Assert.IsType<T>(_navigation.CurrentModalViewModel);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task 확인_창은_누른_버튼을_돌려주고_닫힌다(bool confirm)
    {
        var task = new DialogService(_navigation).ShowConfirmAsync("제목", "내용");
        var modal = Modal<ConfirmDialogViewModel>();

        (confirm ? modal.ConfirmCommand : modal.CancelCommand).Execute(null);

        Assert.Equal(confirm, await task);
        Assert.Null(_navigation.CurrentModalViewModel);
    }

    [Fact]
    public async Task 다른_창이_겹쳐_뜨면_먼저_뜬_창은_취소로_끝나고_새_창은_남는다()
    {
        var dialogs = new DialogService(_navigation);
        var first = dialogs.ShowConfirmAsync("감지기 리셋", "내용");
        var firstModal = Modal<ConfirmDialogViewModel>();

        var second = dialogs.ShowConfirmAsync("프로그램 종료", "내용");

        Assert.True(first.IsCompleted);
        Assert.False(await first);
        firstModal.ConfirmCommand.Execute(null); // 이미 사라진 창의 버튼은 새 창을 닫지 않는다
        Assert.False(second.IsCompleted);
        Modal<ConfirmDialogViewModel>().ConfirmCommand.Execute(null);
        Assert.True(await second);
    }

    [Fact]
    public async Task 화면이_바뀌어_창이_사라지면_취소로_끝난다()
    {
        var task = new DetectorPickerService(_navigation).PickForResetAsync("1라인", [Choice(1)]);

        _navigation.CloseModal();

        Assert.True(task.IsCompletedSuccessfully);
        Assert.Empty(await task);
    }

    [Fact]
    public async Task 감지기_고르기는_아무것도_고르지_않은_채로_시작한다()
    {
        var task = new DetectorPickerService(_navigation).PickForResetAsync("1라인", [Choice(1, DetectorStatus.Alarm), Choice(2), Choice(3)]);
        var picker = Modal<DetectorPickerViewModel>();

        Assert.Equal(0, picker.SelectedCount);
        Assert.False(picker.ConfirmCommand.CanExecute(null));

        picker.Rows[2].IsSelected = true;
        picker.Rows[0].IsSelected = true;
        Assert.Equal(("2개 리셋", "3개 중 2개 선택", "전체 선택"), (picker.ConfirmText, picker.CountText, picker.SelectAllText));
        picker.ConfirmCommand.Execute(null);

        Assert.Equal([1, 3], (await task).Select(c => c.Location.Bay));
    }

    [Fact]
    public async Task 전체_선택은_모두_고르면_전체_해제가_된다()
    {
        var task = new DetectorPickerService(_navigation).PickForResetAsync("1라인", [Choice(1), Choice(2)]);
        var picker = Modal<DetectorPickerViewModel>();
        picker.Rows[0].IsSelected = true;

        picker.ToggleAllCommand.Execute(null);
        Assert.Equal((2, "전체 해제"), (picker.SelectedCount, picker.SelectAllText));
        Assert.True(picker.ConfirmCommand.CanExecute(null));

        picker.ToggleAllCommand.Execute(null);
        Assert.Equal(0, picker.SelectedCount);
        Assert.False(picker.ConfirmCommand.CanExecute(null));

        picker.CancelCommand.Execute(null);
        Assert.Empty(await task);
    }

    private sealed class Services : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}