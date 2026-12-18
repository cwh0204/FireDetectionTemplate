using System.Globalization;
using System.IO;
using FireDetectionTemplate.Models.Storage;
using Microsoft.Extensions.Logging;

namespace FireDetectionTemplate.Services.Storage;

/// <summary>디스크 남은 공간 (테스트에서 바꿔 끼움)</summary>
public interface IDiskSpace
{
    /// <returns>남은 바이트. 알 수 없으면 null</returns>
    long? GetAvailableBytes(string path);
}

public sealed class DriveDiskSpace : IDiskSpace
{
    public long? GetAvailableBytes(string path)
    {
        string? root = Path.GetPathRoot(Path.GetFullPath(path));
        return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
    }
}

/// <summary>
/// 월별 측정값·구역 요약 파일을 정리합니다 (Docs/설계.md 6절 "저장").
/// </summary>
/// <remarks>
/// <list type="number">
/// <item>보관 기간: 달의 마지막 날까지 모두 보관 기간을 넘긴 달의 파일을 통째로 지웁니다.</item>
/// <item>여유 공간: 기준보다 적으면 가장 오래된 측정값 달부터, 측정값이 없으면 가장 오래된 구역 요약 달부터 지웁니다.
///       이벤트(<c>app.duckdb</c>)는 지우지 않습니다.</item>
/// </list>
/// 이번 달과 쓰려고 열어 둔 달은 지우지 않습니다. 같은 달의 <c>.wal</c>·손상 파일(<c>yyyy-MM.broken-…</c>)도 함께 지웁니다.
/// </remarks>
public sealed class TelemetryMaintenance(string telemetryDirectory, string summaryDirectory, IDiskSpace diskSpace, TimeProvider timeProvider, ILogger logger)
{
    /// <returns>지운 파일 경로</returns>
    public IReadOnlyList<string> Run(StorageSettings settings, IEnumerable<string> openMonths)
    {
        var deleted = new List<string>();
        var now = timeProvider.GetLocalNow().DateTime;
        var keep = new HashSet<string>(openMonths) { TelemetryFileStore.MonthKey(now) };

        foreach (var (directory, days, kind) in new[]
                 {
                     (telemetryDirectory, settings.TelemetryRetentionDays, "측정값"),
                     (summaryDirectory, settings.SummaryRetentionDays, "구역 요약"),
                 })
        {
            var cutoff = now.Date.AddDays(-days);
            foreach (var month in Months(directory).Where(m => !keep.Contains(m)))
            {
                var monthEnd = ParseMonth(month).AddMonths(1);
                if (monthEnd > cutoff) continue;

                logger.LogInformation("보관 기간({Days}일)이 지난 {Kind} {Month} 파일을 지웁니다", days, kind, month);
                deleted.AddRange(DeleteMonth(directory, month));
            }
        }

        long minFree = (long)settings.MinFreeSpaceGb * 1024 * 1024 * 1024;
        while (diskSpace.GetAvailableBytes(telemetryDirectory) is long free && free < minFree)
        {
            var (directory, kind) = Months(telemetryDirectory).Any(m => !keep.Contains(m))
                ? (telemetryDirectory, "측정값")
                : (summaryDirectory, "구역 요약");
            string? oldest = Months(directory).FirstOrDefault(m => !keep.Contains(m));
            if (oldest == null)
            {
                logger.LogWarning("디스크 여유 공간이 {Free:N1}GB로 기준({Min}GB)보다 적지만 더 지울 측정값 파일이 없습니다. 디스크를 정리하세요",
                    free / 1024d / 1024 / 1024, settings.MinFreeSpaceGb);
                break;
            }

            logger.LogWarning("디스크 여유 공간이 {Free:N1}GB로 기준({Min}GB)보다 적어 가장 오래된 {Kind} {Month} 파일을 지웁니다",
                free / 1024d / 1024 / 1024, settings.MinFreeSpaceGb, kind, oldest);
            var removed = DeleteMonth(directory, oldest);
            deleted.AddRange(removed);
            if (removed.Count == 0) break; // 지우지 못하면 같은 달을 계속 고르므로 멈춘다
        }

        return deleted;
    }

    /// <summary>폴더 안 월별 파일의 달 (오래된 순)</summary>
    public static IReadOnlyList<string> Months(string directory)
    {
        if (!Directory.Exists(directory)) return [];
        return Directory.EnumerateFiles(directory)
            .Select(f => Path.GetFileName(f))
            .Where(n => n.Length >= 7 && TryParseMonth(n[..7], out _))
            .Select(n => n[..7])
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private List<string> DeleteMonth(string directory, string month)
    {
        var removed = new List<string>();
        foreach (var file in Directory.EnumerateFiles(directory, month + "*").ToList())
        {
            try
            {
                File.Delete(file);
                removed.Add(file);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "{File} 삭제 실패 (다음 정리 때 다시 시도)", file);
            }
        }
        return removed;
    }

    private static bool TryParseMonth(string text, out DateTime month)
        => DateTime.TryParseExact(text, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out month);

    private static DateTime ParseMonth(string text) => DateTime.ParseExact(text, "yyyy-MM", CultureInfo.InvariantCulture);
}
