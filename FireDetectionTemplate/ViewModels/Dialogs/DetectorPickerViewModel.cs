using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FireDetectionTemplate.Models.Monitoring;
using FireDetectionTemplate.Services.Dialogs;

namespace FireDetectionTemplate.ViewModels.Dialogs;

/// <summary>감지기 목록 한 줄</summary>
public sealed partial class DetectorPickRow(DetectorChoice choice, Action onSelectionChanged) : ObservableObject
{
    public DetectorChoice Choice { get; } = choice;

    /// <summary>상태 색 스타일이 바인딩</summary>
    public DetectorStatus Status => Choice.Status;

    [ObservableProperty]
    private bool _isSelected;

    partial void OnIsSelectedChanged(bool value) => onSelectionChanged();
}

/// <summary>
/// 리셋할 감지기를 여러 개 고르는 창입니다. 진짜 화재가 섞여 있을 수 있어 처음에는 아무것도 고르지 않습니다.
/// </summary>
public sealed partial class DetectorPickerViewModel : ObservableObject
{
    private readonly Action<IReadOnlyList<DetectorChoice>> _onClose;
    private bool _isUpdatingAll;

    public DetectorPickerViewModel(string zoneName, IReadOnlyList<DetectorChoice> choices, Action<IReadOnlyList<DetectorChoice>> onClose)
    {
        _onClose = onClose;
        Title = $"{zoneName} 감지기 리셋";
        Rows = [.. choices.Select(c => new DetectorPickRow(c, OnSelectionChanged))];
    }

    public string Title { get; }

    public IReadOnlyList<DetectorPickRow> Rows { get; }

    public int SelectedCount => Rows.Count(r => r.IsSelected);

    public string SelectAllText => SelectedCount == Rows.Count ? "전체 해제" : "전체 선택";

    public string CountText => $"{Rows.Count:N0}개 중 {SelectedCount:N0}개 선택";

    public string ConfirmText => SelectedCount == 0 ? "리셋" : $"{SelectedCount:N0}개 리셋";

    private void OnSelectionChanged()
    {
        if (_isUpdatingAll) return;

        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectAllText));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(ConfirmText));
        ConfirmCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void ToggleAll()
    {
        bool select = SelectedCount < Rows.Count;
        _isUpdatingAll = true;
        foreach (var row in Rows) row.IsSelected = select;
        _isUpdatingAll = false;
        OnSelectionChanged();
    }

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm() => _onClose([.. Rows.Where(r => r.IsSelected).Select(r => r.Choice)]);

    private bool CanConfirm() => SelectedCount > 0;

    [RelayCommand]
    private void Cancel() => _onClose([]);
}