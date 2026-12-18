using FireDetectionTemplate.Models;
using FireDetectionTemplate.Models.Configuration;
using FireDetectionTemplate.Services.Configuration;
using FireDetectionTemplate.Services.Storage;
using FireDetectionTemplate.Services.Storage.Migrations;
using Microsoft.Extensions.Logging.Abstractions;

namespace CrpSimulator;

/// <summary>seed-config 결과</summary>
/// <param name="BackupPath">기존 DB를 복사해 둔 경로. DB가 없었으면 null</param>
public sealed record SeedResult(MonitoringConfig Saved, string? BackupPath);

/// <summary>
/// 프로필 배치를 앱 DB(<c>app.duckdb</c>)에 써 넣습니다.
/// </summary>
/// <remarks>
/// 앱의 마이그레이션·검증·저장 코드를 그대로 써서 스키마와 규칙이 앱과 같게 합니다.
/// 임계치와 설정 비밀번호는 바꾸지 않고, 채널·구역만 프로필로 바꿉니다.
/// </remarks>
public static class ConfigSeeder
{
    /// <summary>앱이 실행 중이면 DB 파일이 잠겨 있으므로 쓰지 않는다.</summary>
    public static bool IsAppRunning()
        => Mutex.TryOpenExisting(AppInfo.SingleInstanceMutexName, out var mutex) && DisposeAndReturnTrue(mutex);

    public static SeedResult Seed(string databasePath, SimulatorProfile profile, int port, TimeProvider timeProvider)
    {
        string? backupPath = BackupIfExists(databasePath, timeProvider);

        using var factory = new DuckDbConnectionFactory(databasePath);
        new DatabaseInitializer(factory, AppDbMigrations.All, NullLogger<DatabaseInitializer>.Instance, timeProvider).Initialize();

        var repository = new MonitoringConfigRepository(factory);
        var config = profile.ToConfig(repository.Load(), port);

        var errors = MonitoringConfigValidator.Validate(config);
        if (errors.Count > 0)
            throw new ConfigValidationException(errors);

        return new SeedResult(repository.Save(config), backupPath);
    }

    private static string? BackupIfExists(string databasePath, TimeProvider timeProvider)
    {
        if (!File.Exists(databasePath)) return null;

        string stamp = timeProvider.GetLocalNow().ToString("yyyyMMdd-HHmmss");
        string backupPath = $"{databasePath}.bak-{stamp}";
        File.Copy(databasePath, backupPath, overwrite: false);

        // 정상 종료하지 않은 DuckDB는 아직 반영하지 않은 변경을 .wal 파일에 남겨 둔다.
        string walPath = databasePath + ".wal";
        if (File.Exists(walPath))
            File.Copy(walPath, backupPath + ".wal", overwrite: false);

        return backupPath;
    }

    private static bool DisposeAndReturnTrue(Mutex mutex)
    {
        mutex.Dispose();
        return true;
    }
}
