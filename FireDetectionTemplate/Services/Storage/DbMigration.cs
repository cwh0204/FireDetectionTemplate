namespace FireDetectionTemplate.Services.Storage;

/// <summary>
/// DB 스키마 변경 1단계입니다. <paramref name="Version"/>은 1부터 1씩 늘려 가며, 한 번 배포한 마이그레이션은 고치지 않고
/// 새 버전을 추가합니다.
/// </summary>
/// <param name="Version">스키마 버전 (1부터 연속)</param>
/// <param name="Description">변경 내용 (로그 기록용)</param>
/// <param name="Sql">실행할 SQL. 여러 문장은 세미콜론으로 구분</param>
public sealed record DbMigration(int Version, string Description, string Sql);
