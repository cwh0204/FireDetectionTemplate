namespace FireDetectionTemplate.Services.Storage.Migrations;

/// <summary>
/// 설정·이벤트 DB(<c>app.duckdb</c>)의 스키마 변경 목록입니다.
/// </summary>
/// <remarks>
/// 새 테이블·컬럼은 기존 항목을 고치지 말고 다음 버전 번호로 추가합니다.
/// 스키마 변경은 <c>AGENTS.md</c> 7절에 따라 설계안을 먼저 확인받은 뒤 추가합니다.
/// </remarks>
public static class AppDbMigrations
{
    public static IReadOnlyList<DbMigration> All { get; } =
    [
        // 2단계(설정)에서 채널·구역·보드·임계치 테이블을 추가합니다.
    ];
}
