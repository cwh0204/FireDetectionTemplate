namespace FireDetectionTemplate.Services.Alarms;

/// <summary>
/// 경보 소리 출력입니다. 경광등·릴레이 같은 외부 출력도 같은 방식으로 구현체를 추가합니다.
/// </summary>
/// <remarks>
/// 언제 울리고 멈출지는 <see cref="AlarmService"/>가 정합니다. 구현체는 장치 오류를 밖으로 던지지 않고 로그만 남깁니다
/// (소리가 안 나도 감시는 계속되어야 함).
/// </remarks>
public interface IBuzzer
{
    /// <summary>실행 옵션 등으로 소리를 끈 상태 (화면에 "부저 꺼짐" 표시)</summary>
    bool IsMuted { get; }

    /// <summary>화재 부저를 계속 울립니다. 이미 울리고 있으면 아무것도 하지 않습니다.</summary>
    void Start();

    /// <summary>화재 부저를 멈춥니다.</summary>
    void Stop();

    /// <summary>짧은 알림음 한 번 (장비 통신 두절). 화재 부저가 울리는 중이면 내지 않습니다.</summary>
    void Chime();
}
