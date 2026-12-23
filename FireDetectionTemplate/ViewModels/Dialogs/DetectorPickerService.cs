using FireDetectionTemplate.Services.Dialogs;
using FireDetectionTemplate.Services.Navigation;

namespace FireDetectionTemplate.ViewModels.Dialogs;

/// <summary>모달 층에 <see cref="DetectorPickerViewModel"/>을 띄웁니다.</summary>
public sealed class DetectorPickerService(INavigationService navigation) : IDetectorPickerService
{
    public Task<IReadOnlyList<DetectorChoice>> PickForResetAsync(string zoneName, IReadOnlyList<DetectorChoice> choices)
        => navigation.ShowModalAsync<IReadOnlyList<DetectorChoice>>(
            close => new DetectorPickerViewModel(zoneName, choices, close),
            dismissed: []);
}