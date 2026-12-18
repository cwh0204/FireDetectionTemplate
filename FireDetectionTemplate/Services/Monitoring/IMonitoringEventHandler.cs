using FireDetectionTemplate.Models.Monitoring;

namespace FireDetectionTemplate.Services.Monitoring;

/// <summary>
/// 상태 변화 이벤트를 받는 처리기입니다 (로그, 경보 표시, 이벤트 저장 등). DI에 여러 개 등록할 수 있습니다.
/// </summary>
/// <remarks>
/// 판정 루프에서 바로 부르므로 오래 걸리는 일(DB 쓰기, 화면 갱신)은 하지 말고 자기 큐에 넣고 바로 돌아와야 합니다.
/// 예외를 던져도 다른 처리기와 판정은 계속됩니다.
/// </remarks>
public interface IMonitoringEventHandler
{
    void Handle(MonitoringEvent monitoringEvent);
}
