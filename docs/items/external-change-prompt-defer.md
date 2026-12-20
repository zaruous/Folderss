# 외부 변경 확인창: 앱이 백그라운드면 활성화될 때까지 미루기

상태: Ready for Verification

## 요청
뷰어에서 "파일이 외부에서 변경되었습니다. 다시 읽을까요?" 확인창이, Folderss가 트레이에 숨었거나 포커스가 없을 때도 바로 뜬다.
이런 때는 미뤄 두었다가 Folderss가 다시 활성화될 때 띄운다.

## 구현
- `Services/AppForeground.cs`(새 서비스)
  - `IsUserPresent(element)`: 앱 창 하나가 `IsActive`이고, 뷰어가 속한 창이 보이며(`IsVisible`, 트레이로 `Hide()`된 경우 거짓) 최소화되지 않았으면 참.
  - `Defer(key, action)`: `Application.Activated` 때 한 번 실행(`DispatcherPriority.ApplicationIdle` — 트레이 복원이 끝난 뒤). 같은 key는 덮어써서 여러 번 바뀌어도 한 번만 묻는다.
  - `Cancel(key)`: 감시 중지·탭 닫기(`StopFileWatcher`) 때 취소해 닫힌 뷰어가 붙잡히지 않게 한다.
- 뷰어 4종의 외부 변경 처리에서 "내용이 실제로 바뀌었고 아직 묻지 않은 내용"까지 확인한 뒤, 확인창 직전에 `IsUserPresent`를 검사한다.
  - `TextViewer.External.cs`(`DeferPromptUntilForeground`), `BlockEditorViewer.External.cs`, `MarkdownViewer.xaml.cs`: `_pendingExternalReload = true`로 두고 활성화 때 `ScheduleExternalReload()`. 그때 탭이 보이지 않으면 기존 규칙대로 탭이 활성화될 때 처리.
  - `MonacoViewer.xaml.cs`: 활성화 때 감시 타이머를 다시 돌린다. 확인창에 owner 창을 지정하도록 함께 수정(다른 창 뒤에 숨던 문제).

## 결정
- 판단 시점은 확인창 직전: 자기 저장·같은 내용은 그대로 조용히 무시되고, 실제로 물어야 할 때만 미룬다.
- 활성화 때 파일을 다시 읽어 판단하므로, 백그라운드 동안 여러 번 바뀌어도 최신 내용으로 한 번만 묻고, 원래대로 돌아갔으면 묻지 않는다.

## 검증
- `dotnet build .\Folderss.sln -c Debug` — 오류 0개.
- 수동 확인 필요: ① 파일을 연 채 Folderss를 트레이로 보내고 외부 편집기로 저장 → 확인창 없음 → 트레이에서 열기 시 확인창. ② 다른 프로그램에 포커스가 있을 때 저장 → Folderss 클릭 시 확인창. ③ Folderss에 포커스가 있을 때는 기존처럼 바로 확인창.
