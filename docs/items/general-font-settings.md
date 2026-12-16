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
