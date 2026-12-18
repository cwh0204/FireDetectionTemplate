# Project Guidelines (Fire Detection Template)

이 프로젝트는 **화재 감지기 관제(모니터링) 프로그램**을 여러 현장·장비에 재사용하기 위한 WPF (.NET 10) MVVM 템플릿입니다.
감지기 프로토콜, 위치 체계(구역/격자), 판정 규칙은 현장마다 다르므로 **교체 가능한 구현체**로 분리하고, 나머지 뼈대는 공통으로 유지합니다.

## 1. 아키텍처 및 기술 스택
- **MVVM**: `CommunityToolkit.Mvvm` (`ObservableObject`, `[ObservableProperty]`, `[RelayCommand]` 소스 제너레이터 사용)
- **DI / 수명 주기**: `Microsoft.Extensions.Hosting` (`App.xaml.cs`에 서비스·ViewModel·View 등록, 백그라운드 작업은 `IHostedService`/`BackgroundService`)
- **XAML Behaviors**: `Microsoft.Xaml.Behaviors.Wpf` (코드비하인드 최소화, `*.xaml.cs`에 비즈니스 로직 작성 금지)
- **Database**: `DuckDB.NET.Data.Full` + `Dapper` (DuckDB 외 다른 DB 엔진 추가 금지. 파일 구성과 보관 기간은 `Docs/설계.md` 6절을 따름)
- **로그**: `Serilog` (`Serilog.Extensions.Hosting` + `Serilog.Sinks.File`, 날짜별 롤링 파일). `Debug.WriteLine`이나 직접 만든 로그 파일 기록으로 대체하지 않음
- **통신**: UDP/TCP는 `System.Net.Sockets`, 시리얼(RS-232/485)은 `System.IO.Ports`
- **테스트**: `FireDetectionTemplate.Tests` (xUnit)

## 2. 화재 감지 처리 구조
- **계층 분리**: 아래 단계를 각각 인터페이스로 나누고, 현장·장비가 바뀌면 해당 구현체만 DI에서 교체합니다.
  1. 전송: 바이트 수신/송신 (UDP 수신, TCP 서버/클라이언트, 시리얼)
  2. 프레임 추출: 수신 바이트에서 완전한 프레임 1개씩 잘라내기 (시작/끝 구분자 등)
  3. 파싱: 프레임 → 공통 수신 모델
  4. 위치 매핑: 장비 ID/주소 → 감지기 위치
  5. 판정: 수신값 → 감지기 상태 (`Normal` / `Warning` / `Alarm` / `Fault` / `Offline`)
  6. 상태 관리: 상태 변화 감지, 통신 두절 감시, 경보 알림·저장으로 전달
- **공통 모델은 장비 독립적으로**: 장비가 보내지 않는 측정값(온도·연기·가스 등)은 `nullable`로 두고 `0`으로 채우지 않습니다. 장비 고유 필드는 공통 모델에 섞지 않고 원본 프레임(`RawFrame`)으로 보존합니다.
- **장비 프로토콜 코드는 해당 계층 안에서만**: ViewModel·판정·저장 코드에서 프레임 형식이나 장비 상태 코드값을 직접 해석하지 않습니다.

## 3. 관제 안정성 규칙 (24시간 무중단 기준)
- **경보 누락 방지 최우선**: 패킷 1건의 파싱·처리 예외가 수신 루프, 통신 두절 감시, 경보 처리를 멈추게 해서는 안 됩니다. 예외는 해당 패킷 단위로 잡아 로그를 남기고 다음 패킷을 계속 처리합니다.
- **수신 버퍼 상한**: 프레임 추출 버퍼에는 반드시 최대 크기를 두고, 초과 시 버리고 로그를 남깁니다 (깨진 데이터로 인한 메모리 무한 증가 방지).
- **설정값으로 뺄 것**: 통신 두절 판정 시간, 판정 임계치, 포트·주소, 감지기 수·배치는 하드코딩하지 않고 설정에서 읽습니다. 설정 화면에서 바꾼 값은 화면·저장·판정 모든 경로에 같은 값이 적용되어야 합니다.
- **TCP 세션 끊김 감지**: TCP 연결은 keepalive 또는 수신 타임아웃으로 응답 없이 끊긴 세션을 정리합니다.
- **상태 변화 시에만 기록**: 이벤트 로그(경보 발생/해제, 이상징후, 통신 두절/복구)는 상태가 바뀔 때만 남깁니다. 패킷마다 같은 내용을 반복 기록하지 않습니다. 원시 수신 로그는 Debug 레벨 또는 횟수 제한을 둡니다.
- **경로는 실행 파일 폴더 기준**: DB·로그·설정 파일 경로는 `AppContext.BaseDirectory` 기준으로 만듭니다 (작업 폴더 기준 금지).
- **중복 실행 방지 및 종료 원인 기록**: 단일 인스턴스(Mutex)를 유지하고, 시작·정상 종료·비정상 종료·전역 예외(`DispatcherUnhandledException`, `AppDomain.UnhandledException`, `TaskScheduler.UnobservedTaskException`)를 Serilog로 기록합니다.

## 4. 비동기 및 UI 스레드 규칙
- UI 스레드에서 `Thread.Sleep`, `.Result`, `.Wait()` 사용 금지. 모든 대기·통신은 `async/await` + `CancellationToken`으로 처리합니다.
- `async void`는 이벤트 핸들러에서만 사용하고, 내부를 반드시 `try/catch`로 감쌉니다.
- **UI 갱신은 묶어서**: 수신 스레드에서 패킷마다 `Dispatcher.Invoke`를 호출하지 않습니다. 상태 변경을 모아 일정 주기(또는 `Dispatcher.InvokeAsync`)로 반영합니다.
- 종료 시 수신 루프·타이머·소켓을 `CancellationToken`과 `Dispose`로 정리하고, 장비 출력이 있다면 `finally`에서 안전 상태로 복구합니다.

## 5. 서비스와 화면 분리 규칙
- **단방향 의존성**: `Views` → `ViewModels` → `Services` → `Models` 방향만 허용 (역방향 참조, `Views`에서 `Services` 직접 호출 금지)
- **서비스가 View를 직접 만들거나 띄우지 않음**: 경보 팝업·알림은 `IAlarmNotifier`, `IDialogService` 같은 인터페이스를 거쳐 ViewModel/View 계층에서 표시합니다.
- **서비스 로케이터 금지**: ViewModel에서 `App.Current.Services`나 `IServiceProvider`를 직접 호출하지 않고 생성자 주입을 사용합니다.
- **알림 / 확인 창**: 기본 `MessageBox.Show()` 대신 `IDialogService`를 사용합니다 (전역 예외 처리·시작 실패처럼 DI가 준비되지 않은 경우만 예외).

## 6. 테스트 규칙
- 프레임 추출·파서·위치 매핑·판정 코드를 추가하거나 수정하면 `FireDetectionTemplate.Tests`에 테스트를 함께 추가·수정합니다.
- 최소 확인 항목: 정상 프레임, 잘린 프레임(여러 번에 나눠 도착), 여러 프레임이 한 번에 도착, 깨진/규격 외 프레임, 경계값(임계치 정확히 같은 값, 위치 범위 끝)
- 테스트는 실제 장비·네트워크·시계에 의존하지 않도록 작성합니다 (시간은 `TimeProvider` 주입).

## 7. 빌드 및 작업 품질 규칙
- **양면 빌드 검증**: 코드나 XAML 수정 후에는 `Debug`와 `Release` 빌드를 모두 실행해 경고·오류 `0`개를 확인하고, `dotnet test`로 테스트 통과를 확인합니다.
  ```bash
  dotnet build FireDetectionTemplate.slnx -c Debug
  dotnet build FireDetectionTemplate.slnx -c Release
  dotnet test FireDetectionTemplate.slnx
  ```
- **설계 우선 원칙**: 새 화면 추가, DB 스키마 변경, 프로토콜 구현, 처리 계층 구조 변경 등 큰 작업은 코드 작성 전 설계안을 먼저 제안하고 확인받은 뒤 구현합니다.
- **패키지 추가는 확인 후**: 새 NuGet 패키지는 용도와 라이선스(특히 GPL 등 상용 배포 제약)를 설명하고 확인받은 뒤 추가합니다.
- **기존 리소스 우선 재사용**: 새 UI 작성 시 인라인 스타일·색상을 중복 정의하지 않고 공용 `Resources/`의 색상·스타일·아이콘을 우선 재사용합니다.

## 8. 폴더 및 네임스페이스 규칙
- 폴더 구조와 네임스페이스를 일치시킵니다.
  - `Models/`: 순수 데이터·설정 모델 (UI/서비스 참조 금지)
  - `Services/`: 통신·프로토콜·판정·상태 관리·DB·내비게이션·다이얼로그 구현 (영역별 하위 폴더 사용)
  - `ViewModels/`: `~ViewModel.cs` (화면 상태 및 커맨드, `Views` 직접 참조 금지). ViewModel을 만들어 띄우는 서비스(예: `DialogService`)는 인터페이스만 `Services/`에, 구현은 `ViewModels/` 하위에 둠
  - `Views/`: `~View.xaml(.cs)` (UI 전용, 재사용 컨트롤은 `Views/Controls/`)
  - `Helpers/`, `Converters/`, `Resources/`: 첨부 속성, 값 변환기, 공용 XAML/이미지 전용
- 새 화면(`View` + `ViewModel`) 추가 시 DI 등록과 View ↔ ViewModel 매핑을 함께 처리합니다.

## 9. 설계 결정 사항
- 감지기 종류, 통신 채널, 구역·연·단, 임계치, 장비 배치 등 결정된 설계와 미정 항목은 `Docs/설계.md`에 기록합니다.
- 설정 구조나 동작을 바꾸는 작업은 `Docs/설계.md`를 먼저 확인하고, 결정이 바뀌면 함께 수정합니다.
