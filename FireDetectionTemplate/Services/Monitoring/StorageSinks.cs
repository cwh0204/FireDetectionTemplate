using FireDetectionTemplate.Models.Storage;

namespace FireDetectionTemplate.Services.Monitoring;

/// <summary>
/// 1분마다 모은 측정값을 받아 저장합니다. 처리 루프가 부르므로 큐에 넣기만 하고 바로 돌아와야 하며 예외를 던지지 않습니다.
/// </summary>
public interface ITelemetrySink
{
    void Enqueue(TelemetryMinute minute);
}

/// <summary>
/// 경보 정밀 기록(화재·주의 중인 감지기의 매 수신값)을 받습니다. 판정 중에 불리므로 큐에 넣기만 하고 예외를 던지지 않습니다.
/// </summary>
public interface IAlarmSampleSink
{
    void Add(in AlarmSample sample);
}
