# 트리뷰 고정(📌)을 루트 유지 전용으로

- 상태: Ready for Verification

## 요구사항

- 트리뷰 고정의 목적은 트리 루트가 폴더 이동을 따라 움직이지 않게 하는 것이다.
- 고정 중에 새 파일·새 폴더가 막히는 것이 불편하다. 고정은 파일 작업을 막지 않는다.

## 원인 분석 또는 설계

`docs/items/tree-view-folder-pin-lock.md`에서 고정에 (1) 트리 루트 유지와 (2) 구조 변경 차단을 함께 넣었다. 트리뷰를 열면 고정이 기본으로 켜지므로 (2)가 사실상 항상 적용됐다.

(2)를 전부 제거한다. 일부만 풀면 "새 폴더는 되는데 폴더 붙여넣기는 안 됨"처럼 규칙을 설명하기 어려워진다.

## 구현 내용

- 고정 차단 검사와 안내 창(`ShowPinLockedMessage`)을 모든 호출부에서 삭제: 새 파일·새 폴더, 복사·이동, 링크 만들기, 삭제(목록·트리), 폴더 이름 변경, 붙여넣기, 끌어다 놓기, 실행 취소, zip 압축·풀기, 즐겨찾기 패널의 새 파일·새 폴더, 폴더 비교 창, 캡쳐 저장.
- 판정 메서드(`IsPinLockedPath`, `IsPinLockedDestination`, `IsPathPinLocked`, `IsDestinationPinLocked` 등) 삭제.
- 트리 루트 유지(`SyncTreeAfterNavigation`의 `IsFolderPinned`), 📌 표시, 세션 저장·복원은 그대로.
- 트리 루트 자체를 트리에서 삭제하지 못하는 규칙은 고정과 무관하게 그대로.
- 📌 버튼 툴팁을 바뀐 뜻에 맞게 수정.

### 트리 갱신

차단이 없어지면서, 고정된 트리에서 만든 폴더·바꾼 이름이 트리에 나타나지 않는 기존 약점이 드러났다(작업 뒤 없어진 폴더를 빼기만 했음).

- `FolderBrowser.SyncTreeWithDisk`(기존 `PruneMissingTreeItems` 대체): 읽어 둔 항목만 디스크와 비교해 빼고 넣는다. 그대로인 항목은 유지해 펼침 상태가 남는다(`Services/FolderTreeMerge`).
- `MainWindow.RefreshBothPanes`(파일 작업·이름 변경·zip 작업·`F5`), 새 폴더, 즐겨찾기 패널의 새 폴더 뒤에 부른다.
- 루트가 없어졌으면 고정을 풀고 현재 폴더를 루트로 삼는다. 남은 상위가 하나도 없으면(드라이브 연결 끊김) 고정을 유지한다.
- 다른 프로그램이 만든 폴더는 `F5`나 ↻ 때 반영된다(트리는 폴더를 감시하지 않음). 폴더 비교 창의 작업도 같다.

### 끌어다 놓기 이동 확인

고정이 막아 주던 실수 이동을 대신해, 끌어다 놓기 이동(`Shift`)도 복사처럼 확인 창을 거친다(`FolderBrowser.FileList_Drop`). 잘라내기 → 붙여넣기는 두 단계 조작이라 확인을 넣지 않는다.

## 변경 파일

- `Folderss/MainWindow.xaml.cs`, `MainWindow.FileJobs.cs`, `MainWindow.Archive.cs`
- `Folderss/Controls/FolderBrowser.xaml`, `FolderBrowser.xaml.cs`, `FolderBrowser.Archive.cs`, `FavoritesPanel.xaml.cs`
- `Folderss/DirectoryCompareWindow.cs`
- `Folderss/Services/FolderTreeMerge.cs`, `tests/Folderss.SearchTests/FolderTreeMergeTests.cs`
- `README.md`, `docs/architecture.md`, `docs/items/tree-view-folder-pin-lock.md`

## 검증

트리 항목 맞추기는 `FolderTreeMergeTests`로 확인한다.

Windows(2026-12-31): 빌드 오류 0, 전체 테스트 통과. 저장소 밖 시험 프로그램에서 실제 `FolderBrowser`로 12가지를 확인했다 — 새 폴더 반영과 순서, 펼침 유지, 빈 폴더의 펼침 화살표, 고정 중 이동해도 루트 유지, 보던 폴더의 이름 변경, 선택한 항목이 지워져도 다른 폴더로 이동하지 않음, 대소문자만 바꾼 이름, 루트가 없어졌을 때 고정 해제.

아래는 실제 앱에서 손으로 확인할 항목이다(3·4·5의 트리 동작은 위 시험으로 확인, 메뉴·단축키·끌어다 놓기는 미확인).

1. 트리뷰를 연 상태(📌 켜짐)에서 `Ctrl+N`, `Ctrl+Shift+N`으로 새 파일·새 폴더가 만들어진다.
2. 같은 상태에서 붙여넣기, 끌어다 놓기, 삭제, 폴더 이름 변경, `Ctrl+Z`가 막히지 않는다.
3. 📌가 켜진 채 다른 폴더로 이동해도 트리 루트가 그대로다. 끄면 따라 움직인다.
4. 고정한 루트 폴더를 다른 패널에서 삭제하거나 이름을 바꿨을 때 고정이 풀리고 현재 폴더를 루트로 트리가 다시 그려진다.
5. 트리를 몇 단계 펼친 채 새 폴더·이름 변경·폴더 붙여넣기·`Ctrl+Z`를 하면 트리에 바로 반영되고 펼침 상태가 유지된다. 비어 있던 폴더에 하위 폴더를 만들면 펼침 화살표가 생긴다.
6. 트리에서 고른 폴더의 이름을 바꿔도 다른 폴더로 엉뚱하게 이동하지 않는다.
7. `Shift`를 누른 채 끌어다 놓으면 이동 확인 창이 뜨고, 아니요를 고르면 원본이 그대로다(탐색기에서 끌어 온 경우 포함).

## 변경 이력

- 2026-12-23: 구현
- 2026-12-30: 트리 갱신(새 폴더·이름 변경 반영, 없어진 루트 처리) 추가
  - Linux에서 앱 빌드 오류 0. 단위 테스트 1305개 통과, 6개 실패(수정 전에도 같은 6개). 화면 동작은 미확인.
- 2026-12-30: 끌어다 놓기 이동에도 확인 창 추가
- 2026-12-31: Windows 검증, 없어진 고정 검사를 가리키던 주석·문서 정리
