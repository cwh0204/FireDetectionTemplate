using CommunityToolkit.Mvvm.ComponentModel;

namespace FireDetectionTemplate.ViewModels.Settings;

/// <summary>
/// 구역의 CRP 보드 칸 하나입니다 (n번째 보드와 그 보드가 맡는 연 범위).
/// </summary>
public sealed partial class BoardSlotViewModel : ObservableObject
{
    [ObservableProperty]
    private string _label = string.Empty;

    [ObservableProperty]
    private string _boardId;

    public BoardSlotViewModel(string boardId)
    {
        _boardId = boardId;
    }
}
