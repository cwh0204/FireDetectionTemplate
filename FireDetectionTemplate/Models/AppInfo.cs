namespace FireDetectionTemplate.Models;

/// <summary>
/// 현장별로 바꾸는 프로그램 식별 정보입니다. 새 현장에 적용할 때 이 파일부터 수정합니다.
/// </summary>
public static class AppInfo
{
    /// <summary>기본 프로그램 이름. 현장에서는 설정 › 시스템 정보에서 바꿀 수 있습니다 (DisplaySettings).</summary>
    public const string ProductName = "화재 감지 관제 시스템";

    /// <summary>중복 실행 방지용 Mutex 이름 (현장·프로그램마다 고유해야 함)</summary>
    public const string SingleInstanceMutexName = @"Global\FireDetectionTemplate_SingleInstance";
}
