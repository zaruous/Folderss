# 폴더 패널 밖 파일·폴더 바로 열기 (`+ 새 패널` ▾ 메뉴)

- 상태: Done (v1.9.5, 사용자 확인 완료)
- 요청일: 2026-12-05

## 요구사항

`+ 새 패널` 탭은 누르면 탭만 추가된다. 폴더 패널이 보고 있는 범위 밖의 파일을 이 프로그램 뷰어로 열려면
새 패널 추가 → 해당 폴더까지 이동 → 파일 더블클릭 순서를 거쳐야 해서 번거롭다. 바깥 파일·폴더를 바로 여는 길을 만든다.

## 설계·결정

- 프로젝트 규칙("버튼은 기본 동작을 바로, 옵션은 ▾에서만")에 맞춰 `+ 새 패널` 탭 본문 클릭은 **기존 동작 그대로**(홈 폴더로 새 패널) 두고,
  탭 오른쪽에 `▾`를 붙여 그 부분을 누르거나 탭을 우클릭할 때만 여는 방법 메뉴를 띄운다.
  - 메뉴: `새 폴더 패널 (홈 폴더)` / `폴더 열기…`(Ctrl+T와 같은 폴더 선택 대화상자) / `파일 열기…`(Ctrl+O) / `경로 열기…`.
  - `+ 새 패널` 탭 우클릭은 원래 닫기·잠금 같은 쓸모없는(모두 꺼진) 메뉴였으므로 같은 메뉴로 바꿨다.
- 여는 규칙 하나로 통일(`OpenExternalPaths`): **파일 → 뷰어 탭(`OpenViewerTab`), 폴더 → 새 폴더 패널(`AddFolderPanel`)**.
  이미 열린 탭이 있으면 기존 함수들이 그 탭을 활성화한다. 뷰어로 못 여는 파일은 `OpenViewerTab`의 기존 처리대로 연결 프로그램.
- `파일 열기…`는 여러 파일 선택을 허용하고 시작 폴더는 활성 패널의 실제 폴더(`FileSystemPath`, zip 안이면 zip이 있는 폴더).
- `경로 열기…`는 `PromptWindow`를 재사용. 클립보드에 파일 목록 또는 **존재하는** 경로 글자가 있으면 입력란에 미리 채운다.
  입력 정리(`Services/ExternalPathInput`): 첫 비어 있지 않은 줄, 감싼 큰따옴표(탐색기 "경로로 복사"), 환경 변수, `file:///` URI, 끝 구분자. 상대 경로·URL은 거부.
- **끌어다 놓기는 문서 영역에서 다른 컨트롤이 처리하지 않은 놓기**를 연다(탭 머리, 탭 줄 빈 곳, 문서 영역의 빈 흰 곳). 처음에는 탭 머리만 받았으나
  사용자가 빈 흰 영역에 놓았을 때 열리지 않아 넓혔다. 제외: 폴더 패널 안쪽 전체(파일 목록 놓기 = 복사·이동, 경로창·트리 등도 열기로 오인하지 않게),
  즐겨찾기·검색 같은 앵커러블 도구 패널. 블록 편집기 등 자기 놓기 처리가 있는 곳은 Handled라 여기까지 오지 않는다. WebView2 뷰어 본문은 WebView가 놓기를 가져가므로 대상 아님.
  놓기 처리 안에서 바로 탭을 열지 않고 `Dispatcher.BeginInvoke`로 끌기가 끝난 뒤 연다(탐색기 끌기 원본이 붙잡히지 않게).
- 플러그인 퍼스펙티브가 보이는 동안에는 탭 줄 놓기를 받지 않는다. ⋯ 메뉴의 `파일 열기...`·`경로 열기...`는 활성 패널과 무관하므로 `Tag="global"`.
- 단축키 `OpenFile`(Ctrl+O)은 `KeyBindingService`에 등록해 설정 창에서 바꿀 수 있다. 뷰어 단축키(`TryHandleActiveViewerShortcut`) 뒤에 검사하므로 뷰어가 Ctrl+O를 쓰면 그쪽이 우선.

다음 단계(이번 범위 아님): 최근 연 바깥 항목 목록, 명령줄 인자/연결 프로그램(단일 인스턴스로 넘기기), 경로창(`PathBox`)에 파일 경로 입력 시 열기.

## 구현

- `Folderss/Services/ExternalPathInput.cs` — `Normalize`·`Classify`·`SuggestFromText`·`CleanDropped` (순수 로직)
- `Folderss/MainWindow.OpenExternal.cs` — (partial) ▾/우클릭 메뉴, 파일 열기 대화상자, 경로 열기, `OpenExternalPaths`, `DockManager_DragOver`/`Drop`(`IsOpenDropTarget`)
- `Folderss/MainWindow.xaml` — ⋯ 메뉴 `파일 열기...`(Ctrl+O)·`경로 열기...`, `DockManager` `AllowDrop`·`DragOver`·`Drop`
- `Folderss/MainWindow.xaml.cs` — `Window_PreviewKeyDown`에 `OpenFile`, `+ 새 패널` 좌클릭에서 ▾ 영역 분기, 우클릭 메뉴 분기
- `Folderss/Themes/Controls.xaml` — `LayoutDocumentTabItem` 템플릿에 `PART_AddPanelMenuArrow`(`ContentId == add-folder-panel`일 때만 보임)
- `Folderss/Services/KeyBindingService.cs` — `OpenFile` 기본 `Ctrl+O`
- `tests/Folderss.SearchTests/ExternalPathInputTests.cs` (+ csproj 소스 링크)
- 문서: `README.md`, `docs/architecture.md`, `docs/keyboard-shortcuts.md`

## 검증

- `dotnet build .\Folderss.sln -c Debug` — 오류 0개
- `dotnet test tests/Folderss.SearchTests` — 통과 1228, 건너뜀 4, 실패 0 (`ExternalPathInputTests` 12개 포함)
- 앱 실행 8초 — 시작 크래시 없음(탭 템플릿 변경 확인)
- 수동 확인 필요: ▾ 표시·클릭 메뉴, 탭 우클릭 메뉴, Ctrl+O, 경로 열기(클립보드 채움), 탐색기 → 탭 머리·탭 줄 빈 곳·문서 빈 영역 끌어다 놓기(파일/폴더/여러 개), 폴더 패널 안 놓기가 기존대로 복사·이동인지, 즐겨찾기 패널 놓기가 열리지 않는지
- 2차 수정(놓기 범위 확장) 후 컴파일 통과. 실행 중 인스턴스가 exe를 잠가 bin 복사 단계만 실패 → 앱 종료 후 다시 빌드 필요
