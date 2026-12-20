# 플러그인 계약 1.1: 본체 환경(글꼴·테마·버전)과 설정 변경 알림

상태: Ready for Verification (본체). 템플릿(Folderss-oracle-db-helper) 반영은 다음 단계.

## 요청
본체에서 설정한 글꼴 정보를 플러그인이 확인할 수 있는 함수, 그리고 나중에 추가되는 본체 환경을 플러그인 템플릿이 참고할 수 있는 인터페이스·함수·설정값.

## 설계 원칙
- 값은 기존 `GetAppSettings()` 사전에 **키로 추가**한다 — 계약 형식이 바뀌지 않고, 구버전 본체에서는 키가 없을 뿐이다. 이후 환경도 같은 방식.
- 알림만 **별도 인터페이스** `IHostSettingsEvents`. `IPluginManager`에 넣으면 플러그인 6개 저장소의 UI 테스트 가짜 호스트(`PluginUnderTest`, `IPluginManager` 직접 구현)가 계약 갱신 때 깨진다.
- 플러그인은 계약을 직접 부르지 않고 템플릿의 `HostEnvironment` 창구를 거친다(다음 단계).

## 구현 (본체)
- 계약 `Folderss.PluginContract`
  - `IHostSettingsEvents { event EventHandler AppSettingsChanged; }` 추가, `GetAppSettings` 주석에 1.1 키.
  - csproj `<Version>1.1.0</Version>`, `<AssemblyVersion>1.0.0.0</AssemblyVersion>` 고정. Version만 올리면 AssemblyVersion도 1.1.0.0이 되어, 1.1로 빌드한 플러그인이 1.0 본체에서 로드조차 되지 않는다(.NET은 낮은 버전으로 대체하지 않음).
    AssemblyVersion을 지정하면 파일 버전도 1.0.0.0으로 따라가므로, 본체는 InformationalVersion(`1.1.0+커밋`)의 "+" 앞을 계약 버전으로 쓴다.
- `GetAppSettings` 새 키(1.1): `host.version`, `host.contractVersion`, `font.family`(실제 적용 글꼴), `font.familyIsCustom`, `font.size`(실제 적용 크기, "." 소수점), `font.sizeIsCustom`, `theme.isDark`.
  - `Services/PluginAppSettings.cs`: `PluginHostEnvironment`(값만 담는 형식) + `Build(..., host)`.
  - `PluginHost.CurrentEnvironment()`: `AppFontManager.EffectiveFamilyName`(받지 않은 내려받는 글꼴이면 테마 글꼴)·`EffectiveBaseFontSize`, `!ThemeInfo.IsLight`.
- 리소스 키 `AppBaseFontSize`(`AppFontManager.BaseFontSizeKey`): 늘 있음 — 사용자 크기, 없으면 13. 기존 `AppFontSize`는 기본값일 때 없어져 연결한 창이 WPF 기본(약 12)으로 떨어지므로 플러그인용으로 따로 둠.
- 알림: `PluginManager.NotifyAppSettingsChanged()` — `ThemeManager.ApplyTheme`(테마가 실제로 바뀔 때)·설정 창 저장 끝에서 호출. 같은 순간의 여러 호출(저장 → 테마 적용)을 `Background` 우선순위 한 번으로 묶고, 로드된 플러그인 호스트마다 처리기를 하나씩 호출(예외는 `plugin-log.txt`만).
- `samples/HelloPlugin`: 본체 테마·글꼴·크기·계약 버전 표시, `Loaded`/`Unloaded`에 맞춘 구독·해제, 구버전 본체 `TypeLoadException` 격리 패턴.

## 결정
- 키 이름: 기존(`theme`, `console.fontSize`)에 맞춰 `font.*`, `theme.isDark`, `host.*`.
- 알림 범위: 설정 창 저장 전체 + 테마 변경을 하나의 이벤트로(무엇이 바뀌었는지는 플러그인이 다시 읽어 비교). 키가 늘어도 계약을 바꿀 필요가 없다.
- 기존 플러그인은 고칠 필요 없음(추가만). 자체 창에 `FontSize = 13`을 직접 넣은 플러그인(mes-launcher, oracle-data-migration, oracle-db-helper)은 `AppBaseFontSize`로 바꾸면 크기까지 따라감 — 선택.
- `docs/plugin-development.md` 12절 계약 버전 정책 갱신: 같은 주 버전 안에서는 새 계약으로 빌드한 플러그인도 구버전 본체에 설치·로드되고, 새 기능은 있는지 확인한 뒤 쓴다.

## 검증
- `dotnet build .\Folderss.sln -c Debug` — 오류 0개. `dotnet build samples/HelloPlugin` — 경고·오류 0개.
- 빌드된 계약 DLL: AssemblyVersion `1.0.0.0`, InformationalVersion `1.1.0+…`.
- `dotnet test tests/Folderss.SearchTests --filter "PluginSessionTests|GeneralSettingsTests|ThemeFileTests"` — 37개 통과
  (1.1 키 목록·값, de-DE에서도 `font.size` "." 소수점, 계약 AssemblyVersion 주 버전 고정).
- 수동 확인 필요: HelloPlugin을 등록해 열고 ① 정보 줄에 글꼴·크기·계약 1.1.0 표시 ② 설정 창 일반 탭에서 글꼴·크기 바꿔 저장 → 정보 줄 갱신 ③ 테마 변경 → 갱신 ④ 플러그인 창을 닫은 뒤 설정 저장해도 오류 없음.

## 다음 단계
- 템플릿(Folderss-oracle-db-helper): `contract/` 복사본 갱신, `Ui/HostEnvironment.cs`(형식 있는 창구: 버전·`Supports(key)`·테마·`HostFont`·`Get*`·`Changed`), `Theme.ApplyWindow`의 `FontSize = 13` → `AppBaseFontSize` 연결(없으면 13), README·CLAUDE.md 글꼴 규칙.
