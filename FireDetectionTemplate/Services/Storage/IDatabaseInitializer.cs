namespace FireDetectionTemplate.Services.Storage;

/// <summary>
/// 프로그램 시작 시 DB 스키마를 최신 버전으로 맞춥니다.
/// </summary>
public interface IDatabaseInitializer
{
    /// <summary>
    /// 적용되지 않은 마이그레이션을 버전 순서대로 실행하고, 적용 후 스키마 버전을 반환합니다.
    /// </summary>
    int Initialize();
}
