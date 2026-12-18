using Dapper;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Services.Storage;

/// <summary>
/// <c>schema_version</c> 테이블에 적용된 버전을 기록하며 마이그레이션을 실행합니다.
/// 마이그레이션 하나는 트랜잭션 하나로 실행되어, 실패하면 그 버전의 변경은 모두 되돌려집니다.
/// </summary>
public sealed class DatabaseInitializer : IDatabaseInitializer
{
    private readonly IDbConnectionFactory _connectionFactory;
    private readonly IReadOnlyList<DbMigration> _migrations;
    private readonly ILogger<DatabaseInitializer> _logger;
    private readonly TimeProvider _timeProvider;

    public DatabaseInitializer(
        IDbConnectionFactory connectionFactory,
        IReadOnlyList<DbMigration> migrations,
        ILogger<DatabaseInitializer> logger,
        TimeProvider timeProvider)
    {
        ValidateMigrations(migrations);

        _connectionFactory = connectionFactory;
        _migrations = migrations;
        _logger = logger;
        _timeProvider = timeProvider;
    }

    public int Initialize()
    {
        using var connection = _connectionFactory.OpenConnection();

        connection.Execute("""
            CREATE TABLE IF NOT EXISTS schema_version (
                version     INTEGER PRIMARY KEY,
                description VARCHAR NOT NULL,
                applied_at  TIMESTAMP NOT NULL
            );
            """);

        int currentVersion = connection.ExecuteScalar<int?>("SELECT MAX(version) FROM schema_version") ?? 0;

        int latestKnownVersion = _migrations.Count == 0 ? 0 : _migrations[^1].Version;
        if (currentVersion > latestKnownVersion)
        {
            // 더 새로운 버전의 프로그램이 만든 DB를 예전 프로그램으로 여는 경우. 그대로 쓰면 데이터가 깨질 수 있다.
            throw new InvalidOperationException(
                $"DB 스키마 버전({currentVersion})이 이 프로그램이 아는 최신 버전({latestKnownVersion})보다 높습니다. 프로그램을 최신 버전으로 업데이트하세요.");
        }

        foreach (var migration in _migrations.Where(m => m.Version > currentVersion))
        {
            using var transaction = connection.BeginTransaction();

            connection.Execute(migration.Sql, transaction: transaction);
            connection.Execute(
                "INSERT INTO schema_version (version, description, applied_at) VALUES ($version, $description, $appliedAt)",
                new
                {
                    version = migration.Version,
                    description = migration.Description,
                    appliedAt = _timeProvider.GetLocalNow().DateTime,
                },
                transaction);

            transaction.Commit();
            currentVersion = migration.Version;

            _logger.LogInformation("DB 스키마 v{Version} 적용: {Description}", migration.Version, migration.Description);
        }

        return currentVersion;
    }

    private static void ValidateMigrations(IReadOnlyList<DbMigration> migrations)
    {
        for (int i = 0; i < migrations.Count; i++)
        {
            if (migrations[i].Version != i + 1)
            {
                throw new ArgumentException(
                    $"마이그레이션 버전은 1부터 1씩 늘어나야 합니다. {i + 1}번째 항목의 버전: {migrations[i].Version}",
                    nameof(migrations));
            }
        }
    }
}
