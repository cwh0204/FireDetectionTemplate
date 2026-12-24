# 화재 감지 관제 템플릿 (Fire Detection Template)

랙 창고 등에 설치된 화재 감지기의 상태를 실시간으로 감시하는 Windows 프로그램입니다.
현장마다 다른 감지기 프로토콜과 구역 배치를 바꿔 쓸 수 있도록 만든 WPF 템플릿입니다.

## 현재 지원 범위

| 감지기 | 측정값 | 통신 | 상태 |
|---|---|---|---|
| 2종 | 연기(감지 여부), 온도 | CRP (TCP) | 사용 가능 |
| 3종 | 연기, 온도, 가스 | WIZ550 (UDP) | 보류 (아직 구현 안 됨) |

최대 6구역, 감지기 5,560개를 기준으로 설계했습니다.

## 주요 기능

- **감시**: 전체 구역 상태판, 구역별 연·단 격자, 급한 순서로 보여 주는 "확인할 곳"
- **경보**: 모든 화면 위에 뜨는 화재 팝업과 부저. 확인하지 않은 화재는 프로그램을 다시 켜도 남습니다.
- **감지기 리셋**: 구역 상세에서 감지기 하나를 리셋하거나, 화재·주의·고장 감지기를 여러 개 골라 차례로 리셋 (실제 CRP에서는 아직 확인 전)
- **조회**: 이벤트 목록, 구역·감지기별 온도 추이
- **통신 모듈 설정**: CRP에 달린 위즈넷 모듈(WIZ107SR)을 찾아 IP와 접속할 PC를 변경 (실제 모듈에 저장하는 것은 아직 확인 전)
- **설정**: 통신 채널, 구역·CRP 배치, 임계치, 보관 기간, 회사 로고·시스템 이름, 설정 내보내기·불러오기

## 운영 PC에 설치

### 1. 게시

개발 PC의 저장소 폴더에서 실행합니다.

```powershell
dotnet publish FireDetectionTemplate/FireDetectionTemplate.csproj -c Release -r win-x64 --self-contained true -o FireDetectionTemplate/bin/Release/net10.0-windows/win-x64/publish
```

만들어진 `publish` 폴더를 **통째로** 운영 PC에 복사하고 `FireDetectionTemplate.exe`를 실행합니다. 64비트 Windows가 필요하고, .NET은 따로 설치하지 않아도 됩니다.

### 2. 네트워크

CRP가 **PC로 접속해 오는** 구조입니다. 앱은 정해진 포트에서 기다립니다.

- PC의 IP를 CRP에 설정된 서버 주소와 같게 맞춥니다. 반대로 **설정 › 통신 모듈**에서 CRP가 접속할 주소를 이 PC로 바꿀 수도 있습니다.
- Windows 방화벽에서 `FireDetectionTemplate.exe`의 수신 연결을 허용합니다.
- 기본 포트는 TCP 5000이며 설정에서 바꿀 수 있습니다.

### 3. 처음 설정

1. **설정** 화면을 엽니다. 초기 비밀번호는 `0000`입니다. 시스템 정보 메뉴에서 바로 바꾸세요.
2. 채널의 포트를 확인합니다.
3. 구역을 추가하고 연 개수, 마지막 단 번호(0~14단이면 `14`), CRP 번호를 입력합니다. CRP 하나가 16연까지 맡습니다.
4. 온도 임계치를 현장에 맞게 정하고 **[저장]** 을 누릅니다. 재시작하지 않아도 적용됩니다.

연은 1부터, 단은 0부터 셉니다. CRP는 IP가 아니라 **CRP가 보내는 3자리 번호**로 구분합니다.

### 업데이트

앱을 끄고 새 게시 폴더를 준비한 뒤, 기존 폴더의 `Data`를 새 폴더로 복사합니다.

## 데이터와 로그

모두 실행 파일 폴더 안에 저장됩니다.

| 위치 | 내용 | 기본 보관 기간 |
|---|---|---|
| `Data\app.duckdb` | 설정, 이벤트 | 영구 |
| `Data\app.duckdb` | 경보 때의 정밀 기록 | 1년 |
| `Data\telemetry\` | 감지기별 1분 측정값 | 90일 |
| `Data\summary\` | 구역별 1분 요약 | 1년 |
| `Logs\` | 날짜별 로그 | 최근 파일 90개 |

DB 파일은 앱이 켜져 있으면 잠깁니다. 백업하려면 앱을 끄고 `Data` 폴더를 통째로 복사하세요.

## 문제 해결

| 증상 | 확인할 것 |
|---|---|
| CRP가 계속 "두절" | 방화벽 허용, PC의 IP, 포트. 로그에 "구역에 등록되지 않은 장비"가 있으면 설정의 CRP 번호 |
| 일부 칸만 "두절" | 감지기가 설치되지 않은 칸도 두절로 표시됩니다. |
| 시작할 때 `Unable to load DLL 'duckdb'` (0x8007045A) | DuckDB 2.x로 빌드한 실행 파일인지 확인합니다. 구형 CPU에서 켜지지 않을 수 있어 1.5.x를 씁니다. |
| DB를 열지 못함 (`version number 69`) | DuckDB 2.x로 만든 DB입니다. 1.5.x에서는 열리지 않습니다. |

## 개발

### 준비

- Windows, .NET 10 SDK 이상
- Visual Studio를 쓴다면 `.slnx` 솔루션을 지원하는 버전

### 빌드와 테스트

```powershell
dotnet build FireDetectionTemplate.slnx -c Debug
dotnet build FireDetectionTemplate.slnx -c Release
dotnet test FireDetectionTemplate.slnx
```

앱이 켜져 있으면 실행 파일이 잠겨 빌드가 실패합니다. 먼저 앱을 끄세요.

### 장비 없이 실행하기

`Tools/CrpSimulator`가 가짜 CRP 보드 역할을 합니다.

```powershell
# 1. 시험용 구역 배치를 Debug 앱의 DB에 저장 (앱을 끈 상태에서)
dotnet run --project Tools/CrpSimulator -- seed-config --profile small

# 2. 앱 실행 (--mute: 부저 끔. 현장에서는 쓰지 마세요)
dotnet run --project FireDetectionTemplate -- --mute

# 3. 다른 터미널에서 가짜 보드 실행
dotnet run --project Tools/CrpSimulator -- run --profile small
```

> `seed-config`는 앱의 채널·구역 설정을 시험용 배치로 **바꿉니다**. 기존 DB는 `app.duckdb.bak-날짜시각`으로 백업됩니다.

프로필은 `small`(1구역, 910개)과 `scale`(6구역, 5,560개)이 있습니다. 가짜 보드를 실행한 뒤에는 명령으로 상황을 만들 수 있습니다.

```text
smoke 1 5 3        1구역 5연 3단 연기 감지
heat 1 5 3 80      온도를 80℃로 고정
clear all          모두 정상으로
drop 101 20        보드 101을 20초 동안 끊기
help               전체 명령
```

### 구조

```text
FireDetectionTemplate/         앱 (WPF, MVVM)
├─ Models/                     데이터·설정 모델
├─ Services/                   통신, 판정, 경보, 저장
├─ ViewModels/                 화면 상태와 명령
├─ Views/                      화면
└─ Resources/                  공용 색상·스타일
FireDetectionTemplate.Tests/   테스트 (xUnit)
Tools/CrpSimulator/            가짜 CRP 보드
Docs/                          설계와 작업 기록
```

수신 데이터는 다음 순서로 처리됩니다.

```text
전송 → 프레임 추출 → 파싱 → 위치 매핑 → 판정·상태 관리 → 화면·경보·저장
```

새 프로토콜은 `IProtocolHandler`를 구현해 `App.xaml.cs`에 등록합니다.

## 문서

- [설계 결정 사항](Docs/설계.md): 프로토콜, 판정 규칙, 화면, 저장 방식과 그 이유
- [작업 기록](Docs/작업기록.md): 진행한 작업, 남은 확인, 다음 작업 후보
- [개발 규칙](AGENTS.md): 코드 구조와 품질 규칙
