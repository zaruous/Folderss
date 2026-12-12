# 경로 열기 — 탐색기로 이동 (기존 `탐색기로 열기`와 합침)

- 상태: Ready for Verification
- 요청일: 2026-12-12

## 요구사항

`경로 열기…`는 이 프로그램(뷰어 탭·새 폴더 패널)으로만 연다. 입력한 경로를 Windows 탐색기로 열어 실제 그 디렉터리로 이동하는 방법도 필요하다.
탐색기 쪽은 "경로 지정 → `이동` 버튼" 형태로. 이어서 기존 ⋯ 메뉴 `탐색기로 열기`(활성 패널 선택/현재 폴더를 바로 엶)와 하나로 합치기로 함.

## 설계·결정

- 기존 `경로 열기…`(확인 = 이 프로그램에서 열기)는 그대로 두고, 같은 대화상자에 `탐색기로 이동` 버튼을 더했다.
- **`탐색기로 열기…` 하나로 합침**: 제목 `탐색기로 열기`, 기본 버튼(Enter) `이동`, 다른 버튼 `이 프로그램에서 열기`.
  - 입력란 초기값: 활성 패널의 선택 항목 → 없으면 현재 폴더 → zip 안이면 zip 파일(기존 `OpenInExplorer_Click` 규칙). 퍼스펙티브 중이거나 경로가 없으면 클립보드 경로.
  - 그래서 예전 한 번 클릭 동작은 "메뉴 → Enter"가 된다(사용자 요청에 따른 의도된 변경).
  - ⋯ 메뉴 항목은 `탐색기로 열기...`(`Tag="global"`, 퍼스펙티브 중에도 경로 입력으로 쓸 수 있게), 별도로 넣었던 `탐색기에서 경로 열기...`는 제거.
  - 명령 팔레트: id `file.openInExplorer`는 최근 사용 기록이 이어지도록 유지하고 `Global`·`열기` 분류로 옮김.
  - `+ 새 패널` ▾ 메뉴에도 `탐색기로 열기…`.
  - 문서 탭 우클릭 `탐색기로 열기`, 즐겨찾기 패널 `탐색기로 열기`는 대상이 정해져 있어 바로 여는 동작 그대로.
- 탐색기 동작: 폴더 → `explorer.exe "폴더"`(그 폴더 안으로 이동), 파일 → `explorer.exe /select,"파일"`.
- `PromptWindow`에 `SetOkText`·`AddAlternateButton`/`AlternateChosen`을 더했다(기존 호출부 영향 없음).

## 구현

- `Folderss/PromptWindow.cs` — 확인 버튼 이름 변경, 다른 동작 버튼
- `Folderss/MainWindow.OpenExternal.cs` — `OpenExternalPathWithPrompt(bool inExplorer)`, `OpenExternalPathInExplorerWithPrompt`, `GetActivePaneExplorerTarget`, `OpenExternalPathInExplorer`, ▾ 메뉴 항목
- `Folderss/MainWindow.xaml.cs` — `OpenInExplorer_Click`이 합친 대화상자를 연다
- `Folderss/MainWindow.xaml` — ⋯ 메뉴 `탐색기로 열기...`
- `Folderss/MainWindow.CommandPalette.cs` — `file.openInExplorer` 하나
- `README.md`, `docs/items/command-palette.md`

## 검증

- `dotnet build .\Folderss.sln -c Debug` — 오류 0개
- 수동 확인 필요: ⋯ 메뉴/▾ 메뉴/명령 팔레트 `탐색기로 열기…` → 입력란에 선택 항목·현재 폴더가 채워지는지, `이동`(Enter)으로 폴더 이동·파일 선택 창이 열리는지,
  zip 안에서 zip 파일이 채워지는지, `경로 열기…`의 `탐색기로 이동` 버튼, 없는 경로 경고
