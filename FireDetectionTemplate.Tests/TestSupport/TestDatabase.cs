using FireDetectionTemplate.Services.Storage;
using FireDetectionTemplate.Services.Storage.Migrations;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireDetectionTemplate.Tests.TestSupport;

/// <summary>
/// 임시 폴더에 앱 스키마를 적용한 DuckDB를 만듭니다.
/// </summary>
public sealed class TestDatabase : IDisposable
{
    private readonly TempDirectory _directory = new();

    public DuckDbConnectionFactory Factory { get; }

    public TestDatabase()
    {
        Factory = new DuckDbConnectionFactory(_directory.Combine("app.duckdb"));
        new DatabaseInitializer(
            Factory,
            AppDbMigrations.All,
            NullLogger<DatabaseInitializer>.Instance,
            new FixedTimeProvider(DateTimeOffset.UnixEpoch)).Initialize();
    }

    public void Dispose()
    {
        Factory.Dispose();
        _directory.Dispose();
    }
}
