namespace FireDetectionTemplate.Services.Navigation;

/// <summary>
/// 화면을 떠나기 전에 확인이 필요한 ViewModel이 구현합니다 (예: 저장하지 않은 변경 사항).
/// </summary>
public interface INavigationGuard
{
    /// <summary>떠나도 되면 true. false면 화면 전환을 취소합니다.</summary>
    Task<bool> CanLeaveAsync();
}
