using System.IO;

namespace FireDetectionTemplate.Services;

/// <summary>
/// DB·로그 등 프로그램이 쓰는 경로입니다. 실행 방법(바로가기, 작업 스케줄러 등)에 따라 작업 폴더가 달라져도
/// 같은 파일을 쓰도록 모두 실행 파일 폴더(<see cref="AppContext.BaseDirectory"/>) 기준으로 만듭니다.
/// </summary>
public static class AppPaths
{
    public static string BaseDirectory { get; } = AppContext.BaseDirectory;

    /// <summary>DB 파일 폴더</summary>
    public static string DataDirectory { get; } = Path.Combine(BaseDirectory, "Data");

    /// <summary>Serilog 로그 파일 폴더</summary>
    public static string LogDirectory { get; } = Path.Combine(BaseDirectory, "Logs");

    /// <summary>설정·이벤트 DB (<c>Docs/설계.md</c> 6절)</summary>
    public static string AppDatabasePath { get; } = Path.Combine(DataDirectory, "app.duckdb");

    /// <summary>월별 측정값 DB 폴더 (<c>Docs/설계.md</c> 6절)</summary>
    public static string TelemetryDirectory { get; } = Path.Combine(DataDirectory, "telemetry");

    /// <summary>월별 구역 요약 DB 폴더 (측정값보다 오래 보관하므로 따로 둠)</summary>
    public static string SummaryDirectory { get; } = Path.Combine(DataDirectory, "summary");
}
