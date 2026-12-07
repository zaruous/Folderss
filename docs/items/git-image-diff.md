# Git 창: 이미지 파일은 diff 대신 변경 전/후 그림으로

- GitHub 이슈: #90 "Git 기능 개선"
- 상태: Done — v1.9.6 릴리스, 사용자 확인 (이전: Ready for Verification)
- 브랜치: `feature/90-git-image-diff`

## 요구사항

- ASIS: 이미지 파일 하나를 고르면 변경 사항에 "추적 안 됨"이 표시되고 내용은 안 보인다. 일반 텍스트 파일은 변경점을 보여 준다.
- TOBE: 바이너리 중 이미지는 현재 그림으로 보여 줄 것. 가능하면 변경 전/후를 따로 표시.

## 원인

- "추적 안 됨"은 바이너리 판정 문구가 아니라 **실제 상태 표시**였다. `GitView.ShowUnstagedDiffAsync`가 추적 안 되는 파일(새 파일)에 제목
  `추적 안 됨 (새 파일): <경로>`를 붙이고 `diff --no-index -- /dev/null <경로>`를 돌린다. 재현 저장소에서 새 png의 출력은
  `diff --git …` / `new file mode` / `index …` / `Binary files /dev/null and b/a.png differ` 머리줄뿐이라 화면에는 제목과 머리줄만 남는다.
- 이미 추적 중인 이미지를 고쳐도 제목만 `작업 트리 ↔ 인덱스`로 바뀌고 본문은 `Binary files a/a.png and b/a.png differ` 한 줄이다.
  즉 문제의 본질은 "git이 이미지를 바이너리로 보고 내용을 diff하지 않는데, 화면이 그 대신 보일 것이 없다"는 것.
- `GitEncodingDiff`는 UTF-16/32 BOM 파일만 텍스트로 다시 비교하고 진짜 바이너리는 그대로 둔다.

## 설계·결정

- 판정: 확장자. `FilePreviewService.IsImage`(폴더 패널 미리보기 목록: bmp gif ico jpeg jpg png tif tiff) + WIC로 읽히는 webp jfif jxr wdp dib.
  svg는 텍스트라 기존 diff 유지. 파일 하나 비교(`GitDiffRequest.Paths` 1~2개)만 — 커밋·범위 전체 diff는 여러 파일이라 그대로 텍스트.
  이름 변경은 변경 전/후 중 하나라도 이미지면 그림.
- 기준 rev는 **텍스트 diff와 똑같이** 요청의 `OldSide/NewSide`를 쓴다(새 규칙을 만들지 않음):
  | 목록 | 변경 전 | 변경 후 |
  |---|---|---|
  | 변경됨(수정) | 인덱스 `:path` | 작업 트리 |
  | 변경됨(추적 안 됨) | 없음 → "새 파일" | 작업 트리 |
  | 스테이지됨 | `HEAD:원래 경로` | 인덱스 `:path` |
  | 로그 `diff 보기` | 첫 부모 | 커밋(최초 커밋은 변경 전 없음) |
  | 브랜치 비교 `diff 보기` | `기준...대상`이면 merge-base, `기준 대상`이면 기준 끝 | 대상 끝 |
  | 두 파일 비교 창 | 왼쪽 파일 | 오른쪽 파일 |
- 표시: diff 칸(`GitDiffView`) 안에 그림 칸을 두어 Git 창의 모든 diff 칸(변경 사항·로그·브랜치)과 두 파일 비교 창이 같이 쓴다.
  양옆 칸마다 제목(`변경 전 · 인덱스(스테이지)` / `변경 후 · 작업 트리  — 변경`), 픽셀 크기·파일 크기(이름 변경이면 경로), 그림(Uniform, DownOnly — 작은 그림은 키우지 않음).
  새 파일은 변경 후 칸만, 삭제는 변경 전 칸만 보이고 제목 끝에 `새 파일`/`삭제됨`. 바이트가 같으면(이름만 바뀜) `내용 같음`.
- 로그·브랜치 비교의 기본 "코드" 보기와 변경 없는 파일 보기도 이미지는 그 시점 그림 하나(`LoadImageContentAsync`).
- 읽기: 인덱스·리비전은 LibGit2Sharp(실패 시 `git cat-file -s` + `cat-file blob`), 작업 트리는 공유 읽기. 저장된 바이트 그대로(필터 없음 — LFS는 포인터라 "읽지 못했습니다").
- 디코드: 메모리 스트림 + `BitmapDecoder`(OnLoad) + Freeze, 스레드 풀에서. 파일 잠금 없음. 아이콘은 가장 큰 프레임, 긴 변 4096 초과는 줄여서 디코드,
  1억 픽셀 초과는 디코드 안 함, 한쪽 30MB 초과는 크기만. 코덱 없음·손상은 칸 안에 문구.
- 그림 모드에서는 보기 모드 콤보·HTML 보고서를 숨긴다(줄 단위 개념이 없음). 외부 도구 버튼은 둔다(Beyond Compare 등 이미지 비교 도구).
- 이미지가 아닌 바이너리(파일 하나 비교): `Binary files … differ` 줄 뒤에 `# 바이너리 파일 (12.0 KB → 15.0 KB)` / `(새 파일, 3.0 KB)` / `(삭제됨, …)` 줄을 끼운다. 크기만 읽는다.
- 선택지가 있는 기능이 아니라(보기 방식 하나) 대화상자·설정은 두지 않았다. 겹쳐 보기·차이 강조(픽셀 diff)는 범위 밖.

## 구현

- `Folderss/Services/GitImageDiff.cs`(신규, WPF 없음): `IsImagePath`, `IsImageRequest`, `SidePaths`, `ObjectSpec`, `DescribeSide`, `FormatSize`,
  `DescribeChange`, `DescribeBinary`, `HasBinaryLine`, `AnnotateBinary`, `ResolveOldSideAsync`(merge-base, libgit2 → CLI), `ReadSidesAsync`, `ReadSideAsync`.
- `Folderss/Controls/GitDiffView.xaml(.cs)`: `ImagePane`(양옆 칸), `LoadImageDiffAsync`, `LoadImageContentAsync`, `Decode`. `ShowSplit`이 그림 칸을 숨겨
  기존 줄 보기 경로로 바뀌면 그림이 사라지고 메모리를 놓는다. 늦게 온 결과는 기존 요청 번호(`_requestId`)로 버린다.
- `Folderss/GitView.xaml.cs`: `LoadDiffAsync` 앞에서 이미지 요청이면 그림으로, 바이너리 줄이 남은 파일 하나 diff는 크기 안내 추가.
  `ShowRevisionContentAsync`·`ShowUnchangedContent`의 이미지 분기.
- `Folderss/FileCompareWindow.cs`: 두 이미지 비교도 그림으로(왼쪽/오른쪽).
- 테마: 새 색 없음. `PrimaryText`·`SecondaryText`·`BorderBrush`·`PanelBackground` DynamicResource만.

## 검증

- `dotnet build .\Folderss.sln -c Debug` — 오류 0, Exit 0.
- `dotnet test tests/Folderss.SearchTests --filter GitImageDiffTests` — 28개 통과.
  - 순수 로직: 확장자 판정, 이미지 요청 판정(커밋 전체·범위는 제외), 양쪽 경로(이름 변경), 요청별 기준 rev, 객체 지정, 쪽 이름, 크기 문구, 변경 종류, 바이너리 줄 주석(hunk 안 글은 무시).
  - 실제 임시 git 저장소: 스테이지된 변경 + 작업 트리 변경이 겹친 파일에서 작업 트리 ↔ 인덱스 / 인덱스 ↔ HEAD 바이트, 추적 안 됨(변경 전 없음),
    작업 트리 삭제(변경 후 없음), 크기만 읽기, 최초 커밋, `git mv` 이름 변경(원래 경로), 부모 ↔ 커밋, `main...topic` merge-base, 두 끝 비교의 삭제.
- 전체 `dotnet test tests/Folderss.SearchTests` — 통과 1255, 건너뜀 5, 실패 0.
- 디코드: 별도 콘솔(WPF)로 `Decode`와 같은 코드를 스레드 풀에서 실행 — 320×200 png, 6000×3000 png(4096×2048로 줄여 디코드), gif, 앱 아이콘(256×256 프레임 선택) 성공, 깨진 바이트는 문구.
- 미검증(수동 확인 필요): 실제 Git 창 화면 배치·테마별 색, 빠른 연속 선택, webp(코덱 유무에 따름), Git LFS 저장소.
