# 설정 창 "일반" 탭: 프로그램 글꼴·글자 크기

- 상태: Ready for Verification
- GitHub 이슈: 없음

## 요구사항

설정 창에 `일반` 탭을 추가하고 프로그램의 글꼴과 크기를 지정해 적용할 수 있게 한다.

## 구현

- `Services/GeneralSettingsService.cs` — `GeneralSettings { FontFamily?, FontSize? }`, `%LOCALAPPDATA%\Folderss\general-settings.xml`. null(비움) = 지금까지와 같은 기본값. 크기 범위 8~32(`TryParseFontSize`). 쓰기는 `SettingsFile.Write`, 예외는 던진다.
- `Services/AppFontManager.cs` — 적용.
  - 글꼴: `Application.Resources["AppFontFamily"]`에 넣는다. 앱 최상위 사전 항목이 병합된 테마 사전보다 먼저 찾아지므로 테마의 같은 키를 가리고, 테마를 바꿔도(`ThemeManager.ApplyTheme`는 병합 사전만 바꿈) 유지된다. 기본으로 돌리면 키를 지워 테마 값으로 돌아간다.
  - 크기: `Application.Resources["AppFontSize"]`.
  - 창: `Window.Loaded` 클래스 핸들러(+ 저장 시 열린 창 전체)에서 창에 `FontFamily`/`FontSize`의 로컬 값이 없을 때만 리소스 참조를 건다. 건 창은 `ConditionalWeakTable`에 기억했다가 기본값으로 돌릴 때 `ClearValue` — 창이 스스로 건 `AppFontFamily` 참조나 XAML에서 정한 값은 건드리지 않는다.
- `App.OnStartup` — 테마 적용 직후 `AppFontManager.Apply(GeneralSettingsService.Current)`.
- `SettingsWindow.General.cs`, `SettingsWindow.xaml` — 왼쪽 목록 맨 위 `일반`. 글꼴(편집 가능 콤보: `(테마 기본)` + 설치된 글꼴), 기본 글자 크기(편집 가능 콤보: `(기본)` + 10~24), 미리 보기. `저장`/`적용` 시 검사(설치되지 않은 글꼴, 범위 밖 크기 → 경고 후 일반 탭) → 적용 → `TrySave("일반", …)`.
- 탭을 맨 앞에 넣어 순번이 밀리므로 콘솔 오류 시 `TabNav.SelectedIndex = 4`를 `SelectTab("Console")`로 바꿨다.

## 결정·한계

- 기본값은 "아무것도 바꾸지 않음"이다. 메인 창 등 `Window` 파생 창에는 `Controls.xaml`의 암시적 `Window` 스타일(FontSize 13)이 적용되지 않아 창마다 기본 크기가 다르므로(시스템 기본 vs 13), 하나의 기본 숫자를 강제하지 않았다.
- 크기는 "상속되는 기본 크기"만 바꾼다. XAML·코드에서 `FontSize`를 직접 정한 글자(약 200곳: 제목 15, 안내 11, 폴더 패널 일부 12 등)는 그대로라 크기를 크게 바꾸면 위계가 어긋날 수 있다.
- 메뉴·컨텍스트 메뉴·툴팁(팝업)은 창 트리 밖이라 크기를 따르지 않는다(글꼴은 기존 스타일이 `AppFontFamily`를 참조하므로 따른다). WebView2 뷰어(Monaco·Markdown)와 콘솔은 별도 설정.
- 플러그인 `GetAppSettings()`에는 노출하지 않았다(요청 범위 밖).

## 검증

- `dotnet test tests/Folderss.SearchTests --filter GeneralSettingsTests` — 12/12 통과(Linux, 저장·읽기 왕복, 기본값 유지, 범위 밖 값 무시, 크기 범위).
- 빌드: Linux 컨테이너에서 `EnableWindowsTargeting`으로 빌드 시 기존 패키지(`EasyWindowsTerminalControl`, `Microsoft.Terminal`) 참조 오류 1건만 발생(변경 전부터, Windows 전용). 같은 컴파일 단계에서 새 코드 오류는 없음. **Windows에서 `dotnet build` 및 실제 화면 확인 필요.**
- 수동 확인 항목(Windows): 글꼴 변경 → 메인 창·설정 창·Git 창 즉시 반영 / 테마 전환 후 유지 / `(테마 기본)`·`(기본)`으로 되돌리면 원래 모습 / 재시작 후 유지 / 잘못된 글꼴·크기 입력 시 경고.

## 내려받는 글꼴 Folderss Sans

설치 파일에 넣지 않고(약 1.4MB zip, 풀면 4MB) GitHub 릴리스에서 받아 쓴다. OS에 설치하지 않는다.

- 글꼴: 한글·ASCII 밖은 NanumGothic, ASCII(U+0020~007E)는 Inter를 획 두께·대문자 높이에 맞춰 옮긴 파생 글꼴. 경로 `\`가 `₩`로 보이지 않고 숫자는 고정폭. SIL OFL 1.1 — zip에 `OFL.txt`(원저작권 고지)·`README.md`(FONTLOG) 동봉. NanumGothic 예약 이름(Nanum 등)은 쓰지 않음. 빌드 스크립트는 저장소 밖 `folderss-font/tools/build_folderss_sans.py`, zip은 날짜 고정으로 만들어 늘 같은 SHA-256.
- 배포 위치: `zaruous/Folderss` 릴리스 태그 `fonts-folderss-sans-1.000`, 첨부 `FolderssSans-1.000.zip`. 앱 업데이트 확인(`UpdateService`, `releases/latest`)이 이 릴리스를 최신 버전으로 보지 않도록 **Pre-release**로 올린다.
- `Services/DownloadableFonts.cs` — 글꼴 목록(이름·버전·주소·SHA-256·크기·zip 파일 구성), 저장 위치 `%LOCALAPPDATA%\Folderss\fonts\FolderssSans-1.000\`.
  - 받기: `PluginGitHubSource.DownloadAsync`(github.com 주소만, Windows 프록시·내부 인증서 설정, 크기 제한)로 임시 파일에 받는다.
  - 설치(`InstallFromZip`): 앱에 박아 둔 SHA-256과 비교 → zip 항목이 정해진 4개와 정확히 같은지(하위 폴더·다른 파일 거부) → 임시 폴더에 푼 뒤 이름 바꾸기.
  - 적용: 폴더 URI + `./#Folderss Sans`로 `FontFamily`(Regular·Bold 모두).
- `AppFontManager` — 설정 글꼴이 내려받는 글꼴이면 받은 파일에서 만든다. 받지 않았으면(파일 삭제 포함) 테마 글꼴로 두고 설정값은 유지.
- 설정 > 일반 — 목록 맨 앞에 `Folderss Sans (내려받음)` 또는 `(내려받기 필요)`. 글꼴 칸 아래 안내 상자와 `내려받기` 버튼(받은 뒤 `받음`, 꺼짐). 오류는 상자 안에 강조색 문장으로. 받기 전에 고르고 저장하면 경고 후 일반 탭. 받는 중 창을 닫으면 취소.

### 검증 (Windows, 2026-12-19)

- `dotnet build .\Folderss.sln -c Debug` — 오류 0.
- 시험 프로그램(저장소 밖, 빌드된 Folderss.dll 참조): 변조 zip → SHA-256 오류·폴더 안 생김 / 다른 항목(`..\evil.dll`) 섞인 zip → 구성 오류·파일 안 생김 / 정상 zip → 4개 파일 설치, Regular·Bold가 각각 실제 파일로 불러와짐(굵게 흉내 아님), `\`·`가` 글리프 있음 / 다시 설치해도 성공 / 실제 GitHub 주소 → 404 안내 / github.com 아닌 주소 → 거부 / 임시 zip 남지 않음.
- 실제 앱, 받기 전: 저장된 `Folderss Sans`인데 파일이 없어도 정상 시작(테마 글꼴). 콤보 `Folderss Sans (내려받기 필요)`, `내려받기` → "GitHub에 글꼴 파일이 아직 없습니다(404)". `저장` → 경고 후 일반 탭에 머묾.
- 실제 앱, 받은 뒤(같은 zip을 같은 설치 코드로 넣음): 콤보 `(내려받음)`, 버튼 `받음`(꺼짐). `저장` → 재시작 없이 메인 창에 적용, 경로 `\` 표시.
- 릴리스 `fonts-folderss-sans-1.000`(Pre-release, `releases/latest`는 그대로 v1.9.8)에 zip을 올린 뒤, 받아 둔 폴더를 지우고 실제 앱의 `내려받기` → 1.1초에 받아 4개 파일 설치, 콤보 `(내려받음)`, 저장 시 재시작 없이 적용. 임시 zip 남지 않음.
- WebView2 뷰어(Markdown·Monaco)는 이 글꼴을 쓰지 않는다(#95 3차 범위).

## 함께 고친 것

- `Themes/Controls.xaml` ComboBox 템플릿에 `PART_EditableTextBox`가 없어 편집 가능 콤보(일반 탭 글꼴·크기)에 고른 값이 빈칸으로 보이던 문제. 입력칸을 넣고 `IsEditable`일 때만 보이게 함(실제 화면에서 글꼴 이름이 보이는 것 확인).
- `SettingsWindow.xaml.cs` Git·비교 설정 오류 때 탭을 순번(5·6)으로 열어, 일반 탭이 앞에 생긴 뒤 콘솔·Git 탭이 열리던 문제. `SelectTab("Git")`/`SelectTab("Diff")`로 바꿈(수정 전 재현 확인, 수정 후 실제 화면 재확인은 아직).
