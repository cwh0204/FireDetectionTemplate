namespace FireDetectionTemplate.Models.Storage;

/// <summary>
/// 저장 보관 기간과 디스크 여유 공간 기준입니다 (Docs/설계.md 6절 "저장"). 설정 화면 "저장" 메뉴에서 바꿉니다.
/// </summary>
/// <param name="TelemetryRetentionDays">감지기 측정값(1분 단위) 보관 일수</param>
/// <param name="SummaryRetentionDays">구역 요약(1분 단위) 보관 일수</param>
/// <param name="SampleRetentionDays">경보 정밀 기록(화재·주의 중 매 수신값) 보관 일수</param>
/// <param name="MinFreeSpaceGb">디스크 여유 공간이 이보다 적으면 가장 오래된 측정값 월 파일부터 지움</param>
public sealed record StorageSettings(
    int TelemetryRetentionDays,
    int SummaryRetentionDays,
    int SampleRetentionDays,
    int MinFreeSpaceGb)
{
    public static StorageSettings Default { get; } = new(90, 365, 365, 10);

    public const int MinTelemetryRetentionDays = 7;
    public const int MinLongRetentionDays = 30;
    public const int MaxRetentionDays = 3650;
    public const int MaxFreeSpaceGb = 10_000;
}

/// <summary>저장 사용량 (설정 화면 표시용)</summary>
/// <param name="FreeBytes">데이터 폴더가 있는 디스크의 남은 공간 (알 수 없으면 null)</param>
/// <param name="OldestTelemetryMonth">가장 오래된 측정값 달 (yyyy-MM, 없으면 null)</param>
public sealed record StorageUsage(
    string DataDirectory,
    long DataBytes,
    long? FreeBytes,
    string? OldestTelemetryMonth,
    string? OldestSummaryMonth);
