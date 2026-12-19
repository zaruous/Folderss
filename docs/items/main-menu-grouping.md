# ⋯ 메뉴 하위 메뉴 그룹 정리

- 상태: Ready for Verification
- 상태 전환일: 2026-12-19
- 관련: `docs/items/context-menu-scroll-arrows.md`(메뉴가 화면보다 길 때 ▲▼ 스크롤)

## 요구사항

⋯ 메뉴(`MainContextMenu`) 최상위 항목이 약 30개(높이 약 780px)라 작은 화면에서 잘리고 찾기 어렵다. 하위 메뉴로 묶어 최상위를 줄인다.

## 구성 (최상위 13개, 약 340px)

```
명령 팔레트...                       (global)
─
폴더 패널 추가...
열기 ▸      파일 열기… / 경로 열기… / 탐색기로 열기… (global) ─ 다음으로 열기 ▸(동적, 대상 없으면 숨김)
파일 ▸      새 폴더 / 새 파일 ─ 반대편 복사·이동·링크 ─ 이름 변경 / 휴지통으로 이동
실행 취소: …                         (머리글이 바뀌어 최상위 유지)
경로 복사 ▸
새로 고침
─
도구 ▸      압축 풀기… / zip으로 압축… ─ 두 파일 비교… / 폴더 비교… / Git 저장소… ─ 화면 캡쳐…(global) / 파일 작업 진행 창…(global) / 사용 중인 프로세스 확인…
보기 ▸      트리뷰 / 파일 내용 검색 / 즐겨찾기 / 콘솔 / 디스크 사용량 / 미니 패널 ─ 테마 ▸(global) / 기본 도킹 배치로 초기화
플러그인 ▸  (global)
─
설정                                 (global)
도움말 ▸    Folderss 정보 / 업데이트 확인 ─ 크래시 정보…  (모두 global)
종료                                 (global)
```

## 구현·결정

- `MainWindow.xaml`: 항목 배치만 바꿈. 핸들러·`x:Name`(`OpenWithMenuItem`, `OpenWithSeparator`, `UndoFileOperationMenuItem`, `CopyPathMenuItem`, `ThemeMenu`, `PluginsMenuItem`, `ToggleTreeViewMenuItem`)은 그대로라 채우는 코드 변경 없음
- 이름 변경·삭제·이동은 단축키(F2·Del·F6)와 명령 팔레트가 있어 `파일 ▸`로 내려도 손해가 적다고 판단
- `MainWindow.Perspectives.cs` `UpdateMainMenuForPerspective`: 최상위만 보던 검사를 `DisablePaneOnlyMenuItems`로 재귀화. 묶음은 `Tag="group"`,
  자식마다 global 여부로 판단하고 켜진(보이는) 자식이 없으면 묶음도 끔. 원래 꺼져 있던 항목은 건드리지 않음(기존 규칙 유지)
- 크래시 정보: 활성 패널과 무관하게 창만 여는 기능이라 `도움말 ▸`로 옮기며 `Tag="global"`, 명령 팔레트도 `Pane` → `Global`(분류 `도움말`).
  이전에는 `보기 ▸` 전체가 global이 아니라 퍼스펙티브 중 열 수 없었다
- 테마는 `보기 ▸ 테마 ▸`로 이동(global 유지 → 퍼스펙티브 중 `보기` 묶음은 테마만 켜진 채 열림)

## 검증

- [x] `dotnet build Folderss/Folderss.csproj -c Debug` — 오류 0
- [x] 앱 실행 후 UI Automation으로 ⋯ 메뉴 → `파일 ▸` 펼쳐 캡처: 최상위 13개, 하위 메뉴 정상 표시, 실행 취소 머리글 동적 표시 유지
- [ ] 플러그인 퍼스펙티브 중 ⋯ 메뉴: `열기`(다음으로 열기만 꺼짐)·`도구`(화면 캡쳐·파일 작업 진행 창만)·`보기`(테마만)·`도움말` 전체 켜짐, `파일`·`경로 복사`·`새로 고침` 꺼짐
- [ ] 퍼스펙티브에서 파일 화면으로 돌아오면 모든 항목 다시 켜짐

## 참고

하위 메뉴(`MenuItem` 기본 템플릿)는 왼쪽 아이콘 칸 구분선이 구분자 위치에 짧게 비치는 기존 모양 그대로다(이번 변경 전 `보기 ▸`와 같음).
