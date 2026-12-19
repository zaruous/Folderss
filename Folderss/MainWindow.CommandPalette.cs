using Folderss.Models;
using Folderss.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace Folderss
{
    // 명령 팔레트(Ctrl+Shift+P, #93). 새 기능을 만들지 않고 ⋯ 메뉴·단축키와 같은 핸들러를 부른다.
    // 플러그인 퍼스펙티브가 보이는 동안에는 ⋯ 메뉴와 같은 규칙(Tag="global"만 사용 가능)으로 폴더 패널 대상 명령을 끈다.
    public partial class MainWindow
    {
        private CommandPaletteWindow _commandPalette;
        private CommandHistory _commandHistory;

        private const string PerspectiveDisabledReason =
            "플러그인 화면에서는 쓸 수 없습니다 — 파일 화면으로 전환한 뒤 실행하세요(Ctrl+F8 또는 \"퍼스펙티브: 파일 화면으로\").";

        private void ShowCommandPalette_Click(object sender, RoutedEventArgs e)
        {
            ShowCommandPalette();
        }

        /// <summary>팔레트를 연다. 이미 열려 있으면 닫는다(같은 단축키로 켜고 끄기).</summary>
        private void ShowCommandPalette()
        {
            if (_commandPalette != null)
            {
                _commandPalette.Close();
                return;
            }

            var history = LoadCommandHistory();
            var palette = new CommandPaletteWindow(
                BuildPaletteCommands(),
                history.RecentIds,
                e => _keyBindingService.Matches(e, "CommandPalette"),
                BuildFolderItemCommands)
            {
                Owner = this
            };
            palette.CommandChosen += command =>
            {
                // 활성 폴더 항목('@')은 폴더마다 달라 최근 기록에 남기지 않는다.
                if (!CommandPaletteFilter.IsFolderItem(command))
                {
                    history.Record(command.Id);
                    SaveCommandHistory(history);
                }
                // 팔레트가 닫히고 메인 창이 다시 활성화된 뒤 실행한다(대화상자를 여는 명령의 소유자·포커스가 맞게).
                Dispatcher.BeginInvoke(new Action(() => RunPaletteCommand(command)), DispatcherPriority.Input);
            };
            palette.Closed += (s, e) => _commandPalette = null;
            _commandPalette = palette;
            palette.Show();
        }

        private CommandHistory LoadCommandHistory()
        {
            if (_commandHistory != null)
                return _commandHistory;
            try
            {
                _commandHistory = CommandHistory.Load(CommandHistory.DefaultPath);
            }
            catch (Exception ex)
            {
                // 최근 명령 순서를 못 읽어도 팔레트는 쓸 수 있다. 원인은 디버그 출력에 남긴다.
                Debug.WriteLine("command-history.txt 읽기 실패: " + ex);
                _commandHistory = new CommandHistory();
            }
            return _commandHistory;
        }

        private static void SaveCommandHistory(CommandHistory history)
        {
            try
            {
                history.Save(CommandHistory.DefaultPath);
            }
            catch (Exception ex)
            {
                // 최근 순서 저장 실패로 명령 실행을 막지 않는다(이번 실행 중에는 메모리 기록이 쓰인다). 원인은 디버그 출력에 남긴다.
                Debug.WriteLine("command-history.txt 저장 실패: " + ex);
            }
        }

        private void RunPaletteCommand(PaletteCommand command)
        {
            try
            {
                command.Execute();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "명령 실행 실패 - " + command.Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        /// <summary>팔레트를 열 때마다 만든다(플러그인·테마·사용자 명령·퍼스펙티브 상태가 바뀌었을 수 있음).</summary>
        private List<PaletteCommand> BuildPaletteCommands()
        {
            var kb = _keyBindingService;
            var inPerspective = IsPluginPerspectiveActive;
            var list = new List<PaletteCommand>();

            // global: ⋯ 메뉴 Tag="global"과 같은 항목 — 플러그인 퍼스펙티브에서도 실행
            void Global(string id, string category, string title, Action run, string shortcutId = null, string keywords = null, string description = null)
            {
                list.Add(new PaletteCommand
                {
                    Id = id,
                    Category = category,
                    Title = title,
                    Keywords = keywords,
                    Description = description,
                    Shortcut = shortcutId == null ? string.Empty : GestureText(kb, shortcutId),
                    Execute = run
                });
            }

            // pane: 활성 폴더 패널·도킹 영역 대상 — 플러그인 퍼스펙티브가 보이는 동안 끈다
            void Pane(string id, string category, string title, Action run, string shortcutId = null, string keywords = null, string description = null)
            {
                Global(id, category, title, run, shortcutId, keywords, description);
                if (inPerspective)
                {
                    var command = list[list.Count - 1];
                    command.IsEnabled = false;
                    command.DisabledReason = PerspectiveDisabledReason;
                }
            }

            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            // ── 열기 ──
            Global("open.file", "열기", "파일 열기…", OpenExternalFileWithDialog, "OpenFile", "open file 파일열기",
                "폴더 패널 밖의 파일을 골라 뷰어 탭으로 엽니다");
            Global("open.path", "열기", "경로 열기…", OpenExternalPathWithPrompt, null, "open path folder 폴더 경로 붙여",
                "파일 또는 폴더 경로를 붙여 넣어 엽니다(파일은 뷰어 탭, 폴더는 새 폴더 패널)");
            Global("file.openInExplorer", "열기", "탐색기로 열기…", OpenExternalPathInExplorerWithPrompt, null,
                "open path explorer reveal 탐색기 폴더 경로 이동 붙여",
                "경로를 Windows 탐색기로 엽니다(활성 패널의 선택 항목·현재 폴더를 미리 채움, 폴더는 그 폴더로 이동, 파일은 선택)");
            Pane("panel.addHome", "패널", "새 패널 추가 (홈 폴더)", () => AddFolderPanel(home), null, "new panel tab add 탭",
                "`+ 새 패널` 탭을 누른 것과 같습니다");
            Pane("panel.addFolder", "패널", "폴더 패널 추가… (폴더 선택)", () => AddFolderPanel_Click(this, null), "AddPanel",
                "new panel open folder 폴더 열기 탭");

            // ── 찾기 ──
            Pane("search.files", "찾기", "파일 찾기", ShowSearchPanel, "ShowSearch", "search find 검색 내용 파일명",
                "파일 이름·내용 검색 창을 엽니다");

            // ── 플러그인(설치된 것마다) ──
            AddPluginCommands(list);

            // ── 파일 작업(활성 패널) ──
            Pane("file.newFolder", "파일", "새 폴더", () => NewFolder_Click(this, null), "NewFolder", "new folder mkdir");
            Pane("file.newFile", "파일", "새 파일", () => NewFile_Click(this, null), "NewFile", "new file touch");
            Pane("file.rename", "파일", "이름 변경", () => Rename_Click(this, null), "Rename", "rename");
            Pane("file.copyToOther", "파일", "반대편 패널로 복사", () => Copy_Click(this, null), null, "copy");
            Pane("file.moveToOther", "파일", "반대편 패널로 이동", () => Move_Click(this, null), "Move", "move");
            Pane("file.undo", "파일", "실행 취소 (파일 작업)", UndoLastFileOperation, "UndoFileOperation", "undo 되돌리기");
            Global("file.jobs", "파일", "파일 작업 진행 창", () => ShowFileJobsWindow(auto: false), null, "jobs queue progress 대기열 진행률");
            Pane("file.lockedBy", "파일", "사용 중인 프로세스 확인…", () => InspectLockedFile_Click(this, null), null, "lock process handle 잠김");
            Pane("file.extract", "파일", "압축 풀기…", () => ExtractArchive_Click(this, null), null, "unzip extract zip");
            Pane("file.compress", "파일", "zip으로 압축…", () => CompressToZip_Click(this, null), null, "zip compress 압축");
            Pane("favorites.add", "즐겨찾기", "즐겨찾기에 추가 (현재 폴더 또는 선택한 파일)",
                () => FavoritesPanel_AddCurrentRequested(this, EventArgs.Empty), null, "favorite bookmark 북마크");

            // ── 비교·도구 ──
            Pane("tools.compareFiles", "도구", "두 파일 비교…", () => CompareFiles_Click(this, null), null, "diff compare 비교");
            Pane("tools.compareFolders", "도구", "폴더 비교…", () => CompareFolders_Click(this, null), null, "diff compare folder 비교");
            Pane("tools.git", "도구", "Git 저장소…", () => ShowGit_Click(this, null), null, "git repository 저장소 커밋");
            Global("tools.capture", "도구", "화면 캡쳐…", () => ScreenCapture_Click(this, null), null, "capture screenshot 스크린샷");

            // ── 패널·보기 ──
            Pane("panel.switchLeft", "패널", "왼쪽 패널로 전환", () => SwitchToAdjacentPane(-1), "SwitchPaneLeft", "switch pane focus");
            Pane("panel.switchRight", "패널", "오른쪽 패널로 전환", () => SwitchToAdjacentPane(1), "SwitchPaneRight", "switch pane focus");
            Pane("panel.maximize", "패널", "패널 최대화 토글", TogglePanelMaximize, "PanelMaximize", "maximize zoom 최대화");
            Pane("panel.back", "패널", "뒤로", () => ActivePane.NavigateBack(), "NavigateBack", "back history");
            Pane("panel.forward", "패널", "앞으로", () => ActivePane.NavigateForward(), "NavigateForward", "forward history");
            Pane("panel.up", "패널", "상위 폴더", () => ActivePane.NavigateUp(), "NavigateUp", "up parent 상위");
            Pane("panel.refresh", "패널", "새로 고침", RefreshBothPanes, "RefreshAlt", "refresh reload");
            Pane("view.treeView", "보기", "트리뷰 표시 전환", () => ToggleTreeView_Click(this, null), null, "tree view 트리");
            Pane("view.favorites", "보기", "즐겨찾기 표시", () => ShowFavorites_Click(this, null), null, "favorites 즐겨찾기");
            Pane("view.console", "보기", "콘솔", ShowConsolePanel, null, "console terminal shell 터미널 명령");
            Pane("view.diskUsage", "보기", "디스크 사용량 보기", () => ShowDiskUsage_Click(this, null), null, "disk usage drive 드라이브 용량");
            Pane("view.diskUsageMini", "보기", "디스크 사용량 미니 패널", () => ShowDiskUsageMini_Click(this, null), null, "disk usage mini");
            Pane("view.resetLayout", "보기", "기본 도킹 배치로 초기화", () => ResetDockLayout_Click(this, null), null, "layout reset dock 레이아웃");
            Global("view.crashReports", "도움말", "크래시 정보…", () => ShowCrashReports_Click(this, null), null, "crash log 오류 로그");

            // ── 퍼스펙티브 ──
            if (_perspectives.Count > 0)
            {
                Global("perspective.next", "퍼스펙티브", "다음 퍼스펙티브 (파일 ↔ 플러그인)", ShowNextPerspective, "NextPerspective", "perspective switch");
                if (inPerspective)
                    Global("perspective.files", "퍼스펙티브", "파일 화면으로", ShowFilePerspective, null, "perspective files 파일");
            }

            // ── 테마(테마마다) ──
            foreach (var theme in ThemeManager.Themes)
            {
                var target = theme;
                var current = ReferenceEquals(theme, ThemeManager.CurrentTheme);
                Global("theme:" + theme.Name, "테마", theme.DisplayName + (current ? " (현재)" : string.Empty),
                    () => ApplyTheme(target), null, "theme color 테마 " + theme.Name);
            }

            // ── 설정·앱 ──
            Global("app.settings", "설정", "설정 열기", () => OpenSettings(this, null), null, "settings preferences options 환경");
            Global("app.shortcuts", "설정", "단축키 설정", () => OpenSettings(this, "Shortcuts"), null, "keyboard shortcuts keybindings 키");
            Global("app.userCommands", "설정", "사용자 명령 추가·편집…", () => OpenSettings(this, "Commands"), null, "user command custom 사용자 명령 추가",
                "명령 팔레트에 나올 프로그램 실행·경로 열기 명령을 관리합니다");
            Global("app.plugins", "설정", "플러그인 관리…", () => OpenSettings(this, "Plugins"), null, "plugin install manage");
            Global("app.about", "Folderss", "Folderss 정보", () => About_Click(this, null), null, "about version 버전");
            Global("app.update", "Folderss", "업데이트 확인", () => CheckUpdate_Click(this, null), null, "update 업데이트");
            Global("app.exit", "Folderss", "종료", () => Exit_Click(this, null), null, "exit quit close");

            // ── 즐겨찾기 목록 ──
            AddFavoriteCommands(list, inPerspective);

            // ── 사용자 명령 ──
            AddUserCommands(list, inPerspective);

            return list;
        }

        /// <summary>즐겨찾기 폴더·파일마다 명령 하나. 즐겨찾기 패널을 더블클릭한 것과 같은 경로(FavoritesPanel_NavigateRequested)로 연다.</summary>
        private void AddFavoriteCommands(List<PaletteCommand> list, bool inPerspective)
        {
            FavoritesConfiguration config;
            try
            {
                config = FavoritesService.Load();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("팔레트: 즐겨찾기 읽기 실패 - " + ex.Message);
                return;
            }

            foreach (var group in config.Groups)
            {
                foreach (var favorite in group.Favorites)
                {
                    if (favorite.IsSpecial || string.IsNullOrWhiteSpace(favorite.Path))
                        continue;

                    var target = favorite;
                    var name = string.IsNullOrWhiteSpace(favorite.Name) ? favorite.Path : favorite.Name;
                    list.Add(new PaletteCommand
                    {
                        Id = "favorite:" + favorite.Path,
                        Category = "즐겨찾기",
                        Title = (favorite.IsFile ? "파일 열기: " : "폴더 이동: ") + name,
                        Keywords = "favorite bookmark 즐겨찾기 " + group.Name + " " + favorite.Path,
                        Description = favorite.Path,
                        IsEnabled = !inPerspective,
                        DisabledReason = inPerspective ? PerspectiveDisabledReason : null,
                        Execute = () => OpenFavoriteFromPalette(target)
                    });
                }
            }
        }

        /// <summary>
        /// '@' 항목: 활성 패널에 지금 보이는 항목 중 최근 수정 파일 10개 + 폴더 전부. 팔레트에서 '@'를 처음 칠 때만 부른다.
        /// 디스크를 다시 읽지 않고(수정일은 패널이 이미 가진 값), 고르면 패널에서 그 항목을 선택한다(실행하지 않음).
        /// </summary>
        private IReadOnlyList<PaletteCommand> BuildFolderItemCommands()
        {
            var list = new List<PaletteCommand>();
            var pane = ActivePane;
            if (pane == null)
                return list;
            var inPerspective = IsPluginPerspectiveActive;

            var items = CommandPaletteFilter.SelectFolderItems(pane.CurrentItems, i => i.IsDirectory, i => i.ModifiedAt,
                CommandPaletteFilter.MaxFolderItemFiles);
            foreach (var item in items)
            {
                if (string.IsNullOrEmpty(item.FullPath))
                    continue;
                var path = item.FullPath;
                list.Add(new PaletteCommand
                {
                    Id = CommandPaletteFilter.FolderItemIdPrefix + path,
                    Category = item.IsDirectory ? "폴더" : "파일",
                    Title = item.Name,
                    Description = pane.CurrentPath,
                    IsEnabled = !inPerspective,
                    DisabledReason = inPerspective ? PerspectiveDisabledReason : null,
                    Execute = () => pane.SelectAndScrollTo(path)
                });
            }
            return list;
        }

        private void OpenFavoriteFromPalette(FavoriteLocation favorite)
        {
            var exists = favorite.IsFile ? File.Exists(favorite.Path) : Directory.Exists(favorite.Path);
            if (!exists)
            {
                MessageBox.Show(this, favorite.IsFile ? "즐겨찾기 파일이 존재하지 않습니다." : "즐겨찾기 폴더가 존재하지 않습니다.",
                    "Folderss", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            FavoritesPanel_NavigateRequested(this, new Controls.FavoriteNavigateEventArgs(favorite.Path, favorite.IsFile));
        }

        private void AddPluginCommands(List<PaletteCommand> list)
        {
            var errors = new List<string>();
            IReadOnlyList<PluginManifest> plugins;
            try
            {
                plugins = PluginManager.ListInstalled(errors).ToList();
            }
            catch (Exception ex)
            {
                plugins = Array.Empty<PluginManifest>();
                errors.Add(ex.Message);
            }

            foreach (var manifest in plugins)
            {
                var target = manifest;
                var open = FindPerspective(manifest.Id) != null;
                list.Add(new PaletteCommand
                {
                    Id = "plugin:" + manifest.Id,
                    Category = "플러그인",
                    Title = manifest.DisplayName + (open ? " (열림 — 전환)" : " 열기"),
                    Keywords = "plugin " + manifest.Id,
                    Description = string.IsNullOrWhiteSpace(manifest.Description) ? manifest.Id + " " + manifest.Version : manifest.Description,
                    Execute = () => RunPlugin(target)
                });
            }

            if (errors.Count > 0)
            {
                list.Add(new PaletteCommand
                {
                    Id = "plugin.errors",
                    Category = "플러그인",
                    Title = string.Format("읽지 못한 플러그인 {0}개", errors.Count),
                    IsEnabled = false,
                    DisabledReason = string.Join(" / ", errors)
                });
            }
        }

        private void AddUserCommands(List<PaletteCommand> list, bool inPerspective)
        {
            string error;
            var commands = UserCommandStore.Load(UserCommandStore.DefaultPath, out error);
            if (error != null)
            {
                list.Add(new PaletteCommand
                {
                    Id = "user.loadError",
                    Category = "사용자",
                    Title = "사용자 명령 파일을 읽지 못했습니다",
                    IsEnabled = false,
                    DisabledReason = UserCommandStore.FileName + ": " + error
                });
                return;
            }

            foreach (var command in commands)
            {
                var target = command;
                var usesPanel = UsesPanelContext(command);
                var isOpen = command.Kind == UserCommand.KindOpen;
                list.Add(new PaletteCommand
                {
                    Id = "user:" + command.Id,
                    Category = "사용자",
                    Title = command.Name,
                    Keywords = "user custom " + command.Target,
                    Description = (isOpen ? "열기: " : "실행: ") + command.Target +
                                  (isOpen || string.IsNullOrWhiteSpace(command.Arguments) ? string.Empty : " " + command.Arguments),
                    // 폴더 패널 값(치환자·기본 작업 폴더·폴더 열기)을 쓰는 명령은 ⋯ 메뉴 규칙과 같이 퍼스펙티브에서 끈다.
                    IsEnabled = !(inPerspective && usesPanel),
                    DisabledReason = inPerspective && usesPanel ? PerspectiveDisabledReason : null,
                    Execute = () => RunUserCommand(target)
                });
            }
        }

        /// <summary>활성 폴더 패널 상태를 쓰는 사용자 명령인지(치환자, 비운 작업 폴더, 경로 열기 → 폴더 패널).</summary>
        private static bool UsesPanelContext(UserCommand command)
        {
            if (command.Kind == UserCommand.KindOpen)
                return true;
            if (string.IsNullOrWhiteSpace(command.WorkingDirectory))
                return true;
            var text = (command.Target + " " + command.Arguments + " " + command.WorkingDirectory).ToLowerInvariant();
            return UserCommandExpander.Placeholders.Any(text.Contains);
        }

        private UserCommandContext CreateUserCommandContext()
        {
            var active = ActivePane;
            var other = TargetPane;
            var selected = active == null || active.IsInArchive
                ? new List<string>()
                : active.SelectedItems.Select(item => item.FullPath).ToList();
            return new UserCommandContext
            {
                CurrentFolder = active?.FileSystemPath,
                OtherFolder = other != null && !ReferenceEquals(other, active) ? other.FileSystemPath : null,
                SelectedPaths = selected
            };
        }

        /// <summary>사용자 명령 실행: 프로그램 실행(셸 실행 — .exe·.bat·문서·URL 모두) 또는 경로 열기(파일은 뷰어 탭, 폴더는 새 폴더 패널).</summary>
        private void RunUserCommand(UserCommand command)
        {
            var context = CreateUserCommandContext();
            string error;
            var target = UserCommandExpander.Expand(command.Target, context, out error);
            string arguments = null;
            string workingDirectory = null;
            if (error == null && command.Kind == UserCommand.KindRun)
                arguments = UserCommandExpander.Expand(command.Arguments, context, out error);
            if (error == null && command.Kind == UserCommand.KindRun)
                workingDirectory = string.IsNullOrWhiteSpace(command.WorkingDirectory)
                    ? context.CurrentFolder
                    : UserCommandExpander.Expand(command.WorkingDirectory, context, out error);
            if (error != null)
            {
                MessageBox.Show(this, error, "사용자 명령 - " + command.Name, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            target = (target ?? string.Empty).Trim().Trim('"');
            if (command.Kind == UserCommand.KindOpen)
            {
                if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                {
                    Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
                    return;
                }
                if (!File.Exists(target) && !Directory.Exists(target))
                {
                    MessageBox.Show(this, "경로가 없습니다: " + target, "사용자 명령 - " + command.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                OpenExternalPaths(new[] { target });
                return;
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = target,
                Arguments = arguments ?? string.Empty,
                UseShellExecute = true
            };
            if (!string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory))
                startInfo.WorkingDirectory = workingDirectory;
            Process.Start(startInfo);
        }
    }
}
