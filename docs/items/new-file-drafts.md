# 새 파일을 저장하지 않은 문서로 열기, 최근 조회 이력

- 상태: Ready for Verification

## 요구사항

- `새 파일`(`Ctrl+N`)은 파일을 바로 만들지 않고 일반 텍스트 편집기에 저장하지 않은 문서를 연다. 실제 파일은 저장할 때 만든다(이름도 저장할 때).
- 내용은 Folderss가 관리하는 폴더에 랜덤 ID로 보관하고, 다시 켜면 열려 있던 문서를 불러온다. 다시 여는 수는 기본 5개, 설정에서 최대 10개.
- 나머지는 ⋯ 메뉴의 `최근 조회 이력`에서 연다. 15개까지 보이고 그 이상은 ▼로 넘긴다. 최대 100개, 14일.
- 이력에는 종료 시점에 열려 있던 파일을 넣고, 메타데이터 JSON으로 관리한다.

## 원인 분석 또는 설계

- **보관 위치**: `%LOCALAPPDATA%\Folderss\drafts\<ID>.txt`. `%TEMP%`는 저장소 센스·디스크 정리가 지울 수 있어 유일한 사본을 두기에 맞지 않다.
- **메타데이터**: `%LOCALAPPDATA%\Folderss\recent-documents.json`. JSON이 깨지거나 항목이 빠져도 `drafts` 폴더의 파일을 `복구된 문서`로 다시 넣는다.
- **14일·100개 제한은 일반 파일 이력에만** 적용한다. 새 문서는 유일한 사본이라 내용이 있으면 자동으로 지우지 않는다(100개에는 새 문서도 세므로, 새 문서가 많으면 일반 파일 이력이 줄어든다).
- **다시 여는 수 제한은 새 문서에만** 적용한다. 일반 파일 탭은 전처럼 도킹 배치로 모두 복원한다.
- 여러 Folderss를 함께 켤 수 있어, 열린 새 문서마다 `.lock` 파일을 잡아 두 창이 같은 문서를 덮어쓰지 않게 한다. JSON은 이름 있는 뮤텍스 안에서 읽고 고쳐 쓴다.
- 탭의 ContentId는 기존 `viewer|<경로>`를 그대로 쓴다(경로가 보관본).

## 구현 내용

- 입력하면 최대 1초 뒤 보관본에 쓴다. 숨기기·종료·패널 최대화·배치 초기화 때는 바로 쓴다. 실패하면 상태 표시줄에 알리고 다시 시도하며, 종료할 때도 실패하면 기존 저장 확인 창이 뜬다.
- 저장(`Ctrl+S`): 저장 창(시작 위치 = 새 파일을 누른 폴더, zip 안이면 zip이 있는 폴더) → 저장 → 같은 탭이 일반 파일 탭이 되고 보관본은 지운다. 고정(📌) 폴더와 다른 탭에 열린 파일로는 저장하지 않는다.
- 탭 닫기: 내용이 있으면 확인 후 보관본까지 지운다. 비어 있으면 바로 닫는다. 내용이 빈 문서는 다음 시작 때 지운다.
- 보관본을 읽지 못하면 저장과 자동 보관을 막아 빈 내용으로 덮지 않는다.
- 새 문서는 저장해도 실행 취소(`Ctrl+Z`) 이력에 남기지 않는다. 되돌리면 방금 쓴 내용이 지워지기 때문이다.
- 최대화를 풀 때 뷰어 탭의 닫기 확인이 다시 연결되지 않던 문제를 함께 고쳤다(새 문서의 닫기 처리가 여기에 달려 있음). 일반 파일 탭도 최대화를 풀고 나면 저장하지 않은 변경을 묻지 않고 닫히던 문제다.

## 변경 파일

- 추가: `Services/RecentDocuments.cs`, `Viewers/TextViewer.Draft.cs`, `MainWindow.Drafts.cs`, `tests/Folderss.SearchTests/RecentDocumentsTests.cs`
- 변경: `MainWindow.xaml(.cs)`, `MainWindow.FileJobs.cs`(쓰지 않게 된 `CreateFileRecorded` 삭제), `Viewers/TextViewer.xaml.cs`, `Controls/ViewerHost.xaml.cs`, `Services/GeneralSettingsService.cs`, `SettingsWindow.xaml`, `SettingsWindow.General.cs`, `GeneralSettingsTests.cs`, `Folderss.SearchTests.csproj`, README, `docs/architecture.md`, `docs/keyboard-shortcuts.md`

## 검증

자동: `dotnet test tests/Folderss.SearchTests --filter "RecentDocumentsTests|GeneralSettingsTests"`

화면 동작은 Windows에서 직접 확인해야 한다.

1. `Ctrl+N` → `제목 없음 1` 탭이 열리고 폴더에 파일이 생기지 않는다. 한글 입력 후 2초 뒤 작업 관리자로 강제 종료 → 다시 켜면 내용이 그대로다.
2. 새 문서 7개에 내용을 넣고 종료(트레이 메뉴의 종료) → 다시 켜면 최근에 고친 5개가 열리고, 나머지 2개는 ⋯ > 열기 > 최근 조회 이력에 있다. 설정 > 일반에서 10으로 바꾸면 다음 시작부터 10개까지.
3. `Ctrl+S` → 저장 창이 새 파일을 누른 폴더에서 열린다. 저장하면 탭 이름이 바뀌고 폴더 목록에 파일이 보이며 `drafts` 폴더의 보관본이 없어진다. 저장 창을 취소하면 그대로 남는다. `.md`로 저장하면 보기 전환 단추가 나온다.
4. 내용이 있는 새 문서 탭 닫기 → 확인 창. 아니요면 유지, 예면 삭제.
5. 새 문서 탭에서 패널 최대화 → 입력 → 저장 → 최대화 풀기: 탭이 새 이름으로 남는다. 최대화 중 `Ctrl+N`으로 만든 문서도 풀었을 때 탭으로 있다.
6. 이력이 16개 이상일 때 15개만 보이고 ▼로 넘어간다. 라이트·다크 테마에서 모두 확인.

## 변경 이력

- 2026-12-23: 구현, 단위 테스트 추가
