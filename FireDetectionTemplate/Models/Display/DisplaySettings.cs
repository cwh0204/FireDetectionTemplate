namespace FireDetectionTemplate.Models.Display;

/// <summary>
/// 상단 바에 보이는 시스템 이름과 로고 표시 방법입니다. 로고 그림 자체는 <c>Data\logo.png</c> 파일로 둡니다.
/// </summary>
/// <param name="SystemName">창 제목·상단 바 이름</param>
/// <param name="LogoOnWhite">로고 뒤에 흰 바탕을 깔지 (짙은 상단 바에서 어두운 로고가 보이도록)</param>
public sealed record DisplaySettings(string SystemName, bool LogoOnWhite)
{
    /// <summary>상단 바에 한 줄로 들어가는 길이</summary>
    public const int MaxSystemNameLength = 20;

    public static DisplaySettings Default { get; } = new(AppInfo.ProductName, LogoOnWhite: false);
}
