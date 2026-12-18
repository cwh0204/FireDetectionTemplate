namespace FireDetectionTemplate.Tests.TestSupport;

/// <summary>
/// 테스트마다 비어 있는 임시 폴더를 만들고, 끝나면 지웁니다.
/// </summary>
public sealed class TempDirectory : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(
        System.IO.Path.GetTempPath(), "FireDetectionTemplate.Tests", Guid.NewGuid().ToString("N"));

    public TempDirectory()
    {
        Directory.CreateDirectory(Path);
    }

    public string Combine(string fileName) => System.IO.Path.Combine(Path, fileName);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // 파일이 아직 잠겨 있으면 남겨 둔다 (임시 폴더라 테스트 결과에는 영향 없음).
        }
    }
}
