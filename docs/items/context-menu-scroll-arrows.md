# ContextMenu 스크롤 ▲▼ 버튼

- 상태: Ready for Verification
- 상태 전환일: 2026-12-19

## 요구사항

⋯ 메뉴(`MainContextMenu`) 항목이 30개 가까이 되어 작은 화면·높은 배율에서 아래 항목(설정·정보·종료 등)이 화면 밖으로 잘려 선택할 수 없었다.
Windows 기본 메뉴처럼 위·아래 ▲▼ 버튼으로 넘길 수 있어야 한다.

## 원인

`Themes/Controls.xaml`의 `ContextMenu` 템플릿 재정의(두꺼운 `SystemDropShadowChrome` 테두리 제거용)가 `Border` 안에 `ItemsPresenter`만 두어,
WPF 기본 템플릿의 `ScrollViewer`(MenuScrollViewer, ▲▼ RepeatButton)가 빠져 있었다. 팝업은 화면 크기로 잘리는데 스크롤 수단이 없었다.

## 구현

- `Controls.xaml`에 `MenuScrollingVisibilityConverter`(WPF 공개 클래스), `MenuScrollArrowButtonStyle`(RepeatButton, `ClickMode=Hover`), `MenuArrowScrollViewerStyle`(▲ / 내용 / ▼ 3행) 추가
- `ContextMenu` 템플릿의 `ItemsPresenter`를 `ScrollViewer Style=MenuArrowScrollViewerStyle CanContentScroll=True`로 감쌈
  - ▲는 맨 위에서, ▼는 맨 아래에서 자동으로 숨는다(변환기 파라미터 0 / 100). 넘치지 않으면 둘 다 숨는다 → 큰 화면에서는 전과 같은 모양
  - 마우스를 올려 두면 계속 스크롤, 휠도 동작. 화살표 색은 `SecondaryText`, 호버 배경은 `ControlHoverBrush`(테마 따라감)
- `ContextMenu` 스타일을 상속하는 모든 메뉴(AvalonDock `ContextMenuEx` 포함)에 같이 적용된다
- 하위 메뉴(`MenuItem`)는 WPF 기본 템플릿이라 원래 ▲▼ 스크롤이 있어 손대지 않음

## 검증

- [x] `dotnet build Folderss/Folderss.csproj -c Debug` — 오류 0
- [x] 1920×1080에서 실제 앱 ⋯ 메뉴(약 780px)는 화면에 들어가 ▲▼ 없이 기존 모양 그대로 (UI Automation으로 열어 캡처)
- [x] 같은 테마(Controls.xaml + Black.xaml)로 80개 항목 메뉴: 처음 ▲ 숨김·▼ 표시 → ▼에 마우스를 올리면 스크롤(offset 0→46), 둘 다 표시 → 끝에서 ▼ 숨김
- [x] 사용자 확인: 창을 화면 아래로 내려 ⋯ 메뉴를 열면 ▲▼가 보이고 스크롤됨
- [ ] 키보드 ↑↓로 화면 밖 항목까지 이동 시 자동 스크롤되는지

## 후속 제안

메뉴 항목 자체를 그룹(파일·도구·도움말 등 하위 메뉴)으로 줄이는 정리는 별도 작업. 그때 `MainWindow.Perspectives.cs` `UpdateMainMenuForPerspective`가
최상위 항목만 검사하므로 하위 메뉴 안의 `Tag="global"` 판정을 재귀로 바꿔야 한다.
