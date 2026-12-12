# 명령 팔레트 (Ctrl+Shift+P)

- GitHub 이슈: #93 "Folderss 명령어 패널"
- 상태: Done — 즐겨찾기 항목·모드 접두사(#94)는 v1.9.8 릴리스, 사용자 확인(2026-12-10). 이전 범위는 v1.9.6 릴리스
- 요청일: 2026-12-07

## 요구사항

Ctrl+Shift+P로 이 프로그램만의 명령 팔레트를 연다. 명령 추가 기능을 넣고, 프로그램 고유 기능과 플러그인 열기도 포함한다.
요청 예: 파일 및 폴더 열기, 플러그인 열기, 파일 찾기, 새 패널 추가. 추가하면 좋을 기본 명령도 제안.

## 설계·결정

- **새 기능을 만들지 않는다.** 팔레트 명령은 ⋯ 메뉴·단축키와 같은 핸들러를 부르는 람다(`MainWindow.CommandPalette.cs` `BuildPaletteCommands`).
  팔레트를 열 때마다 목록을 다시 만든다(설치된 플러그인, 테마, 사용자 명령, 퍼스펙티브 상태가 바뀌었을 수 있음).
- **단축키**: `CommandPalette` = `Ctrl+Shift+P`(`KeyBindingService` 기본값, 설정 창에서 변경 가능). 기본 매핑·하드코딩 키·뷰어 리소스 어디에도 Ctrl+Shift+P가 없었다(검색으로 확인).
  다만 사용자가 예전에 직접 Ctrl+Shift+P를 다른 명령에 지정했을 수 있으므로 `KeyBindingService.Load`가 **저장 파일에 없던 새 명령의 기본 키가 기존 지정과 겹치면 새 명령 쪽을 비운다**(설정 창의 "동일한 단축키" 저장 차단을 피함, 다시 지정 가능).
- **어디서나 열림**: `Window_PreviewKeyDown`에서 `NextPerspective` 다음, 플러그인 퍼스펙티브·콘솔·뷰어 단축키 검사보다 먼저 처리한다.
  그래서 플러그인 화면·콘솔·뷰어에 포커스가 있어도 열리고 Ctrl+Shift+P는 그쪽으로 넘어가지 않는다(플러그인이 이 키를 쓰면 가려짐 — 플러그인 계약에는 단축키 예약 규칙이 없어 문서에만 적음).
  ⋯ 메뉴 맨 위에도 `명령 팔레트...`(`Tag="global"`)를 두었다.
- **퍼스펙티브 규칙**: ⋯ 메뉴 `Tag="global"` 항목에 해당하는 명령은 `Global`, 나머지(활성 폴더 패널·도킹 영역 대상)는 `Pane`으로 등록.
  플러그인 퍼스펙티브가 보이는 동안 `Pane` 명령은 목록에 남기되 흐리게 끄고, 고르면 이유("파일 화면으로 전환한 뒤 실행")를 상태 줄에 보인다. 이때는 `퍼스펙티브: 파일 화면으로` 명령이 추가된다.
  사용자 명령은 치환자를 쓰거나 작업 폴더를 비웠거나(= `{path}`) 경로 열기(→ 폴더 패널·뷰어 탭)면 `Pane`과 같이 끈다.
- **검색·순서**(`Services/CommandPalette.cs` `CommandPaletteFilter`): 검색어를 공백으로 나눈 낱말이 모두 맞아야 남는다. 낱말마다 제목 시작 100 > 제목 단어 시작 80 > 제목 포함 60 > 분류·키워드 포함 40 > 제목 글자 순서 일치 20.
  영문 키워드(`git`, `theme`, `open`, `settings` …)를 명령마다 넣어 영어로도 찾는다. 같은 점수면 최근에 쓴 명령, 그다음 원래 순서. 검색어가 없으면 최근 명령이 위. 꺼진 명령은 맨 아래.
  한글 초성 검색은 넣지 않았다(다음 단계 후보).
- **즐겨찾기 항목**(2026-12-09 추가, `*`에서만 보임): 즐겨찾기 그룹의 폴더·파일마다 `폴더 이동: <이름>`/`파일 열기: <이름>`(ID `favorite:<경로>`). 팔레트를 열 때 `FavoritesService.Load()`로 읽고, 실행 시 존재를 확인한 뒤 `FavoritesPanel_NavigateRequested`(패널 더블클릭과 같은 경로)로 연다.
  존재 확인을 열 때 하지 않은 이유: 끊긴 네트워크 경로가 있으면 팔레트 열기가 멈출 수 있음. 특수 항목(디스크 사용량)은 기존 명령과 겹쳐 뺐다.
- **모드 접두사**(2026-12-09 추가, `CommandPaletteFilter.ParseMode`): 검색어 맨 앞(앞 공백 무시)만 본다. 낱말 중간의 `@`·`*`는 보통 글자.
  - `*` 즐겨찾기(ID `favorite:`)만. `* 문서`처럼 뒤를 낱말로 거른다.
  - 접두사 없음: **명령만**(즐겨찾기·폴더 항목은 빠짐). 한때 `>`(명령만)를 두었으나, 기본을 명령만으로 바꾸면서 `>`는 뺐다(사용자 결정). `>`는 이제 보통 글자다.
  - `@이름` 활성 폴더 항목만: 팔레트에서 **`@`를 처음 칠 때** 활성 패널에 지금 보이는 항목(`FolderBrowser.CurrentItems` — 목록 뷰 필터 적용 후)으로 ID `item:<경로>` 명령을 만든다(`CommandPaletteWindow`의 지연 제공 함수 → `MainWindow.BuildFolderItemCommands`). 이 항목은 `@`에서만 보인다.
    파일은 최근 수정일 기준 **10개**(`CommandPaletteFilter.SelectFolderItems`, `MaxFolderItemFiles`, 최신 순)만, 폴더는 모두(파일 다음, 패널 순서). 검색어를 쳐도 이 범위 안에서만 거른다 — 오래된 파일은 `@`로 찾을 수 없다(사용자 결정, 파일 찾기 Ctrl+F로 찾음). 수정일은 패널이 폴더를 읽을 때 이미 가진 값이라 디스크를 다시 읽지 않는다.
    고르면 `pane.SelectAndScrollTo`로 패널에서 선택만 한다(실행하지 않음 — exe·스크립트를 Enter 한 번으로 실행하지 않게). 폴더마다 다르므로 최근 기록에 남기지 않는다. 퍼스펙티브 중에는 끈다.
    처음 안은 하위 폴더까지 디스크를 훑는 비동기 찾기였으나, 느린 폴더·네트워크에서 멈출 수 있고 파일 찾기(Ctrl+F)와 겹쳐 사용자 결정으로 "현재 활성 폴더만" 거르는 필터로 바꿨다. 디스크를 다시 읽지 않으므로 패널 목록과 같고, zip 안 패널도 그대로 동작한다.
  - 입력 힌트: `* 즐겨찾기 · @ 현재 폴더`. 테스트: `CommandPaletteTests.StarPrefix_ShowsOnlyFavorites`, `ParseMode_ReadsLeadingPrefixOnly`, `Prefixes_FilterTheSameList_FolderItemsOnlyUnderAt`, `SelectFolderItems_RecentFilesFirst_CappedAtTen_AllFolders`.
  - 속도(Linux, 필터 계산만 측정): 폴더 항목을 팔레트에 모두 넣으면 5만 개 이상에서 `@` 글자마다 50~80ms(정렬·목록 할당이 대부분). 파일 10개 제한 후 0.03ms. `@`를 쓰지 않는 평소 열기는 패널 목록을 훑지 않는다.
    하위 폴더가 수만 개인 폴더에서는 폴더 수만큼 비용이 남는다(드묾 — 체감되면 결과 수 상한을 검토). 디바운스·백그라운드 필터는 지연·경쟁 처리 부담 때문에 넣지 않았다. 소문자 캐시는 측정상 이득이 일정하지 않아 넣지 않았다.
- **최근 명령**: `command-history.txt`(한 줄에 명령 ID, 최근 것이 위, 30개). 동적 명령 ID는 `plugin:<id>`·`theme:<이름>`·`user:<id>`.
  최근 기록은 설정이 아니라 순서 힌트라 읽기·쓰기 실패가 명령 실행을 막지 않게 하고 원인은 `Debug.WriteLine`에 남긴다(빈 catch 아님). 쓰기는 `SettingsFile.WriteAllText`.
- **팔레트 창**(`CommandPaletteWindow`): 테두리 없는 비모달 창, 소유 창 위쪽 가운데(DPI 변환 고려). 창 밖 클릭(비활성화)·Esc·Ctrl+Shift+P로 닫힘.
  고른 명령은 **창이 닫힌 뒤** `Dispatcher.BeginInvoke(Input)`로 실행 — 대화상자를 여는 명령의 소유자가 메인 창이 되고, 폴더 패널 포커스가 돌아온 뒤 실행된다.
  색은 모두 `DynamicResource` 테마 키(SurfaceBackground·ControlBackground·PrimaryText·SecondaryText·DisabledTextBrush·AccentBrush·SelectionBrush·RowHoverBrush·BorderBrush)만 쓴다.
- **사용자 명령**(`Services/UserCommands.cs`): 설정 > `명령 팔레트` 탭(`SettingsWindow.UserCommands.cs`)에서 등록·편집·삭제·순서 변경. 팔레트의 `설정: 사용자 명령 추가·편집…`이 이 탭을 연다.
  - 형식(`%LOCALAPPDATA%\Folderss\user-commands.json`):
    ```json
    { "version": 1, "commands": [
      { "id": "…", "name": "VS Code로 폴더 열기", "kind": "run",
        "target": "%LOCALAPPDATA%\\Programs\\Microsoft VS Code\\Code.exe", "arguments": "\"{path}\"", "workingDirectory": "" },
      { "id": "…", "name": "작업 폴더", "kind": "open", "target": "D:\\work", "arguments": "", "workingDirectory": "" } ] }
    ```
  - `run`: 셸 실행(`UseShellExecute = true` — .exe·.bat·문서·URL). 작업 폴더를 비우면 활성 패널의 실제 폴더(`FileSystemPath`). `open`: 파일 → 뷰어 탭, 폴더 → 새 폴더 패널(`OpenExternalPaths`, Ctrl+O와 같은 규칙), `http(s)://` → 브라우저.
  - 치환자: `{path}` 활성 패널 폴더, `{other}` 반대편 패널 폴더, `{file}` 첫 선택 항목, `{name}` 그 이름, `{files}` 선택 모두(각각 따옴표). `{files}` 말고는 따옴표를 붙이지 않는다(사용자가 `"{file}"`처럼 감쌈 — 따옴표를 자동으로 붙이면 `--x={file}` 같은 인수를 만들 수 없음).
    환경 변수(`%VAR%`)는 템플릿에서만 먼저 펼친다(치환된 파일 이름 속 `%`는 펼치지 않음). 필요한 값(선택·반대편 패널)이 없으면 실행하지 않고 알린다. zip 안 항목은 실제 파일이 아니므로 선택으로 넘기지 않는다.
  - 저장: 설정 창 `Save_Click`/`적용`의 `TrySave("사용자 명령", "user-commands.json", …)`. 목록을 **바꿨을 때만** 쓴다 — 파일을 읽지 못했으면(깨진 JSON) 탭에 원인을 보이고, 손대지 않으면 덮어쓰지 않는다.
    쓰기는 `SettingsFile.WriteAllText`(임시 파일 후 교체), 예외는 삼키지 않는다.
  - 팔레트에서 바로 추가하는 입력 흐름은 만들지 않고 설정 탭으로 보냈다(편집·삭제·순서와 한 곳에서 관리, 설정 저장 실패 보고 경로 재사용).
- **플러그인 계약은 바꾸지 않았다.** 플러그인 열기는 본체의 `PluginManager.ListInstalled` + `RunPlugin`(⋯ 메뉴 > 플러그인과 같은 경로)만 쓴다.
  플러그인이 팔레트에 자기 명령을 등록하는 API는 계약 추가가 필요해 이번 범위에서 뺐다(다음 단계 후보).

## 넣은 기본 명령

| 분류 | 명령 | 연결한 기존 동작 | 퍼스펙티브 중 |
|---|---|---|---|
| 열기 | 파일 열기… (Ctrl+O) | `OpenExternalFileWithDialog` | 사용 |
| 열기 | 경로 열기… | `OpenExternalPathWithPrompt` | 사용 |
| 열기 | 탐색기로 열기… (기존 파일 분류 `탐색기로 열기`와 합침, id `file.openInExplorer` 유지) | `OpenExternalPathInExplorerWithPrompt` | 사용 |
| 패널 | 새 패널 추가 (홈 폴더) | `AddFolderPanel(홈)` = `+ 새 패널` 클릭 | 끔 |
| 패널 | 폴더 패널 추가… (Ctrl+T) | `AddFolderPanel_Click` | 끔 |
| 찾기 | 파일 찾기 (Ctrl+F) | `ShowSearchPanel` | 끔 |
| 플러그인 | `<이름> 열기` / `(열림 — 전환)` — 설치된 플러그인마다 | `RunPlugin` | 사용 |
| 파일 | 새 폴더, 새 파일, 이름 변경, 반대편 패널로 복사/이동, 실행 취소 (파일 작업), 사용 중인 프로세스 확인…, 압축 풀기…, zip으로 압축… | ⋯ 메뉴 핸들러 | 끔 |
| 파일 | 파일 작업 진행 창 | `ShowFileJobsWindow` | 사용 |
| 즐겨찾기 | 즐겨찾기에 추가 (현재 폴더 또는 선택한 파일) | `FavoritesPanel_AddCurrentRequested` | 끔 |
| 즐겨찾기 | `폴더 이동: <이름>` / `파일 열기: <이름>` — 즐겨찾기 항목마다(특수 항목 제외, ID `favorite:<경로>`) | `FavoritesPanel_NavigateRequested`(패널 더블클릭과 동일) | 끔 |
| 도구 | 두 파일 비교…, 폴더 비교…, Git 저장소… | ⋯ 메뉴 핸들러 | 끔 |
| 도구 | 화면 캡쳐… | `ScreenCapture_Click` | 사용 |
| 패널 | 왼쪽/오른쪽 패널로 전환, 패널 최대화 토글, 뒤로, 앞으로, 상위 폴더, 새로 고침 | 단축키 핸들러 | 끔 |
| 보기 | 트리뷰 표시 전환, 즐겨찾기 표시, 콘솔, 디스크 사용량 보기, 디스크 사용량 미니 패널, 기본 도킹 배치로 초기화, 크래시 정보… | ⋯ > 보기 | 끔 |
| 퍼스펙티브 | 다음 퍼스펙티브 (Ctrl+F8), 파일 화면으로(퍼스펙티브 중에만) | `ShowNextPerspective` / `ShowFilePerspective` | 사용 |
| 테마 | 테마마다 `<표시 이름>` (현재 테마는 `(현재)`) | `ApplyTheme` | 사용 |
| 설정 | 설정 열기, 단축키 설정, 사용자 명령 추가·편집…, 플러그인 관리… | `OpenSettings(탭)` | 사용 |
| Folderss | Folderss 정보, 업데이트 확인, 종료 | ⋯ 메뉴 핸들러 | 사용 |
| 사용자 | 사용자가 등록한 명령 | `RunUserCommand` | 패널 값을 쓰면 끔 |

### 이슈의 "추가 제안 명령" 정리

- 구현(기존 기능 연결): 위 표의 패널 전환·최대화·탐색 이동, 즐겨찾기 추가, 비교·Git·캡쳐, 테마 전환, 설정 탭 바로 열기, 실행 취소, 퍼스펙티브 전환, 도킹 배치 초기화 등.
- 보류(일부러 뺀 것):
  - `휴지통으로 이동`/영구 삭제 — Enter 한 번으로 지우는 경로를 늘리지 않으려고 뺐다(Delete 키·⋯ 메뉴로 충분).
  - `경로 복사` — 지금 동작이 포커스(트리/목록)에 따라 달라 팔레트에서 부르면 대상이 모호하다. ⋯ 메뉴 `경로 복사 ▸`(형식 선택)를 그대로 쓴다.
  - `다음으로 열기`(열기 프로그램) — 선택 파일에 따라 하위 항목이 바뀌는 메뉴라 팔레트 항목으로 옮기지 않았다. 사용자 명령으로 대신할 수 있다.
- 제안(기능이 아직 없어 넣지 않음): 현재 탭(패널) 닫기(`Ctrl+W`), 경로 입력란 포커스(`Ctrl+L`), 숨김 파일 표시 전환, 전체 선택, 다시 실행(`Ctrl+Y`), 최근 연 파일·폴더 목록, 플러그인이 팔레트에 명령을 등록하는 API(계약 추가 필요), 한글 초성 검색.

## 구현

- `Folderss/Services/CommandPalette.cs` — `PaletteCommand`, `CommandPaletteFilter`, `CommandHistory` (순수 로직)
- `Folderss/Services/UserCommands.cs` — `UserCommand`, `UserCommandStore`, `UserCommandContext`, `UserCommandExpander` (순수 로직)
- `Folderss/CommandPaletteWindow.xaml/.cs` — 팔레트 창
- `Folderss/MainWindow.CommandPalette.cs` — (partial) 명령 목록, 최근 기록, 사용자 명령 실행
- `Folderss/MainWindow.xaml.cs` — `Window_PreviewKeyDown`에 `CommandPalette`
- `Folderss/MainWindow.xaml` — ⋯ 메뉴 맨 위 `명령 팔레트...`(`Tag="global"`, `InputGestureText="Ctrl+Shift+P"`)
- `Folderss/Services/KeyBindingService.cs` — `CommandPalette` 기본 `Ctrl+Shift+P`, 새 명령 기본 키 충돌 시 비우기
- `Folderss/SettingsWindow.xaml` / `.xaml.cs` / `SettingsWindow.UserCommands.cs` — `명령 팔레트` 탭, `TrySave("사용자 명령", …)`
- `tests/Folderss.SearchTests/CommandPaletteTests.cs` (+ csproj 소스 링크 2개)
- 문서: `README.md`(기능·명령 팔레트 절·설정 파일 표·단축키 표·아키텍처 요약), `docs/keyboard-shortcuts.md`, `docs/architecture.md`

## 검증

- `dotnet build .\Folderss.sln -c Debug` — 결과는 아래 "빌드·테스트 기록"
- `dotnet test tests/Folderss.SearchTests` — 결과는 아래 "빌드·테스트 기록"
- 수동 확인 필요(실행 확인 안 함):
  - Ctrl+Shift+P로 열림/닫힘, 위치(최대화·여러 모니터·DPI 배율), 창 밖 클릭으로 닫힘, ↑↓·PageUp/Down·Enter·Esc, 마우스 클릭 실행
  - 여러 테마(밝은 Light·GitHub / 어두운 Black·Dracula 등)에서 선택 줄·꺼진 항목·`최근` 표시가 읽히는지
  - 대화상자를 여는 명령(파일 열기·새 폴더·이름 변경·설정)이 메인 창 소유로 뜨고, 폴더 패널 대상 명령이 팔레트를 열기 전 활성 패널에 적용되는지
  - 플러그인 퍼스펙티브 중: 팔레트가 열리고 패널 명령이 꺼져 있는지, 플러그인·테마·설정 명령은 되는지
  - Monaco·Markdown(WebView2) 뷰어, 콘솔, Text 편집기에 포커스가 있을 때 Ctrl+Shift+P가 팔레트를 여는지(WebView2가 키를 WPF로 넘기는지)
  - 설정 > 명령 팔레트: 추가·편집·삭제·위로/아래로 → 저장 → 팔레트에 나오고 실행되는지, 치환자 값, 선택 없음 안내, 깨진 user-commands.json 안내
  - 예전 keybindings.xml에 Ctrl+Shift+P를 다른 명령에 지정한 경우 새 명령 키가 비어 있는지

## 빌드·테스트 기록

- `dotnet build .\Folderss.sln -c Debug` — 경고 0개, 오류 0개 (Exit 0)
- `dotnet test tests/Folderss.SearchTests` — 통과 1248, 건너뜀 5, 실패 0 (`CommandPaletteTests` 21개 포함, 필터 실행 21/21 통과)
- 앱 실행 8초 — 시작 크래시 없음(⋯ 메뉴 XAML 변경 확인). 이 환경에서는 창 전경 전환·키 입력 보내기가 막혀 Ctrl+Shift+P 조작은 확인하지 못했다.
- STA 스크립트로 `CommandPaletteWindow`(명령 2개, XAML 읽기·목록 채우기)와 `SettingsWindow`(`SelectTab("Commands")` → `CommandsPanel` 보임) 생성 확인
- 플러그인 계약·`samples/HelloPlugin` 변경 없음
