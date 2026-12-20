# Folderss — Claude 개발 가이드

## 프로젝트 개요

Windows WPF 듀얼 패널 파일 관리자. .NET 8 (`net8.0-windows`), AvalonDock 4.74.

**빌드**
```powershell
dotnet build .\Folderss.sln -c Debug
```
(SDK 스타일 프로젝트이므로 VS2022 `MSBuild.exe` 직접 실행은 `Microsoft.NET.Sdk` 리졸버 오류가 날 수 있음 — `dotnet build` 사용)

**테마 저장 경로**: `%LOCALAPPDATA%\Folderss\theme.txt`  
**세션/레이아웃**: `%LOCALAPPDATA%\Folderss\session.xml`, `dock-layout.xml`

---

## 작업 원칙

### 작업 전 반드시 확인
- `docs/architecture.md` — 연관 파일 목록과 확장 포인트
- `docs/items/` — 관련 아이템 문서(최근 변경·결정 사항·검증 결과)

### 작업 후 반드시 수행
1. 빌드 성공 확인 (`Exit: 0`)
2. 아래 체크리스트 해당 항목 통과
3. `docs/items/<작업>.md`에 작업 기록(구현·결정·검증) 추가
4. README.md 관련 섹션 업데이트 (기능 추가/변경 시)

---

## 기능별 수정 체크리스트

### 테마 추가 시
테마 목록(메뉴·설정 창)과 뷰어 색은 시작할 때 `Themes/`(빌드 포함)와 실행 폴더 `Themes\`(외부)에서 자동으로 만들어진다(`ThemeManager.Themes`, `Viewers/ViewerTheme`). 코드 수정은 필요 없다.
외부 테마는 `ThemeFileValidator` 허용 요소(ResourceDictionary·Color·SolidColorBrush·FontFamily·sys:String·sys:Int32, `{StaticResource}`, `{x:Static SystemColors.…}`)만 쓸 수 있으므로, 기본 테마에도 다른 요소를 넣지 않는다(넣으면 `ThemeFileTests`가 실패).
- [ ] `Themes/<이름>.xaml` — 기존 테마(예: `Black.xaml`)를 복사해 색만 바꾼다. 같은 키를 모두 정의해야 함
- [ ] 같은 파일 맨 위 `ThemeName`(저장·플러그인에 쓰는 이름, 파일 이름과 같게), `ThemeDisplayName`(메뉴 표시 이름), `ThemeOrder`(목록 순서) 지정 — 생략하면 파일 이름(소문자)·맨 뒤
- [ ] `dotnet test tests/Folderss.SearchTests --filter ThemeFileTests` — 빠진 키·중복 이름 검사
- [ ] `README.md` — 테마 섹션, `docs/plugin-development.md` — `GetAppSettings()` `theme` 기본 제공 값 목록 업데이트

### 단축키 추가 시
- [ ] `Services/KeybindingManager.cs` — 기본 매핑 등록
- [ ] `MainWindow.xaml.cs` — `Window_KeyDown` 핸들러에 `kb.Matches(e, "키명")` 추가
- [ ] `MainWindow.xaml` — 메뉴 `InputGestureText` 업데이트 (해당 메뉴 있으면)
- [ ] `SettingsWindow.xaml.cs` — 설정 창에서 키 표시 이름 등록 (필요 시)
- [ ] `README.md` — 단축키 표 업데이트
- [ ] `docs/keyboard-shortcuts.md` — 사용자 정의 단축키 표(CommandId·표시 이름·처리 위치)와 "미구현 제안" 표 정리

### 설정 항목 추가 시
- [ ] `SettingsWindow.xaml` — UI 컨트롤 추가
- [ ] `SettingsWindow.xaml.cs` — 초기화 및 저장 로직 추가. 저장은 `Save_Click`의 `TrySave(...)` 목록에 등록해 실패가 `설정 저장 실패` 메시지에 모이게 함
- [ ] 설정 저장 서비스(해당 서비스) 업데이트. 파일 쓰기는 `SettingsFile.Write`/`WriteAllText`(임시 파일 후 교체)를 쓰고, 예외를 빈 `catch { }`로 삼키지 말고 던져야 함 (다른 PC에서 권한·보안 프로그램 문제로 저장이 안 될 때 원인 파악 불가)

### 뷰어 추가 시
- [ ] `Viewers/<Name>Viewer.xaml/.cs` — `IFileViewer` 구현 (WebView2 기반은 `TextViewer` 참고)
- [ ] `.csproj` — SDK 스타일이라 `.cs`/`.xaml`은 자동 포함(따로 항목 추가 불필요)
- [ ] `Services/ViewerConfigService.cs` — `"builtin:<name>"` 상수, `Resolve()` switch 케이스, `GetViewerKeys()` 목록(설정 창 `NewViewerCombo`가 이 목록에 바인딩됨)
- [ ] `ViewerConfigService.GetDisplayName()`에 표시 이름 추가 — 설정 창(`ToViewerDisplayName`)과 파일 패널 우클릭 "뷰어 설정" 하위 메뉴(`FolderBrowser.ViewerMenu.cs`, `GetViewerKeys()` 순서)가 함께 쓴다
- [ ] `tests/Folderss.SearchTests/ViewerStubs.cs` — 새 뷰어 타입의 빈 스텁 추가(없으면 `ViewerConfigService` 소스 링크가 테스트 프로젝트에서 컴파일 안 됨)
- [ ] `Viewers/Resources/` — HTML/JS/CSS 리소스 추가 시 `.csproj` `<Content>` 항목도 추가
- [ ] `docs/architecture.md` — 뷰어 목록 업데이트

### Monaco 언어·예외 추가 / Monaco 업그레이드 시 (#82)
언어는 편집기 안(`monaco-app.html` `detectLanguage`)이 `monaco.languages.getLanguages()`로 고르고, C#은 강제 언어(파일별 선택 → 사용자 연결 → 예외 사전)만 넘긴다.
- [ ] Monaco 기본과 다르게 열어야 하는 확장자만 `Services/MonacoLanguages.cs` `ExceptionOverrides`에 추가(등록 정보로 이미 맞는 것은 넣지 않음)
- [ ] 새 언어를 JS로 등록하면(`monaco-jsonl.js`처럼) `MonacoLanguages.LanguageTable`에도 같은 순서로 추가 — 설정 창 언어 목록·테스트가 이 표를 쓴다
- [ ] 언어 고르는 규칙을 바꾸면 `detectLanguage`(JS)와 `MonacoLanguages.MatchRegistry`(C#)를 함께 고친다
- [ ] `dotnet test tests/Folderss.SearchTests --filter MonacoLanguageTests` — 번들 등록 파일과 정적 표 비교(Monaco 업그레이드 후 실패하면 표 재생성, `docs/items/monaco-language.md`)
- [ ] `TextViewer.ExtToLanguage`는 highlight.js 이름이라 따로 관리한다

### 새 서비스/컨트롤 추가 시
- [ ] `docs/architecture.md` — 서비스·컨트롤 목록 업데이트
- [ ] `README.md` — 아키텍처 요약 업데이트

### 메인 패널 파일 작업 추가·변경 시
- [ ] 복사·이동·삭제는 `MainWindow.QueueFileTransfer`/`QueueFileDelete`(`MainWindow.FileJobs.cs`)로 대기열에 넣는다. UI 스레드에서 `FileOperationService`를 직접 부르면 진행률·취소·실행 취소(Ctrl+Z) 이력에서 빠지고 큰 작업에서 화면이 멈춘다
- [ ] 이름 변경·새 폴더·새 파일 같은 즉시 작업은 `RenameRecorded`/`CreateFolderRecorded`/`CreateFileRecorded`(→ `FileJobQueue`)로 실행해 이력에 남긴다
- [ ] 새 종류를 실행 취소하려면 `JournalOperationKind` 끝에 값을 더하고 `FileOperationJournal.ItemProblems`·`Revert`, `FileJobQueue.DescribeOperation`·`DescribeUndoStep`, `FileJobQueueTests`를 함께 고친다
- [ ] 폴더 비교 창 작업은 비교 창 이력(`compare-history`)에, 메인 패널 작업은 `file-history`에 — 두 이력을 섞지 않는다
- [ ] 문서와 함께 움직여야 하는 동반 파일(블록 편집기 사이드카 `X.md.meta.json`)은 `FileJobQueue.Run`/`Rename`의 `BlockSidecarFiles` 처리를 거친다. 새 실행 경로를 만들면 같은 짝짓기를 적용하고 `FileJobQueueSidecarTests`에 경우를 더한다(`docs/items/block-sidecar-file-ops.md`)

### 플러그인 계약 변경 시
- [ ] `Folderss.PluginContract/PluginContracts.cs` — 기존 멤버 삭제·시그니처 변경은 이미 배포된 플러그인을 깨뜨린다. 추가 위주로 하고, 깨지는 변경이면 계약 `<Version>` 주 버전을 올린다
- [ ] 추가 변경은 계약 csproj `<Version>` 부 버전만 올리고 `<AssemblyVersion>`은 주 버전(`1.0.0.0`)에 그대로 둔다 — 올리면 새 계약으로 빌드한 플러그인이 구버전 본체에서 로드되지 않는다(`Contract_AssemblyVersion_StaysOnMajor`)
- [ ] `IPluginManager`에 멤버를 더하지 않는다 — 플러그인 저장소의 UI 테스트 가짜 호스트(`PluginUnderTest`)가 직접 구현해서 깨진다. 새 기능은 별도 인터페이스(예: `IHostSettingsEvents`)로 두고 `PluginHost`가 함께 구현한다. 값만 늘리면 되면 `GetAppSettings` 키로 추가한다
- [ ] `GetAppSettings` 키를 추가하면 `docs/plugin-development.md` 키 표에 `(1.x~)` 추가 버전을 적는다(플러그인은 키가 없으면 구버전 본체로 본다)
- [ ] `Services/PluginManager.cs` — `PluginHost`(IPluginManager 구현) 갱신
- [ ] `samples/HelloPlugin` — 예제가 계속 빌드되는지 확인 (`dotnet build samples/HelloPlugin`)
- [ ] 플러그인에 보여 줄 본체 설정 키를 추가·변경하면 `Services/PluginAppSettings.cs`, 계약 `GetAppSettings` 주석, `PluginSessionTests.AppSettings_ExposesDocumentedKeysOnly`를 함께 고친다 (키 이름 변경은 깨지는 변경)
- [ ] `README.md` 플러그인 섹션, `docs/architecture.md` PluginManager 절
- [ ] 플러그인 뷰는 팝업 창 또는 메인 창 퍼스펙티브(`MainWindow.Perspectives.cs`, 닫을 때까지 같은 뷰 유지) 어느 쪽에도 들어갈 수 있다 — 두 경로를 함께 확인(`docs/items/plugin-perspective.md`)
- [ ] 플러그인 개발자 문서 `docs/plugin-development.md`(API 표·plugin.json 표·오류 처리 표), 튜토리얼 `docs/plugin-tutorial-order-form.md`의 코드가 계속 빌드되는지

### 태그/릴리스 생성 시
- [ ] `Properties/AssemblyInfo.cs` — `AssemblyVersion`, `AssemblyFileVersion`을 태그 버전에 맞게 갱신
- [ ] 정보 창(`AboutWindow`)이 실제 어셈블리 버전을 표시하는지 확인

---

## 주요 패턴

### 테마 XAML 구조
모든 테마 파일은 아래 키를 동일하게 정의해야 함 (`Black.xaml` 참고):
```
WindowBackground, PanelBackground, SurfaceBackground, ControlBackground
ControlHoverBrush, ControlPressedBrush, BorderBrush
PrimaryText, SecondaryText, DisabledTextBrush
AccentBrush, AccentHoverBrush, SelectionBrush, RowHoverBrush
CompareDifferentBrush, CompareThisOnlyBrush, CompareTypeMismatchBrush, CompareNewerBrush, CompareOlderBrush (폴더 비교 창 행 배경, 반투명)
```
SystemColors 오버라이드 4쌍도 반드시 포함.
밝은/어두운 테마 구분(뷰어 코드 하이라이트·Mermaid·Monaco)은 `PanelBackgroundColor` 밝기로 자동 판단한다.

### AvalonDock 스타일 주의사항
- `Controls.xaml`에서 `{StaticResource}` 참조 시 선언 순서가 중요함.
  앞에 선언된 스타일에서 뒤에 선언된 리소스를 참조할 때는 `{DynamicResource}` 사용.
- `LayoutDocumentTabItem`은 AvalonDock 기본 템플릿이 색상을 하드코딩하므로
  `Style.Resources`가 아닌 완전한 `ControlTemplate`으로만 재정의 가능.
- `+ 새 패널`(`add-folder-panel`) 탭은 폴더 컴포넌트 추가용 고정 탭이므로 항상 같은 문서 탭 영역의 오른쪽 끝에 있어야 함.
  파일/Markdown 링크 클릭으로 뷰어 탭을 추가할 때도 새 탭은 `+ 새 패널` 앞에 삽입하고, 추가 후 `+ 새 패널`을 다시 끝으로 정렬해야 함.
- 닫기 가능한 새 문서 탭(`LayoutDocument`)을 만들면 생성 직후 `ApplyPanelLockState(document)`를 호출해
  저장된 패널 잠금(`PanelLockService`)을 반영해야 한다. 탭 제목을 갱신할 때는 `SetDocumentTitle()`을 써야
  잠금 표시(`🔒 `)가 유지된다. `LayoutContent.Close()`는 `CanClose`를 검사하지 않으므로,
  코드에서 탭을 직접 닫는 경로는 `CanClose`를 먼저 확인해야 잠금이 우회되지 않는다.
- `MainWindow.xaml`의 앵커러블/문서 콘텐츠 구조를 바꾸면(예: 패널을 컨테이너로 감싸기)
  `ResolveDockContent()`, `BuildDefaultDockLayout()`, `CreateFavoritesDock()` 등 코드에서 도킹 콘텐츠를
  할당하는 곳도 반드시 같은 최상위 요소를 사용하도록 갱신해야 함. 불일치 시 자식 요소가 이미 다른
  논리 부모를 가진 상태로 도킹에 붙어 시작 시 `InvalidOperationException` 크래시 발생.

### 선택지가 여러 개인 기능은 대화상자로
- 한 기능에 여러 방식·옵션이 있으면(예: reset soft/mixed/hard, 브랜치 시작점·전환 여부, 체크아웃 방식) 임의로 하나를 고정하지 말고
  **선택 대화상자**로 고르게 한다. 기본값은 가장 안전한 선택으로 두고, 되돌릴 수 없는 선택(데이터 삭제 등)은 경고 문구와 확인 체크를 거치게 한다.
- 자주 쓰는 기능은 기본값을 설정 창에 두고 대화상자에서 그 값으로 시작한다(매번 같은 선택을 반복하지 않게).
- **버튼은 기본 옵션으로 바로 실행하고, 옵션 대화상자는 버튼 옆 `▾`(GitWindow의 `OptionArrowButton` 스타일)를 누를 때만 연다.**
  매번 대화상자를 띄우지 않는다. 처음부터 고를 것이 본질인 기능(reset 모드 등)만 버튼이 곧바로 대화상자를 연다.
- 강제 옵션(`-D`, `--force` 등)은 ▾ 대화상자에서 기본 꺼짐 + 경고 + 확인 체크(`GitForceConfirmDialog`). 원격의 남의 작업을 덮을 수 있는 강제 푸시는 두지 않는다.
- Git 대화상자는 `GitDialogs.cs`의 `GitDialogBase`(테마 색, 버튼, 닫기 전 비동기 검사 `ValidateAsync`)를 상속해 만든다.

### 블록 편집기: Markdown 밖 속성은 사이드카로 (#78)
- 블록 편집기(`builtin:blocks`)에서 Markdown으로 나타낼 수 없는 속성(색·크기·너비 등)을 추가할 때는 Markdown에 HTML·확장 문법을 섞지 않는다.
  `EditorBlock.Attributes`에 키를 두고 문서 옆 사이드카(`문서.md.meta.json`, `Services/BlockSidecar`)로 저장한다.
- 새 키를 쓰면 `BlockSidecarTests`에 왕복(저장 → 다시 읽기 → 같은 블록에 붙음) 테스트를 추가하고, `docs/architecture.md` 블록 편집기 절의 키 목록을 갱신한다.

### 블록 편집기 저장은 최소 변경 (#81)
- 파일 저장은 `BlockEditor.GetMarkdown` → `MarkdownSource.Save`(`Services/BlockMarkdown.Source.cs`): 바뀐 블록만 정규형, 나머지는 원문 줄 그대로. `BlockMarkdown.Serialize`(정규형)를 파일 저장에 직접 쓰지 않는다.
- 새 블록 종류·읽기 규칙을 추가하면 `BlockMarkdown.ParseCore`에서 `Track(블록, 시작 줄, 끝 줄, 열)`로 원문 범위를 기록하고(안 하면 그 블록은 늘 정규형), `BlockMarkdown.Write`의 조각 알림(`writer.Begin` → 쓰기 → `writer.Piece`)이 그 블록 출력 전체를 감싸는지 확인한다.
  블록 글은 `RenderBody`(내용 + `PieceContext` 문맥)만으로 정해져야 한다 — 새 속성이 글에 들어가면 `BlockMarkdown.ExtraOf`(종류별 속성)나 `PieceContext`에 넣고 `MarkdownSource.SameContent`가 비교하게 한다(안 하면 그 속성만 바꾼 저장이 원문 그대로 남음).
  `MinimalDiffSaveTests`에 무편집 바이트 동일·한 블록 편집 diff 사례를 추가한다.

### 이벤트 원본에서 조상 찾기
마우스·드래그 이벤트의 `e.OriginalSource`는 `TextBlock` 안의 `Run`/`Span`(ContentElement)일 수 있다. 이것을 `VisualTreeHelper.GetParent`에 넘기면 `InvalidOperationException`으로 앱이 종료된다(블록 편집기 수식 클릭 크래시).
조상을 찾을 때는 직접 루프를 쓰지 말고 `Controls/ElementTree.FindAncestor<T>` / `ElementTree.GetParent`를 쓴다.

### ⋯ 메뉴 항목 추가 시
- ⋯ 메뉴는 최상위를 짧게 유지한다(자주 쓰는 것만). 새 항목은 기존 묶음 하위 메뉴(`열기`·`파일`·`도구`·`보기`·`도움말`)에 넣고, 최상위에 두려면 이유가 있어야 한다(동적 머리글인 `실행 취소: …` 등).
- 플러그인 퍼스펙티브가 보이는 동안 ⋯ 메뉴는 `Tag="global"`이 아닌 항목을 끈다(숨겨진 폴더 패널에 작업이 가지 않게, `UpdateMainMenuForPerspective`).
  활성 패널과 무관한 새 항목(창 열기·설정 등)이면 `Tag="global"`을 붙인다.
  묶음 하위 메뉴는 `Tag="group"`을 붙여야 안쪽 항목을 하나씩 검사한다(켜진 자식이 없으면 묶음도 꺼짐). `group`·`global` 둘 다 없는 하위 메뉴는 통째로 꺼진다.
- 명령 팔레트(Ctrl+Shift+P, `MainWindow.CommandPalette.cs` `BuildPaletteCommands`)에도 같은 핸들러로 넣을지 검토한다. `Tag="global"`이면 `Global(...)`, 아니면 `Pane(...)`(퍼스펙티브 중 꺼짐)로 맞춘다.

### ContextMenu 스타일
WPF 기본 `ContextMenu`는 `SystemDropShadowChrome`으로 테두리가 두껍게 보임.
`Controls.xaml`에 `ControlTemplate` 재정의가 있으므로 새 ContextMenu 추가 시 별도 스타일 불필요.
이 템플릿의 `ScrollViewer`(`MenuArrowScrollViewerStyle`, ▲▼ 스크롤)를 빼지 않는다 — 빠지면 작은 화면에서 긴 메뉴 아래 항목이 잘려 닿을 수 없다(`docs/items/context-menu-scroll-arrows.md`).

### 폴더 패널 경로가 zip 안일 수 있음
- zip 안을 보는 패널의 `FolderBrowser.CurrentPath`는 `C:\a\b.zip\sub` 같은 가상 경로이고 항목 `FullPath`도 실제 파일이 아니다(`IsInArchive`, `FileSystemItem.ArchiveEntry`).
- 실제 폴더가 필요하면 `FileSystemPath`(zip이 있는 폴더)를 쓰고, 새 파일 작업 명령은 `MainWindow.BlockedInArchive`로 막거나 꺼내기로 처리한다(`docs/items/zip-as-folder.md`).

---

## 문서 구조

```
docs/
├── architecture.md   — 파일 구조, 서비스 역할, 확장 포인트 상세
├── items/<작업>.md   — 작업 아이템별 기록(상태·구현·결정·검증). 현재 진행 상태의 기준
├── project-todo.md   — GitHub Project에서 내려받은 할 일 목록
└── done/DONE.md      — 릴리스(태그)별 완료 이력 요약
```

### 개발 요청 처리 워크플로

1. **요청 접수·착수 시** → `docs/items/<작업>.md` 작성(GitHub 이슈가 있으면 번호 기재)

2. **작업 완료 시** → item 문서에 구현·결정·검증 결과를 기록하고 상태를 `Ready for Verification`으로 둔다
   - 릴리스(태그) 시 `docs/done/DONE.md`의 버전 섹션(`## vX.Y.Z`)에 요약을 옮긴다
   - 주요 결정이나 주의사항이 있으면 한두 줄 추가

3. **작업 중 놓친 연관 파일이 있었다면** → `CLAUDE.md` 체크리스트 해당 항목에 추가
