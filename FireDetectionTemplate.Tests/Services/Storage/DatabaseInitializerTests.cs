using Dapper;
using FireDetectionTemplate.Services.Storage;
using FireDetectionTemplate.Services.Storage.Migrations;
using FireDetectionTemplate.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;

namespace FireDetectionTemplate.Tests.Services.Storage;

public sealed class DatabaseInitializerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 18, 9, 30, 0, TimeSpan.Zero);

    private readonly TempDirectory _tempDirectory = new();
    private readonly DuckDbConnectionFactory _factory;

    public DatabaseInitializerTests()
    {
        _factory = new DuckDbConnectionFactory(_tempDirectory.Combine("test.duckdb"));
    }

    public void Dispose()
    {
        _factory.Dispose();
        _tempDirectory.Dispose();
    }

    private DatabaseInitializer CreateInitializer(IReadOnlyList<DbMigration> migrations)
        => new(_factory, migrations, NullLogger<DatabaseInitializer>.Instance, new FixedTimeProvider(Now));

    [Fact]
    public void 마이그레이션이_없으면_버전_0을_반환한다()
    {
        int version = CreateInitializer([]).Initialize();

        Assert.Equal(0, version);
    }

    [Fact]
    public void 앱_마이그레이션_목록을_빈_DB에_적용할_수_있다()
    {
        int version = CreateInitializer(AppDbMigrations.All).Initialize();

        Assert.Equal(AppDbMigrations.All.Count, version);
    }

    [Fact]
    public void 마이그레이션을_버전_순서대로_적용하고_버전을_기록한다()
    {
        var migrations = new[]
        {
            new DbMigration(1, "표 생성", "CREATE TABLE sample (id INTEGER, name VARCHAR);"),
            new DbMigration(2, "컬럼 추가", "ALTER TABLE sample ADD COLUMN note VARCHAR;"),
        };

        int version = CreateInitializer(migrations).Initialize();

        Assert.Equal(2, version);
        using var connection = _factory.OpenConnection();
        var applied = connection.Query<(int Version, string Description)>(
            "SELECT version, description FROM schema_version ORDER BY version").ToList();
        Assert.Equal([(1, "표 생성"), (2, "컬럼 추가")], applied);

        // 2번 마이그레이션의 컬럼까지 있어야 한다.
        connection.Execute("INSERT INTO sample (id, name, note) VALUES (1, 'a', 'b')");
    }

    [Fact]
    public void 다시_실행하면_이미_적용한_마이그레이션은_건너뛴다()
    {
        var migrations = new[] { new DbMigration(1, "표 생성", "CREATE TABLE sample (id INTEGER);") };

        CreateInitializer(migrations).Initialize();
        int version = CreateInitializer(migrations).Initialize(); // 두 번째 실행에서 CREATE TABLE이 다시 돌면 예외

        Assert.Equal(1, version);
    }

    [Fact]
    public void 새_마이그레이션만_추가로_적용한다()
    {
        var v1 = new DbMigration(1, "표 생성", "CREATE TABLE sample (id INTEGER);");
        var v2 = new DbMigration(2, "컬럼 추가", "ALTER TABLE sample ADD COLUMN note VARCHAR;");

        CreateInitializer([v1]).Initialize();
        int version = CreateInitializer([v1, v2]).Initialize();

        Assert.Equal(2, version);
    }

    [Fact]
    public void 실패한_마이그레이션은_되돌리고_예외를_던진다()
    {
        var migrations = new[]
        {
            new DbMigration(1, "표 생성", "CREATE TABLE sample (id INTEGER);"),
            new DbMigration(2, "중간에 실패", "CREATE TABLE half_done (id INTEGER); SELECT * FROM no_such_table;"),
        };

        Assert.ThrowsAny<Exception>(() => CreateInitializer(migrations).Initialize());

        using var connection = _factory.OpenConnection();
        Assert.Equal(1, connection.ExecuteScalar<int>("SELECT MAX(version) FROM schema_version"));
        Assert.Equal(0, connection.ExecuteScalar<int>(
            "SELECT COUNT(*) FROM information_schema.tables WHERE table_name = 'half_done'"));
    }

    [Fact]
    public void DB가_프로그램보다_새_버전이면_예외를_던진다()
    {
        var v1 = new DbMigration(1, "표 생성", "CREATE TABLE sample (id INTEGER);");
        var v2 = new DbMigration(2, "컬럼 추가", "ALTER TABLE sample ADD COLUMN note VARCHAR;");
        CreateInitializer([v1, v2]).Initialize();

        var ex = Assert.Throws<InvalidOperationException>(() => CreateInitializer([v1]).Initialize());

        Assert.Contains("업데이트", ex.Message);
    }

    [Theory]
    [InlineData(2)] // 1이 아닌 번호로 시작
    [InlineData(3)] // 번호 건너뜀
    public void 버전_번호가_연속이_아니면_생성할_때_예외를_던진다(int secondVersion)
    {
        var migrations = secondVersion == 2
            ? new[] { new DbMigration(2, "a", "SELECT 1;") }
            : new[] { new DbMigration(1, "a", "SELECT 1;"), new DbMigration(secondVersion, "b", "SELECT 1;") };

        Assert.Throws<ArgumentException>(() => CreateInitializer(migrations));
    }
}
