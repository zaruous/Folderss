# 시작 시 업데이트 알림

상태: Ready for Verification

## 요청
프로그램을 처음 시작할 때 새 업데이트가 있으면 알림을 보낸다. 연결할 수 없으면 무시하고, 타임아웃은 5초, 비동기로.

## 구현
- `Services/UpdateService.cs`: `CheckAsync(TimeSpan? timeout)` — `WebClient`(타임아웃 지정 불가)를 `HttpClient { Timeout }`으로 교체. 연결 실패·시간 초과·응답 해석 실패·새 버전 없음은 모두 null. 수동 확인 기본값 30초(`DefaultTimeout`).
- `MainWindow.xaml.cs`
  - `Window_Loaded` 끝(트레이 아이콘 생성 뒤)에서 `CheckUpdateOnStartup()` — async void라 창 표시·세션 복원을 막지 않는다. 5초(`StartupUpdateTimeout`).
  - 새 버전이면 트레이 알림 풍선(10초) "새 버전 vX가 있습니다. 여기를 눌러 설치할 수 있습니다." + ⋯ 메뉴 `업데이트 확인` 머리글을 `업데이트 확인 — 새 버전 vX`로.
  - 풍선 클릭(`TrayIcon_BalloonTipClicked`) → 창 표시 후 `PromptUpdateAsync`(기존 수동 확인의 설치 질문을 떼어 낸 메서드).
  - 창 닫기 → 트레이 안내 풍선을 띄울 때 `_balloonUpdate = null`로 비워, 그 풍선을 눌러 업데이트 질문이 뜨지 않게 한다.
- `MainWindow.xaml`: 업데이트 메뉴 항목에 `x:Name="CheckUpdateMenuItem"`.

## 결정
- 시작 시에는 모달 대화상자를 띄우지 않는다(시작 직후 작업을 끊지 않게). 풍선은 Windows 알림 설정에 따라 안 보일 수 있으므로 ⋯ 메뉴 머리글에도 남긴다.
- 매 시작마다 한 번 확인. 설정 창 `일반` 탭 `시작할 때 새 버전 확인`(기본 켜짐)으로 끌 수 있다 — `GeneralSettings.CheckUpdateOnStartup`, `general-settings.xml`에는 끈 경우만 `checkUpdateOnStartup="false"`로 남겨 이전 파일도 켜짐으로 읽힌다. 저장은 기존 `TrySave("일반", …)` 경로. 다음 시작부터 적용.

## 검증
- `dotnet build .\Folderss.sln -c Debug` — 오류 0개.
- `dotnet test tests/Folderss.SearchTests --filter GeneralSettingsTests` — 15개 통과(기본 켜짐·속성 없는 이전 파일·켜짐/꺼짐 왕복 추가).
- 수동 확인 필요: ① 최신 버전일 때 시작 → 알림 없음. ② 네트워크를 끊고 시작 → 알림·오류 없음, 시작 지연 없음. ③ 지금보다 새 태그가 있을 때 시작 → 트레이 풍선, 클릭 시 설치 질문, ⋯ 메뉴 머리글에 버전.
