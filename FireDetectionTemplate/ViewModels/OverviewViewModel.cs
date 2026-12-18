using CommunityToolkit.Mvvm.ComponentModel;

namespace FireDetectionTemplate.ViewModels;

/// <summary>
/// 전체 상태판 화면입니다. 감시 상태를 계속 유지해야 하므로 Singleton으로 등록합니다.
/// </summary>
/// <remarks>6단계(감시 화면)에서 구역 격자와 상태 요약을 구현합니다.</remarks>
public sealed partial class OverviewViewModel : ObservableObject
{
}
