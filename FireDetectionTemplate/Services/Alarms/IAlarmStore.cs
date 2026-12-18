using FireDetectionTemplate.Models.Alarms;

namespace FireDetectionTemplate.Services.Alarms;

/// <summary>
/// 경보 서비스가 쓰는 저장소입니다: 확인하지 않은 화재 목록(재시작 후 복원용)과 사용자 조작 기록.
/// </summary>
/// <remarks>
/// <see cref="SavePendingFires"/>와 <see cref="RecordOperatorAction"/>은 경보 처리 중에 불리므로 큐에 넣기만 하고 바로 돌아오며
/// 예외를 던지지 않습니다. DB 쓰기는 저장 작업이 따로 합니다.
/// </remarks>
public interface IAlarmStore
{
    /// <summary>재시작 전에 저장해 둔 확인 안 한 화재 (Id는 0, 경보 서비스가 새로 붙임). 시작할 때 한 번 부릅니다.</summary>
    IReadOnlyList<FireAlarmEntry> LoadPendingFires();

    /// <summary>확인 안 한 화재 목록 전체를 바꿔 씁니다 (가장 마지막 목록만 저장됨).</summary>
    void SavePendingFires(IReadOnlyList<FireAlarmEntry> pending);

    void RecordOperatorAction(OperatorAction action);
}
