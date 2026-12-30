# 없는 폴더·파일을 트리/목록에서 자동 제거

상태: Ready for Verification (v1.9.7에 포함)

## 요청
파일 트리에서 폴더를 눌렀을 때 폴더가 존재하지 않으면 트리에서도 자동으로 없어지게(파일 포함).

## 구현 (`Controls/FolderBrowser.xaml.cs`)
- `FolderTree_SelectedItemChanged`: 고른 경로가 폴더·파일 모두 없으면 `NavigateTo`(경고 창) 대신 `RemoveMissingTreeItem`을 다음 틱(`Dispatcher.BeginInvoke`)에 실행. 선택 변경 처리 중 항목을 떼면 TreeView 선택이 꼬이므로 미룸.
- `TreeItem_Expanded`: 펼친 폴더가 없으면 같은 방식으로 제거.
- `RemoveMissingTreeItem`: 부모 폴더가 있으면 그 부모에서 항목을 빼고 부모를 선택(탐색 없이), 부모도 없으면 위로 올라가며 정리. 루트까지 없으면 `RebuildFolderTree`(루트 없으면 빈 트리).
- `FileList_MouseDoubleClick`(Enter 포함): zip 항목 처리 뒤, 파일/폴더가 실제로 없으면 열지 않고 `RemoveMissingListItem` — `_items`에서 빼고 폴더면 트리에서도 뺌(`RemoveMissingTreePath`, 이미 읽어 둔 트리 항목만 찾음), 개수·상태 문구 갱신.
- `NavigateTo`: 없는 폴더로 가려 할 때(뒤로 가기 등) 경고는 그대로 두고 트리에 남은 항목은 뺌.

## 결정
- 트리는 폴더만 보여 주므로 "파일 포함"은 파일 목록에서 지워진 파일을 열려고 할 때 목록에서 빼는 것으로 처리.
- 즐겨찾기 트리(`FavoritesPanel`)는 사용자가 등록한 데이터라 자동 삭제하지 않음(기존 경고 유지).
- 트리 클릭 시 없는 폴더는 경고 창 없이 조용히 뺌.

## 추가: 트리에서 Delete 키로 폴더 삭제
문제: 트리에서 폴더를 고르고 Delete를 누르면 `MainWindow.DeleteSelected`가 파일 목록 선택(`ActivePane.SelectedItems`)만 봐서 "삭제할 항목을 선택하세요." 창이 떴다.

구현
- `FolderBrowser.GetFolderTreeSelectedPath()`: 트리가 보이고 키보드 포커스가 트리 안에 있으면 고른 폴더 경로.
- `MainWindow.DeleteSelected`: 위 값이 있으면 `DeleteTreeFolder`로 분기(Shift+Delete 영구 삭제도 동일).
- `DeleteTreeFolder`: 트리 루트(`IsTreeRootPath`)는 거부, 이미 없는 폴더면 트리만 정리, 고정 잠금(`IsPathPinLocked`)이면 `ShowPinLockedMessage`, 그다음 `ConfirmDeleteFolderContents` → `QueueFileDelete`(진행률·취소·Ctrl+Z 유지).
- `ConfirmDeleteFolderContents`: 하위 항목(숨김·시스템 포함, 접근 불가 건너뜀)을 세어 하나라도 있으면(`TreeDeleteManyItemsThreshold` = 1, 처음 100개였다가 사용자 요청으로 변경) `CompareConfirmDialog`(확인 체크 필수)로 파일·폴더 개수를 보여 준다. 10,000개(`TreeDeleteCountLimit`)에서 세기를 멈추고 "10,000개 이상"으로 표시.
- `OnFileJobFinished`: 모든 패널에 `PruneMissingTreeItems()` — 읽어 둔 트리 항목 중 없어진 폴더를 뺌(트리는 감시하지 않음). → 이후 `SyncTreeWithDisk()`로 바뀜(`tree-pin-root-only.md`)
- `FolderBrowser.RefreshItems`: 보고 있던 폴더가 없어졌으면 남아 있는 가장 가까운 상위 폴더로 이동(상위가 하나도 없으면 기존처럼 오류 표시). 트리에서 폴더를 고르면 그 폴더로 이동하므로, 지운 뒤 빈/오류 상태가 되지 않게.

결정
- 고정 중에는 삭제를 막는다(기존 고정 규칙 그대로).
- 루트 삭제는 트리가 통째로 사라지므로 막는다.
- 하위 항목 확인은 트리 삭제에만 적용(파일 목록 삭제는 기존 확인 그대로). 빈 폴더가 아니면 항상 확인.

## 검증
- `dotnet build .\Folderss.sln -c Debug` — Exit 0
- 추가 작업 후 빌드 Exit 0
- 수동 확인 필요(트리 Delete): 고정 중 Delete → 고정 안내 / 고정 해제 후 루트 Delete → 거부 안내 / 하위 항목이 있는 폴더 Delete(빈 폴더는 바로 휴지통 확인) → 개수 확인 창 → 휴지통 확인 → 삭제 후 트리에서 빠지고 상위 폴더로 이동 / Ctrl+Z로 복구 시 트리 ↻로 다시 보임
- 수동 확인 필요: 트리를 펼친 채 탐색기에서 하위 폴더 삭제 → 트리에서 클릭 시 항목 사라짐 / 상위·하위 함께 삭제 시 남은 상위까지 정리 / 파일 목록에서 외부 삭제된 파일 더블클릭 시 목록에서 사라짐
