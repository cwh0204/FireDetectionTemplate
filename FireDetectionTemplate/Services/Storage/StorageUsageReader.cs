using System.IO;
using FireDetectionTemplate.Models.Storage;

namespace FireDetectionTemplate.Services.Storage;

/// <summary>설정 화면 "저장"에 보여 줄 사용량을 읽습니다. 파일을 훑으므로 UI 스레드 밖에서 부릅니다.</summary>
public interface IStorageUsageReader
{
    StorageUsage Read();
}

public sealed class StorageUsageReader(IDiskSpace diskSpace) : IStorageUsageReader
{
    public StorageUsage Read()
    {
        long size = Directory.Exists(AppPaths.DataDirectory)
            ? new DirectoryInfo(AppPaths.DataDirectory).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => SafeLength(f))
            : 0;

        return new StorageUsage(
            AppPaths.DataDirectory,
            size,
            diskSpace.GetAvailableBytes(AppPaths.DataDirectory),
            TelemetryMaintenance.Months(AppPaths.TelemetryDirectory).FirstOrDefault(),
            TelemetryMaintenance.Months(AppPaths.SummaryDirectory).FirstOrDefault());
    }

    private static long SafeLength(FileInfo file)
    {
        try
        {
            return file.Length;
        }
        catch (IOException)
        {
            return 0;
        }
    }
}
