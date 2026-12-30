# 콘솔 크기 변경 때 UI 멈춤 재발 방지

- 상태: Ready for Verification

## 요구사항
- v1.5.1에서 "응답 없음"이 수 분 이어지다 저절로 풀림. UI 스레드가 CPU 1코어를 100% 쓰며
  `HwndHost.UpdateWindowPos` → `TerminalContainer_MessageHook` → `Microsoft.Terminal.Control.dll`(1.22.2502.04002) 안에 머묾.
- 최소 크기 보장, 아주 작은 크기 전달 차단, 연속 크기 변경 묶기 검토, 패키지 업데이트 검토, (선택) 멈춤 기록.

## 원인 분석 또는 설계
### 원인: 폭 1열 + 전각 글자(한글) — Windows에서 재현 확인(2026-12-31)
- 크기 변경은 `TerminalTriggerResize` → `Terminal::UserResize` → `TextBuffer::Reflow`로 간다(microsoft/terminal v1.22 소스).
- 폭이 1열이면 2열을 차지하는 글자가 들어가지 않아 `ROW::CopyTextFrom`이 원본을 하나도 소비하지 못한다.
  반복문은 줄 번호(`newY`)만 올리다 `INT_MAX`(약 21억 회)가 되어야 빠져나온다 → CPU 100%, 한참 뒤 저절로 풀림.
- 반복문만 옮긴 모형 실행: 한글 줄은 폭 1에서 2,147,483,647회, 폭 2에서 20회. 영문 줄은 폭 1에서도 40회.
- `release-1.24` 이후 소스는 `UserResize`에 최소 셀 수(`MINIMUM_VISIBLE_CELLS`)를 두지만 `release-1.22`에는 없다.
- 기존 `ConsolePanel`은 `MinHeight="160"`만 있고 `MinWidth`가 없었으며, AvalonDock 영역 최소 폭 기본값은 25px였다.
- 신고된 v1.5.1 멈춤 순간의 폭은 기록이 없다. 같은 조건에서 같은 증상이 나는 것까지 확인했고, 그때도 이 경로였는지 확정하려면 덤프가 필요하다
  (`CI.Microsoft.Terminal.Wpf` 패키지의 `runtimes/win-x64/native`에 네이티브 PDB가 있다).

### 처음 추정과 다른 점
- conhost 명령줄의 `--width 107 --height 3`은 **셸 시작 때** 크기다(`StartTerm(Columns, Rows)`). 이후 크기 변경은 명령줄에 반영되지 않아 멈춘 순간의 크기라고 볼 수 없다.
- 높이가 작은 것만으로는 위 반복문이 길어지지 않는다.
- AvalonDock 분할선은 끄는 동안 표시선만 움직이고 놓을 때 한 번 적용한다(`OnSplitterDragCompleted`). 연속 크기 변경은 창 테두리를 끌 때만 생긴다.

## 구현 내용
- `ConsolePanel`: `MinWidth="200"` 추가, `MinHeight` 160 → 200. 영역이 더 좁아져도 터미널은 이 크기 아래로 배치되지 않는다(작은 크기 전달 차단을 겸함).
- `DockLayoutService.ApplyConsoleMinimumSize`: 콘솔 영역 `DockMinWidth` 210, `DockMinHeight` 230. 기본 배치, 콘솔 다시 열기, 저장 레이아웃 복원에 적용.
  최대화 복원은 직렬화된 값을 그대로 쓴다.
- `HangWatch`: UI 스레드가 2초 이상 응답하지 않으면 감지·재개를 `crash-log.txt`에 터미널 크기와 함께 기록(⋯ > 보기 > 크래시 정보에서 보임).
  시작 작업(레이아웃·폴더 복원, 첫 화면 배치)이 끝나고 처음 한가해졌을 때(`ApplicationIdle`)부터 감시한다. 감시 스레드의 호출 스택은 멈춘 원인이 아니므로 적지 않는다(`CrashLog.Write`의 `includeStack: false`). 콘솔을 닫으면 터미널 크기는 `(콘솔 없음)`으로 돌아간다.
- 콘솔 영역 기본 높이를 최소값에 맞춰 220 → 230으로 바꿈.

## 결정
- **연속 크기 변경 묶기는 넣지 않음**: 분할선은 이미 한 번만 적용되고, 원인으로 보이는 반복은 크기 변경 한 번으로 일어난다.
  지연 반영하면 네이티브 창(HWND)이 WPF 영역에 잘리지 않아 그동안 옆 패널을 덮는다.
- **패키지 업데이트는 별도 작업으로 제안**: `EasyWindowsTerminalControl` 1.0.38(net8.0 지원) → `CI.Microsoft.Terminal.Wpf` 1.25.260303002.
  ConPTY 패키지 이름이 `Microsoft.Windows.Console.ConPTY` 1.24.260710001로 바뀌어 csproj의 `PackageReference`와 `CopyConPtyDll` 경로를 함께 고쳐야 한다.
  WPF 컨트롤 내부가 크게 바뀌어(`ControlCore` 기반) 키 입력·테마·선택 복사를 Windows에서 다시 확인해야 한다.
  1.23.10353·1.23.20211·1.24.2372·1.24.11321 릴리스 노트에는 이 문제의 수정 항목이 없다(1.25 노트는 확인 못 함).
- 멈춤 기록은 요청 예시인 `logs\` 폴더 대신 이미 있는 `crash-log.txt`를 쓴다(크기 제한·조회 창 재사용).

## 한계
- 콘솔을 다른 문서 영역으로 끌어 옮기면 그 영역의 최소 크기는 다음 시작(레이아웃 복원) 때 적용된다.
  그 전에 영역을 200px보다 좁히면 멈춤은 막히지만 터미널이 옆 영역을 덮어 보일 수 있다.
- 멈춘 순간의 UI 스레드 호출 스택은 기록하지 못한다. 어디서 멈췄는지 알려면 덤프가 필요하다.
- 시작 작업 중에 멈춘 것은 기록하지 않는다.

## 변경 파일
- `Folderss/Controls/ConsolePanel.xaml`, `Folderss/Controls/ConsolePanel.xaml.cs`
- `Folderss/Services/DockLayoutService.cs`, `Folderss/Services/HangWatch.cs`, `Folderss/Services/CrashLog.cs`
- `Folderss/MainWindow.xaml`, `Folderss/MainWindow.xaml.cs`
- `tests/Folderss.SearchTests/HangWatchTests.cs`, `tests/Folderss.SearchTests/Folderss.SearchTests.csproj`
- `README.md`, `docs/architecture.md`

## 검증
- Linux에서 `Folderss.csproj` Debug 빌드: 오류 0. 패키지 압축 경로 문제로 `Microsoft.Terminal.Wpf` 참조를 외부에서 보충하고
  `CopyConPtyDll`은 건너뛰었다. Windows 전체 빌드는 PR의 `PR Build`로 확인한다.
- `dotnet test tests/Folderss.SearchTests`(Linux): 1299개 통과, 7개 실패, 5개 건너뜀. 실패 7개는 수정 전 master에서도 똑같이 실패한다.
  새 `HangWatchTests` 3개 통과.
- Windows(2026-12-31): `dotnet build Folderss.sln -c Debug` 오류 0, 전체 테스트 통과.
- Windows 재현 시험(저장소 밖 시험 프로그램에서 실제 `ConsolePanel`과 네이티브 DLL 사용, 터미널에 글자를 직접 쓰고 폭을 줄임):

  | 최소 크기 | 글자 | 폭 700 → 10px | 폭을 단계로 줄임 |
  |---|---|---|---|
  | 없음(수정 전과 같은 조건) | 한글 | 25초 넘게 응답 없음, CPU 1코어 100% | 2열까지 정상, 1열이 되는 순간 응답 없음 |
  | 없음 | 영문 | 정상 | - |
  | 이 수정 | 한글 | 17열에서 멈추고 정상 | - |

- Windows 레이아웃 복원 시험: 콘솔을 폭 30·높이 20으로 저장한 레이아웃을 `DockLayoutService.Restore`로 읽으면 콘솔이 431×240으로 배치된다.
- 실제 앱 화면에서의 조작(분할선 끌기, 최대화·복원 등)은 아직 확인하지 않았다.

### Windows에서 확인할 것 (미실시)
1. 재현(수정 전 버전): 콘솔에서 `echo 가나다라마바사`를 여러 번 실행 → 콘솔과 오른쪽 패널 사이 세로 분할선을 왼쪽 끝까지 끌기 → 멈추는지 확인.
   저장하지 않은 문서는 먼저 저장한다(수 분 멈출 수 있음).
2. 수정 버전에서 같은 동작: 콘솔 폭이 약 210px에서 멈추고 앱이 계속 반응해야 한다.
3. 가로 분할선으로 높이 최소까지 줄이기: 약 230px에서 멈추고 터미널이 상태 표시줄을 덮지 않아야 한다.
4. 창 최소화·복원, 콘솔 최대화·복원, 콘솔 닫고 다시 열기, 재시작 후 레이아웃 복원 뒤 2·3 반복.
5. 수정 전 `dock-layout.xml`(콘솔을 아주 작게 저장)로 시작해도 최소 크기가 적용되는지.
6. Tab, Ctrl+C, Home/End, 테마·글꼴, 콘솔 탭 추가·닫기가 그대로인지.
7. 평소 사용 중 ⋯ > 보기 > 크래시 정보에 "UI 스레드 응답 없음"이 잘못 쌓이지 않는지.

## 변경 이력
- 2026-12-23: 원인 분석, 최소 크기·멈춤 기록 구현.
- 2026-12-31: Windows에서 원인 재현·수정 효과 확인. 멈춤 감시를 첫 화면이 뜬 뒤 시작하도록 고치고, `MainWindow.xaml`의 콘솔 높이도 230으로 맞춤.
- 2026-12-30: 멈춤 기록 정리(감시 시작 시점, 호출 스택 제외, 콘솔 닫은 뒤 크기 초기화), 기본 높이 230.
