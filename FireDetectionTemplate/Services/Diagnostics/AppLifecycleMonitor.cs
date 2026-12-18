using System.IO;
using System.Text.Json;

namespace FireDetectionTemplate.Services.Diagnostics;

/// <summary>
/// 실행 표식 파일로 직전 실행이 정상 종료됐는지 확인합니다.
/// </summary>
/// <remarks>
/// 시작할 때 표식 파일을 만들고 정상 종료할 때 지웁니다. 시작할 때 표식이 남아 있으면 직전 실행은
/// 강제 종료·전원 차단·크래시 등으로 비정상 종료된 것입니다. 중복 실행 검사(Mutex)를 통과한 뒤에만 사용합니다.
/// </remarks>
public sealed class AppLifecycleMonitor
{
    private const string MarkerFileName = "running.marker";

    private readonly string _markerPath;
    private readonly TimeProvider _timeProvider;

    public AppLifecycleMonitor(string directory, TimeProvider timeProvider)
    {
        Directory.CreateDirectory(directory);
        _markerPath = Path.Combine(directory, MarkerFileName);
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// 실행 표식을 남깁니다. 직전 실행이 비정상 종료됐다면 그 실행 정보를, 아니면 null을 반환합니다.
    /// </summary>
    public RunSession? Start(int processId)
    {
        RunSession? previous = TryReadMarker();

        var current = new RunSession(processId, _timeProvider.GetLocalNow());
        File.WriteAllText(_markerPath, JsonSerializer.Serialize(current));

        return previous;
    }

    /// <summary>
    /// 정상 종료 처리로 실행 표식을 지웁니다.
    /// </summary>
    public void CompleteExit()
    {
        File.Delete(_markerPath);
    }

    private RunSession? TryReadMarker()
    {
        if (!File.Exists(_markerPath)) return null;

        try
        {
            return JsonSerializer.Deserialize<RunSession>(File.ReadAllText(_markerPath))
                   ?? new RunSession(0, DateTimeOffset.MinValue);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // 쓰는 도중 전원이 꺼지면 파일이 깨져 있을 수 있다. 내용은 몰라도 비정상 종료인 것은 확실하다.
            return new RunSession(0, DateTimeOffset.MinValue);
        }
    }
}

/// <summary>
/// 실행 1회의 정보입니다. 표식 파일이 깨져 내용을 알 수 없으면 <see cref="ProcessId"/>는 0입니다.
/// </summary>
public sealed record RunSession(int ProcessId, DateTimeOffset StartedAt);
