using Folderss.Models;
using Folderss.Plugins;
using Folderss.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace Folderss
{
    public class ViewerMappingItem : System.ComponentModel.INotifyPropertyChanged
    {
        private string _viewerKey;
        public string Extension { get; set; }
        public string DefaultViewerKey { get; set; }
        public string DefaultViewerDisplayName { get; set; }
        public bool IsBuiltInDefault { get; set; }
        public string ViewerKey
        {
            get { return _viewerKey; }
            set { _viewerKey = value; PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ViewerKey))); }
        }
        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
    }

    public class PluginListItem
    {
        public PluginManifest Manifest { get; set; }
        public string Name { get { return Manifest.DisplayName; } }
        public string Version { get { return Manifest.Version; } }
        public string Id { get { return Manifest.Id; } }
        public string Status { get; set; }

        /// <summary>플러그인이 아닌 기본 기능(Git) 행. 표시 방식만 바꿀 수 있고 제거·업데이트할 수 없다.</summary>
        public bool IsBuiltIn { get; set; }

        /// <summary>설정 창이 저장할 때까지 들고 있는 표시 방식 사전(id → popup/main). 콤보에서 바꾸면 여기에 쓴다.</summary>
        internal IDictionary<string, string> DisplayModes { get; set; }

        public string DisplayMode
        {
            get
            {
                string mode;
                if (Manifest.PopupOnly)
                    return PluginDisplayStore.Popup;
                return DisplayModes != null && DisplayModes.TryGetValue(Id, out mode) ? mode : PluginDisplayStore.Popup;
            }
            set
            {
                if (!Manifest.PopupOnly && DisplayModes != null && PluginDisplayStore.IsKnown(value))
                    DisplayModes[Id] = value;
            }
        }

        /// <summary>plugin.json <c>popupOnly</c>면 표시 방식을 바꿀 수 없다.</summary>
        public bool CanChangeDisplayMode { get { return !Manifest.PopupOnly; } }

        public string DisplayModeToolTip
        {
            get
            {
                return Manifest.PopupOnly
                    ? "이 플러그인은 자기 창을 직접 다루므로 팝업 창으로만 열립니다(plugin.json popupOnly)."
                    : "팝업 창: 실행할 때마다 별도 창. 메인 창: 제목 표시줄의 전환 버튼으로 파일 화면과 오가며, 닫을 때까지 화면 상태가 유지됩니다(Ctrl+F8). 저장 후 다음 실행부터 적용.";
            }
        }
    }

    public class ViewerOption
    {
        public string Key { get; set; }
        public string DisplayName { get; set; }
    }

    public class ConsoleProfileOption
    {
        public string Key { get; set; }
        public string DisplayName { get; set; }
    }

    public partial class SettingsWindow : Window
    {
        private readonly KeyBindingService _service;
        private readonly ViewerConfigService _viewerConfig;
        private readonly ObservableCollection<KeyBindingEntry> _workingBindings;
        private readonly ObservableCollection<ViewerMappingItem> _workingMappings;
        private readonly ObservableCollection<OpenWithEntry> _workingOpenWith;
        private readonly ConsoleSettings _workingConsoleSettings;
        private readonly ObservableCollection<ConsoleCommandProfile> _workingConsoleProfiles;
        private readonly ObservableCollection<ConsoleProfileOption> _consoleProfileOptions;
        private string _editingOpenWithId;
        private string _editingConsoleProfileKey;
        private bool _initializingTheme;
        /// <summary>취소하면 되돌릴 테마. 창을 열 때의 테마이고, 적용을 누르면 그때의 테마로 바뀐다.</summary>
        private ThemeInfo _originalTheme;
        private readonly GitSettings _workingGit;
        public IReadOnlyList<ViewerOption> ViewerOptions { get; }

        /// <summary>설정 > 플러그인 표시 방식 콤보 항목.</summary>
        public IReadOnlyList<ViewerOption> PluginDisplayOptions { get; } = new List<ViewerOption>
        {
            new ViewerOption { Key = PluginDisplayStore.Popup, DisplayName = "팝업 창" },
            new ViewerOption { Key = PluginDisplayStore.Main, DisplayName = "메인 창 (퍼스펙티브)" }
        };

        /// <summary>표시 방식 작업 사본. 저장 버튼에서 plugins\display.json에 쓴다.</summary>
        private readonly Dictionary<string, string> _workingPluginDisplay = LoadPluginDisplayModes();

        private static Dictionary<string, string> LoadPluginDisplayModes()
        {
            try
            {
                return PluginDisplayStore.Load(PluginManager.PluginsDirectory);
            }
            catch (InvalidDataException)
            {
                // 깨진 파일은 저장할 때 덮어쓴다(값이 기본=팝업으로 돌아갈 뿐 플러그인 데이터는 없다).
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>저장·적용을 누른 뒤의 Git 설정(파일 저장이 실패해도 이번 실행에는 적용할 값). 저장 전이면 null.</summary>
        public GitSettings SavedGitSettings { get; private set; }

        /// <summary>저장·적용을 누른 뒤의 비교(diff) 설정. 저장 전이면 null.</summary>
        public DiffSettings SavedDiffSettings { get; private set; }

        /// <summary>적용을 눌러 저장했다(창은 열려 있음). 소유자가 열린 Git 창·비교 창 등에 반영한다 — 저장 후 창이 닫힐 때와 같은 처리.</summary>
        public event EventHandler Applied;

        private readonly DiffSettings _workingDiff;
        private readonly CaptureSettings _workingCapture = CaptureSettingsService.Load();
        private readonly NetworkSettings _workingNetwork = NetworkSettingsService.Current.Clone();
        private readonly PathCopySettings _workingPathCopy = PathCopySettingsService.Current.Clone();
        private readonly ObservableCollection<CertificateSummary> _networkCertificates = new ObservableCollection<CertificateSummary>();

        private static readonly (GitBaseFolderMode Value, string Text)[] GitBaseFolderChoices =
        {
            (GitBaseFolderMode.SelectedFolderFirst, "선택한 폴더 우선 (없으면 현재 폴더)"),
            (GitBaseFolderMode.CurrentFolder, "항상 패널의 현재 폴더")
        };

        private static readonly (GitPullMode Value, string Text)[] GitPullChoices =
        {
            (GitPullMode.FastForwardOnly, "fast-forward만 (--ff-only, 권장)"),
            (GitPullMode.Merge, "병합 허용 (--no-rebase)"),
            (GitPullMode.Rebase, "rebase (--rebase)"),
            (GitPullMode.UseGitConfig, "git 설정 따름 (pull.rebase / pull.ff)")
        };

        private static readonly (GitFallbackEncoding Value, string Text)[] DiffEncodingChoices =
        {
            (GitFallbackEncoding.None, "사용 안 함 — BOM 없으면 UTF-8 (기본)"),
            (GitFallbackEncoding.Cp949, "CP949 (EUC-KR)"),
            (GitFallbackEncoding.SystemAnsi, "시스템 기본 코드 페이지 (한국어 Windows: CP949)")
        };

        private static readonly (GitDiffViewMode Value, string Text)[] DiffViewChoices =
        {
            (GitDiffViewMode.ChangesOnly, "변경점만 (git 기본 문맥, 보통 3줄)"),
            (GitDiffViewMode.Context10, "변경점 + 앞뒤 10줄"),
            (GitDiffViewMode.FullFile, "전체 파일 (변경 줄은 색으로 표시)"),
            (GitDiffViewMode.FullContent, "변경 전/후 전체 내용 (양옆, 변경 표시 없음)")
        };

        private static readonly (GitDiffToolMode Value, string Text)[] DiffToolChoices =
        {
            (GitDiffToolMode.None, "사용 안 함 (내장 diff만)"),
            (GitDiffToolMode.GitConfig, "git 설정의 difftool 사용"),
            (GitDiffToolMode.Custom, "직접 지정 (실행 파일 + 인수)")
        };

        public SettingsWindow(KeyBindingService service) : this(service, new ViewerConfigService()) { }

        public SettingsWindow(KeyBindingService service, ViewerConfigService viewerConfig, GitSettings gitSettings = null,
            DiffSettings diffSettings = null)
        {
            _service = service;
            _viewerConfig = viewerConfig;
            ViewerOptions = ViewerConfigService.GetViewerKeys()
                .Select(key => new ViewerOption { Key = key, DisplayName = ToViewerDisplayName(key) })
                .ToList();
            _workingBindings = new ObservableCollection<KeyBindingEntry>(
                service.Bindings.Select(b => b.Clone()));

            _workingMappings = new ObservableCollection<ViewerMappingItem>(
                viewerConfig.GetMappingRows()
                    .Select(row => new ViewerMappingItem
                    {
                        Extension = row.Extension,
                        ViewerKey = row.ViewerKey,
                        DefaultViewerKey = row.DefaultViewerKey,
                        DefaultViewerDisplayName = string.IsNullOrEmpty(row.DefaultViewerKey)
                            ? "System Default"
                            : ToViewerDisplayName(row.DefaultViewerKey),
                        IsBuiltInDefault = row.IsBuiltInDefault
                    }));

            _workingOpenWith = new ObservableCollection<OpenWithEntry>(
                OpenWithService.GetAll().Select(e => e.Clone()));
            _workingConsoleSettings = ConsoleSettingsService.Load().Clone();
            _workingConsoleProfiles = new ObservableCollection<ConsoleCommandProfile>(
                _workingConsoleSettings.CustomProfiles.Select(profile => profile.Clone()));
            _consoleProfileOptions = new ObservableCollection<ConsoleProfileOption>();

            _originalTheme = ThemeManager.CurrentTheme;
            _workingGit = (gitSettings ?? GitSettingsService.Load()).Clone();
            _workingDiff = (diffSettings ?? DiffSettingsService.Load()).Clone();

            InitializeComponent();
            DataContext = this;

            ShortcutList.ItemsSource = _workingBindings;
            ViewerMappingList.ItemsSource = _workingMappings;
            OpenWithList.ItemsSource = _workingOpenWith;
            NewViewerCombo.SelectedValue = ViewerConfigService.SystemDefaultKey;
            MarkdownDefaultViewCombo.ItemsSource = new[]
            {
                new ViewerOption { Key = MarkdownViewSwitch.DefaultFollowMapping, DisplayName = "확장자 매핑을 따름" },
                new ViewerOption { Key = MarkdownViewSwitch.ViewBlocks, DisplayName = "블록 편집 (기본값)" },
                new ViewerOption { Key = MarkdownViewSwitch.ViewPreview, DisplayName = "미리보기 (Markdown 뷰어)" },
            };
            MarkdownDefaultViewCombo.SelectedValue = MarkdownViewSettings.Shared.DefaultView;
            ConsoleProfileList.ItemsSource = _workingConsoleProfiles;
            ConsoleDefaultProfileCombo.ItemsSource = _consoleProfileOptions;
            ConsoleFontSizeBox.Text = _workingConsoleSettings.FontSize.ToString();
            RefreshConsoleProfileOptions();
            ConsoleDefaultProfileCombo.SelectedValue = _workingConsoleSettings.PreferredProfileKey;
            ConsoleProfileShellKindCombo.SelectedIndex = 0;
            ClearConsoleProfileForm();
            ClearOpenWithForm();
            InitializeMonacoLanguageSettings();
            InitializeUserCommands();

            _initializingTheme = true;
            BuildThemeList();
            _initializingTheme = false;

            InitializeGitPanel();
            InitializeDiffPanel();
            InitializeCapturePanel();
            InitializeGeneralPanel();
            InitializeNetworkPanel();
            InitializePathCopyPanel();
            InitializePluginPages();

            TabNav.SelectedIndex = 0;
        }

        /// <summary>지정한 탭(ListBoxItem Tag)을 연다. 예: Git 창의 설정 버튼 → "Git".</summary>
        public void SelectTab(string tag)
        {
            var item = TabNav.Items.OfType<ListBoxItem>().FirstOrDefault(i => (i.Tag as string) == tag);
            if (item != null)
                TabNav.SelectedItem = item;
        }

        // ── Git ─────────────────────────────────────────────────────────────

        private void InitializeGitPanel()
        {
            GitPathBox.Text = _workingGit.GitExecutablePath;
            var saved = GitCommandRunner.ConfiguredGitPath;
            GitCommandRunner.ConfiguredGitPath = string.Empty;
            var detected = GitCommandRunner.FindGit();
            GitCommandRunner.ConfiguredGitPath = saved;
            GitDetectedText.Text = detected != null ? "자동 탐색 결과: " + detected : "자동 탐색으로 git을 찾지 못했습니다. Git for Windows(2.26 이상)를 설치하거나 경로를 지정하세요.";

            FillCombo(GitBaseFolderCombo, GitBaseFolderChoices.Select(c => c.Text), Array.FindIndex(GitBaseFolderChoices, c => c.Value == _workingGit.BaseFolderMode));
            FillCombo(GitPullModeCombo, GitPullChoices.Select(c => c.Text), Array.FindIndex(GitPullChoices, c => c.Value == _workingGit.PullMode));
            GitScanDepthBox.Text = _workingGit.ScanDepth.ToString();
            GitExcludedBox.Text = string.Join(Environment.NewLine, _workingGit.ExcludedFolders);
            GitLogLimitBox.Text = _workingGit.LogLimit.ToString();
            GitLogAllCheck.IsChecked = _workingGit.LogAllBranches;
        }

        // ── 비교(diff) ──────────────────────────────────────────────────────

        private void InitializeDiffPanel()
        {
            FillCombo(DiffViewModeCombo, DiffViewChoices.Select(c => c.Text), Array.FindIndex(DiffViewChoices, c => c.Value == _workingDiff.DiffViewMode));
            DiffIgnoreWhitespaceCheck.IsChecked = _workingDiff.IgnoreWhitespace;
            FillCombo(DiffFallbackEncodingCombo, DiffEncodingChoices.Select(c => c.Text), Array.FindIndex(DiffEncodingChoices, c => c.Value == _workingDiff.FallbackEncoding));
            FillCombo(DiffToolPresetCombo, DiffSettingsService.DiffToolPresets.Select(p => p.Name), 0);
            // 저장된 도구에 맞는 프리셋을 고른 상태로 연다. 맞는 것이 없으면(직접 고른 다른 도구) 비워 둔다.
            DiffToolPresetCombo.SelectedIndex = DiffSettingsService.FindPresetIndex(_workingDiff.DiffToolPath);
            DiffToolPathBox.Text = _workingDiff.DiffToolPath;
            DiffToolArgsBox.Text = _workingDiff.DiffToolArguments;
            FillCombo(DiffToolModeCombo, DiffToolChoices.Select(c => c.Text), Array.FindIndex(DiffToolChoices, c => c.Value == _workingDiff.DiffToolMode));
            UpdateDiffToolPanels();
        }

        private static void FillCombo(ComboBox combo, IEnumerable<string> items, int selectedIndex)
        {
            combo.ItemsSource = items.ToList();
            combo.SelectedIndex = Math.Max(0, selectedIndex);
        }

        private void DiffToolModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateDiffToolPanels();
        }

        private void UpdateDiffToolPanels()
        {
            if (DiffCustomToolPanel == null || DiffGitConfigToolHint == null)
                return;
            var mode = DiffToolChoices[Math.Max(0, DiffToolModeCombo.SelectedIndex)].Value;
            DiffCustomToolPanel.Visibility = mode == GitDiffToolMode.Custom ? Visibility.Visible : Visibility.Collapsed;
            DiffGitConfigToolHint.Visibility = mode == GitDiffToolMode.GitConfig ? Visibility.Visible : Visibility.Collapsed;
        }

        private void DiffToolPresetApply_Click(object sender, RoutedEventArgs e)
        {
            var index = DiffToolPresetCombo.SelectedIndex;
            if (index < 0)
                return;
            var preset = DiffSettingsService.DiffToolPresets[index];
            var path = preset.ResolvePath();
            DiffToolPathBox.Text = path;
            DiffToolArgsBox.Text = preset.Arguments;
            if (!File.Exists(path) || !string.IsNullOrEmpty(preset.Note))
            {
                MessageBox.Show(this,
                    (File.Exists(path) ? string.Empty : preset.Name + "을(를) 기본 설치 위치에서 찾지 못했습니다. 실행 파일 경로를 직접 지정하세요.\n")
                    + (preset.Note ?? string.Empty),
                    "외부 비교 도구", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void GitPathBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Title = "git 실행 파일 선택", Filter = "git.exe|git.exe|실행 파일 (*.exe)|*.exe", CheckFileExists = true };
            if (dlg.ShowDialog(this) == true)
                GitPathBox.Text = dlg.FileName;
        }

        private void DiffToolBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Title = "비교 도구 실행 파일 선택", Filter = "실행 파일 (*.exe)|*.exe|모든 파일 (*.*)|*.*", CheckFileExists = true };
            if (dlg.ShowDialog(this) == true)
                DiffToolPathBox.Text = dlg.FileName;
        }

        private bool GitSettingsError(string message, Control focus)
        {
            MessageBox.Show(this, message, "Git 설정 오류", MessageBoxButton.OK, MessageBoxImage.Warning);
            SelectTab("Git");
            focus.Focus();
            (focus as TextBox)?.SelectAll();
            return false;
        }

        /// <summary>Git 탭 입력을 검증해 <see cref="_workingGit"/>에 반영한다. 잘못된 값이 있으면 Git 탭을 열고 false.</summary>
        private bool TryCollectGitSettings()
        {
            var gitPath = GitPathBox.Text.Trim().Trim('"');
            if (gitPath.Length > 0 && !File.Exists(gitPath))
                return GitSettingsError("지정한 git 실행 파일이 없습니다. 비우면 자동으로 찾습니다.", GitPathBox);

            if (!int.TryParse(GitScanDepthBox.Text.Trim(), out var depth) || depth < GitSettingsService.MinScanDepth || depth > GitSettingsService.MaxScanDepth)
                return GitSettingsError(string.Format("탐색 깊이는 {0}~{1} 사이 숫자여야 합니다.", GitSettingsService.MinScanDepth, GitSettingsService.MaxScanDepth), GitScanDepthBox);

            if (!int.TryParse(GitLogLimitBox.Text.Trim(), out var logLimit) || logLimit < GitSettingsService.MinLogLimit || logLimit > GitSettingsService.MaxLogLimit)
                return GitSettingsError(string.Format("로그 최대 개수는 {0}~{1} 사이 숫자여야 합니다.", GitSettingsService.MinLogLimit, GitSettingsService.MaxLogLimit), GitLogLimitBox);

            var excluded = GitExcludedBox.Text
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(name => name.Trim())
                .Where(name => name.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (excluded.Any(name => name.IndexOfAny(new[] { '\\', '/' }) >= 0))
                return GitSettingsError("제외 폴더에는 경로가 아니라 폴더 이름만 적으세요 (예: node_modules).", GitExcludedBox);

            _workingGit.GitExecutablePath = gitPath;
            _workingGit.BaseFolderMode = GitBaseFolderChoices[Math.Max(0, GitBaseFolderCombo.SelectedIndex)].Value;
            _workingGit.PullMode = GitPullChoices[Math.Max(0, GitPullModeCombo.SelectedIndex)].Value;
            _workingGit.ScanDepth = depth;
            _workingGit.ExcludedFolders = excluded;
            _workingGit.LogLimit = logLimit;
            _workingGit.LogAllBranches = GitLogAllCheck.IsChecked == true;
            return true;
        }

        /// <summary>비교 탭 입력을 검증해 <see cref="_workingDiff"/>에 반영한다. 잘못된 값이 있으면 비교 탭을 열고 false.</summary>
        private bool TryCollectDiffSettings()
        {
            var toolMode = DiffToolChoices[Math.Max(0, DiffToolModeCombo.SelectedIndex)].Value;
            var toolPath = DiffToolPathBox.Text.Trim().Trim('"');
            if (toolMode == GitDiffToolMode.Custom && !File.Exists(toolPath))
            {
                MessageBox.Show(this, "외부 비교 도구 실행 파일이 없습니다. 경로를 지정하거나 사용 방식을 바꾸세요.", "비교 설정 오류",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                SelectTab("Diff");
                DiffToolPathBox.Focus();
                DiffToolPathBox.SelectAll();
                return false;
            }

            _workingDiff.DiffViewMode = DiffViewChoices[Math.Max(0, DiffViewModeCombo.SelectedIndex)].Value;
            _workingDiff.IgnoreWhitespace = DiffIgnoreWhitespaceCheck.IsChecked == true;
            _workingDiff.FallbackEncoding = DiffEncodingChoices[Math.Max(0, DiffFallbackEncodingCombo.SelectedIndex)].Value;
            _workingDiff.DiffToolMode = toolMode;
            _workingDiff.DiffToolPath = toolPath;
            _workingDiff.DiffToolArguments = DiffToolArgsBox.Text.Trim();
            return true;
        }

        // ── 캡쳐 ────────────────────────────────────────────────────────────

        private void InitializeCapturePanel()
        {
            CaptureSaveFolderBox.Text = _workingCapture.SaveFolder;
            CaptureSaveFolderHint.Text = "비워 두면 사진 폴더(" + CaptureSettingsService.DefaultSaveFolder + ")를 씁니다. 저장 버튼은 파일 이름 캡쳐_날짜_시각.png로 바로 저장하고, ▾ > 다른 이름으로 저장은 이 설정과 관계없이 위치를 고릅니다.";
        }

        private void CaptureSaveFolderBrowse_Click(object sender, RoutedEventArgs e)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = "캡쳐 기본 저장 폴더", UseDescriptionForTitle = true })
            {
                var current = CaptureSaveFolderBox.Text.Trim().Trim('"');
                if (Directory.Exists(current))
                    dialog.SelectedPath = current;
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    CaptureSaveFolderBox.Text = dialog.SelectedPath;
            }
        }

        private void CaptureSaveFolderDefault_Click(object sender, RoutedEventArgs e)
        {
            CaptureSaveFolderBox.Text = CaptureSettingsService.DefaultSaveFolder;
        }

        // ── 경로 복사 ──────────────────────────────────────────────────────

        private static readonly (PathCopySeparator Value, string Text)[] PathCopySeparatorChoices =
        {
            (PathCopySeparator.Backslash, "\\  Windows 기본 (권장)"),
            (PathCopySeparator.SlashForRelative, "/  상대 경로만"),
            (PathCopySeparator.SlashForAll, "/  모든 경로")
        };

        private void InitializePathCopyPanel()
        {
            var formats = PathCopyFormatter.MenuOrder;
            FillCombo(PathCopyShortcutFormatCombo, formats.Select(PathCopyFormatter.DisplayName),
                formats.ToList().IndexOf(_workingPathCopy.ShortcutFormat));
            FillCombo(PathCopySeparatorCombo, PathCopySeparatorChoices.Select(c => c.Text),
                Array.FindIndex(PathCopySeparatorChoices, c => c.Value == _workingPathCopy.Separator));
            UpdatePathCopyPreview();
        }

        private void PathCopyCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdatePathCopyPreview();
        }

        private PathCopyFormat SelectedPathCopyFormat =>
            PathCopyFormatter.MenuOrder[Math.Max(0, PathCopyShortcutFormatCombo.SelectedIndex)];

        private PathCopySeparator SelectedPathCopySeparator =>
            PathCopySeparatorChoices[Math.Max(0, PathCopySeparatorCombo.SelectedIndex)].Value;

        /// <summary>고른 형식·구분자로 예시 경로를 바꿔 보인다(네트워크 드라이브 Z:가 \\fileserver\work인 저장소 안 파일).</summary>
        private void UpdatePathCopyPreview()
        {
            if (PathCopyPreviewText == null || PathCopyShortcutFormatCombo?.ItemsSource == null || PathCopySeparatorCombo?.ItemsSource == null)
                return;
            const string sample = @"Z:\Folderss\docs\read me.md";
            var context = new PathCopyContext
            {
                FindRepositoryRoot = folder => PathCopyFormatter.FindRepositoryRoot(folder, f => string.Equals(f, @"Z:\Folderss", StringComparison.OrdinalIgnoreCase)),
                OppositeFolder = @"Z:\Folderss\src",
                ResolveUnc = path => PathCopyFormatter.CombineUnc(@"\\fileserver\work", path),
                Separator = SelectedPathCopySeparator
            };
            var line = PathCopyFormatter.FormatOne(sample, SelectedPathCopyFormat, context, out _);
            PathCopyPreviewText.Text = "예: " + sample + "\n →  " + line +
                "\n(저장소 루트 Z:\\Folderss, 반대편 패널 Z:\\Folderss\\src, Z: = \\\\fileserver\\work 로 가정)";
        }

        private void CollectPathCopySettings()
        {
            _workingPathCopy.ShortcutFormat = SelectedPathCopyFormat;
            _workingPathCopy.Separator = SelectedPathCopySeparator;
        }

        /// <summary>캡쳐 탭 입력을 검증해 <see cref="_workingCapture"/>에 반영한다. 잘못된 값이면 캡쳐 탭을 열고 false.</summary>
        private bool TryCollectCaptureSettings()
        {
            var error = CaptureSettingsService.Validate(CaptureSaveFolderBox.Text, Directory.Exists, out var folder);
            if (error != null)
            {
                MessageBox.Show(this, error, "캡쳐 설정 오류", MessageBoxButton.OK, MessageBoxImage.Warning);
                SelectTab("Capture");
                CaptureSaveFolderBox.Focus();
                CaptureSaveFolderBox.SelectAll();
                return false;
            }
            _workingCapture.SaveFolder = folder;
            return true;
        }

        // ── 네트워크 ────────────────────────────────────────────────────────

        private void InitializeNetworkPanel()
        {
            NetworkShowRemoteImagesCheck.IsChecked = _workingNetwork.ShowRemoteImages;
            NetworkAllowHttpImagesCheck.IsChecked = _workingNetwork.AllowHttpImages;
            NetworkAllowInvalidCertificatesCheck.IsChecked = _workingNetwork.AllowInvalidCertificates;
            foreach (var pem in _workingNetwork.TrustedCertificates)
            {
                var summary = NetworkSettingsService.Describe(pem);
                if (summary != null)
                    _networkCertificates.Add(summary);
            }
            NetworkCertificateList.ItemsSource = _networkCertificates;
            UpdateNetworkHttpOption();
        }

        // http 이미지는 원격 이미지 표시가 켜져 있을 때만 의미가 있다.
        private void UpdateNetworkHttpOption()
        {
            NetworkAllowHttpImagesCheck.IsEnabled = NetworkShowRemoteImagesCheck.IsChecked == true;
        }

        private void NetworkShowRemoteImages_Changed(object sender, RoutedEventArgs e)
        {
            if (NetworkAllowHttpImagesCheck != null)
                UpdateNetworkHttpOption();
        }

        private void NetworkCertificateAdd_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "신뢰할 내부 인증서 선택",
                Filter = "인증서 (*.cer;*.crt;*.pem)|*.cer;*.crt;*.pem|모든 파일 (*.*)|*.*",
                CheckFileExists = true
            };
            if (dlg.ShowDialog(this) != true)
                return;

            string pem;
            try
            {
                pem = NetworkSettingsService.ReadCertificateFileAsPem(dlg.FileName);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "인증서 추가", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (NetworkSettingsService.ContainsCertificate(_networkCertificates.Select(c => c.Pem), pem))
            {
                MessageBox.Show(this, "이미 추가한 인증서입니다.", "인증서 추가", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var summary = NetworkSettingsService.Describe(pem);
            if (summary != null)
            {
                _networkCertificates.Add(summary);
                NetworkCertificateList.SelectedItem = summary;
            }
        }

        private void NetworkCertificateRemove_Click(object sender, RoutedEventArgs e)
        {
            var selected = NetworkCertificateList.SelectedItem as CertificateSummary;
            if (selected != null)
                _networkCertificates.Remove(selected);
        }

        private void CollectNetworkSettings()
        {
            _workingNetwork.ShowRemoteImages = NetworkShowRemoteImagesCheck.IsChecked == true;
            _workingNetwork.AllowHttpImages = NetworkAllowHttpImagesCheck.IsChecked == true;
            _workingNetwork.AllowInvalidCertificates = NetworkAllowInvalidCertificatesCheck.IsChecked == true;
            _workingNetwork.TrustedCertificates = _networkCertificates.Select(c => c.Pem).ToList();
        }

        private void TabNav_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ShortcutsPanel == null) return;

            var item = TabNav.SelectedItem as System.Windows.Controls.ListBoxItem;
            var tag = item?.Tag?.ToString();

            GeneralPanel.Visibility   = tag == "General"   ? Visibility.Visible : Visibility.Collapsed;
            ShortcutsPanel.Visibility = tag == "Shortcuts" ? Visibility.Visible : Visibility.Collapsed;
            ThemePanel.Visibility     = tag == "Theme"     ? Visibility.Visible : Visibility.Collapsed;
            ViewersPanel.Visibility   = tag == "Viewers"   ? Visibility.Visible : Visibility.Collapsed;
            OpenWithPanel.Visibility  = tag == "OpenWith"  ? Visibility.Visible : Visibility.Collapsed;
            ConsolePanel.Visibility   = tag == "Console"   ? Visibility.Visible : Visibility.Collapsed;
            GitPanel.Visibility       = tag == "Git"       ? Visibility.Visible : Visibility.Collapsed;
            DiffPanel.Visibility      = tag == "Diff"      ? Visibility.Visible : Visibility.Collapsed;
            CapturePanel.Visibility   = tag == "Capture"   ? Visibility.Visible : Visibility.Collapsed;
            NetworkPanel.Visibility   = tag == "Network"   ? Visibility.Visible : Visibility.Collapsed;
            PathCopyPanel.Visibility  = tag == "PathCopy"  ? Visibility.Visible : Visibility.Collapsed;
            PluginsPanel.Visibility   = tag == "Plugins"   ? Visibility.Visible : Visibility.Collapsed;
            CommandsPanel.Visibility  = tag == "Commands"  ? Visibility.Visible : Visibility.Collapsed;
            foreach (var page in _pluginPages)
                page.Panel.Visibility = ReferenceEquals(item, page.NavItem) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void AddViewer_Click(object sender, RoutedEventArgs e)
        {
            var ext = NewExtBox.Text.Trim();
            if (!ext.StartsWith(".")) ext = "." + ext;
            var viewerKey = NewViewerCombo.SelectedValue as string;
            if (string.IsNullOrWhiteSpace(ext) || string.IsNullOrWhiteSpace(viewerKey)) return;

            var existing = _workingMappings.FirstOrDefault(m =>
                string.Equals(m.Extension, ext, System.StringComparison.OrdinalIgnoreCase));
            if (existing != null)
                existing.ViewerKey = viewerKey;
            else
                _workingMappings.Add(new ViewerMappingItem { Extension = ext, ViewerKey = viewerKey });

            NewExtBox.Text = ".ext";
            NewViewerCombo.SelectedValue = ViewerConfigService.SystemDefaultKey;
        }

        private void RemoveViewer_Click(object sender, RoutedEventArgs e)
        {
            var ext = (string)((FrameworkElement)sender).Tag;
            var item = _workingMappings.FirstOrDefault(m =>
                string.Equals(m.Extension, ext, System.StringComparison.OrdinalIgnoreCase));
            if (item == null)
                return;

            if (item.IsBuiltInDefault)
                item.ViewerKey = ViewerConfigService.SystemDefaultKey;
            else
                _workingMappings.Remove(item);
        }

        private void ThemeRadio_Checked(object sender, RoutedEventArgs e)
        {
            if (_initializingTheme) return;
            var rb = (System.Windows.Controls.RadioButton)sender;
            if (rb.Tag == null) return;
            ThemeManager.ApplyTheme((ThemeInfo)rb.Tag);
        }

        // 테마마다 색 견본(창 바탕색)과 이름이 있는 라디오 버튼을 만든다.
        private void BuildThemeList()
        {
            ThemeList.Children.Clear();
            foreach (var theme in ThemeManager.Themes)
            {
                var swatch = new Border
                {
                    Width = 28,
                    Height = 28,
                    CornerRadius = new CornerRadius(4),
                    Background = new System.Windows.Media.SolidColorBrush(theme.GetColor("WindowBackgroundColor")),
                    BorderThickness = new Thickness(1),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 10, 0),
                };
                swatch.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

                var content = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0) };
                content.Children.Add(swatch);
                content.Children.Add(new TextBlock { Text = theme.DisplayName, VerticalAlignment = VerticalAlignment.Center });

                var radio = new System.Windows.Controls.RadioButton
                {
                    GroupName = "AppTheme",
                    Margin = new Thickness(0, 0, 0, 14),
                    Tag = theme,
                    Content = content,
                    IsChecked = theme == ThemeManager.CurrentTheme,
                };
                radio.Checked += ThemeRadio_Checked;
                ThemeList.Children.Add(radio);
            }
        }

        private void OpenChangeBinding(KeyBindingEntry entry)
        {
            var capture = new KeyCaptureWindow(_workingBindings, entry.CommandId) { Owner = this };
            if (capture.ShowDialog() == true)
            {
                entry.Key = capture.CapturedKey;
                entry.Modifiers = capture.CapturedModifiers;
            }
        }

        private void ChangeBinding_Click(object sender, RoutedEventArgs e)
        {
            var entry = (KeyBindingEntry)((FrameworkElement)sender).DataContext;
            OpenChangeBinding(entry);
        }

        private void ShortcutList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (ShortcutList.SelectedItem is KeyBindingEntry entry)
                OpenChangeBinding(entry);
        }

        private void ResetDefaults_Click(object sender, RoutedEventArgs e)
        {
            var result = MessageBox.Show(
                "모든 단축키를 기본값으로 초기화하시겠습니까?",
                "기본값으로 초기화",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (result != MessageBoxResult.Yes) return;

            var defaults = KeyBindingService.GetDefaults();
            _workingBindings.Clear();
            foreach (var d in defaults)
                _workingBindings.Add(d);
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if (SaveAll())
                DialogResult = true;
        }

        /// <summary>저장과 같지만 창을 닫지 않는다. 이후 취소는 적용한 뒤의 변경만 버린다.</summary>
        private void Apply_Click(object sender, RoutedEventArgs e)
        {
            if (!SaveAll())
                return;
            _originalTheme = ThemeManager.CurrentTheme;
            Applied?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>입력을 검사하고 모든 설정을 저장한다. 검사에서 막히면 false(아무것도 저장하지 않음).</summary>
        private bool SaveAll()
        {
            var duplicates = _workingBindings
                .Where(b => b.Key != Key.None)
                .GroupBy(b => new { b.Key, b.Modifiers })
                .Where(g => g.Count() > 1)
                .SelectMany(g => g)
                .Select(b => b.DisplayName)
                .ToList();

            if (duplicates.Any())
            {
                var names = string.Join(", ", duplicates);
                MessageBox.Show(
                    "동일한 단축키가 여러 항목에 지정되어 있습니다:\n" + names + "\n\n충돌을 해결한 후 저장하세요.",
                    "단축키 충돌",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return false;
            }

            int fontSize;
            var fontSizeText = ConsoleFontSizeBox.Text.Trim();
            if (!int.TryParse(fontSizeText, out fontSize) ||
                fontSize < ConsoleSettingsService.MinFontSize ||
                fontSize > ConsoleSettingsService.MaxFontSize)
            {
                MessageBox.Show(
                    string.Format(
                        "콘솔 폰트 크기는 {0}에서 {1} 사이의 숫자로 입력하세요.",
                        ConsoleSettingsService.MinFontSize,
                        ConsoleSettingsService.MaxFontSize),
                    "콘솔 설정 오류",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                SelectTab("Console");
                ConsoleFontSizeBox.Focus();
                ConsoleFontSizeBox.SelectAll();
                return false;
            }

            var preferredProfileKey = ConsoleDefaultProfileCombo.SelectedValue as string;
            if (string.IsNullOrWhiteSpace(preferredProfileKey))
            {
                MessageBox.Show(
                    "콘솔 디폴트 커맨드라인을 선택하세요.",
                    "콘솔 설정 오류",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                SelectTab("Console");
                ConsoleDefaultProfileCombo.Focus();
                return false;
            }

            if (!TryCollectGeneralSettings())
                return false;

            if (!TryCollectGitSettings() || !TryCollectDiffSettings() || !TryCollectCaptureSettings())
                return false;

            CollectNetworkSettings();
            CollectPathCopySettings();
            // 파일 저장이 실패해도 이번 실행 중에는 적용한다(다른 설정과 같음).
            AppFontManager.Apply(_workingGeneral);
            _workingConsoleSettings.FontSize = fontSize;
            _workingConsoleSettings.PreferredProfileKey = preferredProfileKey;
            _workingConsoleSettings.CustomProfiles = _workingConsoleProfiles
                .Select(profile => profile.Clone())
                .ToList();

            // 각 저장을 독립적으로 시도하고 실패를 모아 한 번에 알린다. 서비스 인스턴스는 메인 창과 공유되므로
            // 파일 쓰기가 실패해도 이번 실행 중에는 변경이 적용되어 있고, 다음 실행 때 복원되지 않는다는 점만 알리면 된다.
            // 저장 서비스는 예외를 삼키지 않아야 한다 — 삼키면 다른 PC에서 권한·보안 프로그램 문제로 저장이 안 될 때 원인을 알 수 없다.
            var failures = new List<string>();
            TrySave(failures, "일반", "general-settings.xml", () => GeneralSettingsService.Save(_workingGeneral));
            TrySave(failures, "단축키", "keybindings.xml", () => _service.Save(_workingBindings));
            TrySave(failures, "뷰어 매핑", "viewer-config.json", () => _viewerConfig.ReplaceMappings(
                _workingMappings.Select(item => new KeyValuePair<string, string>(item.Extension, item.ViewerKey))));
            TrySave(failures, ".md 기본 보기", "markdown-view.json", () => MarkdownViewSettings.Shared.SaveDefaultView(
                MarkdownDefaultViewCombo.SelectedValue as string ?? MarkdownViewSwitch.DefaultViewWhenUnset));
            TrySave(failures, "열기 프로그램", "open-with.xml", () => OpenWithService.Save(_workingOpenWith));
            TrySave(failures, "콘솔", "console-settings.xml", () => ConsoleSettingsService.Save(_workingConsoleSettings));
            TrySave(failures, "테마", "theme.txt", ThemeManager.SaveCurrentTheme);
            TrySave(failures, "Git", "git-settings.xml", () => GitSettingsService.Save(_workingGit));
            TrySave(failures, "비교", "diff-settings.xml", () => DiffSettingsService.Save(_workingDiff));
            TrySave(failures, "캡쳐", "capture-settings.xml", () => CaptureSettingsService.Save(_workingCapture));
            TrySave(failures, "네트워크", "network-settings.xml", () => NetworkSettingsService.Save(_workingNetwork));
            TrySave(failures, "경로 복사", "path-copy-settings.xml", () => PathCopySettingsService.Save(_workingPathCopy));
            TrySave(failures, "Monaco 언어", "monaco-language.json", SaveMonacoLanguageSettings);
            TrySave(failures, "사용자 명령", UserCommandStore.FileName, SaveUserCommands);
            TrySave(failures, "플러그인 표시 방식", @"plugins\" + PluginDisplayStore.FileName,
                () => PluginDisplayStore.Save(PluginManager.PluginsDirectory, _workingPluginDisplay));
            foreach (var page in _pluginPages.Where(p => p.Page != null && p.ViewCreated))
                TrySave(failures, "플러그인: " + page.Title, page.PluginId, page.Page.Save);
            SavedGitSettings = _workingGit.Clone();
            SavedDiffSettings = _workingDiff.Clone();
            // 로드된 플러그인에 본체 설정이 바뀌었다고 알린다(계약 1.1 IHostSettingsEvents). 저장 실패가 있어도 이번 실행에는 적용됐으므로 알린다.
            PluginManager.NotifyAppSettingsChanged();

            if (failures.Count > 0)
            {
                MessageBox.Show(
                    "다음 설정을 파일에 저장하지 못했습니다.\n\n" + string.Join("\n", failures) +
                    "\n\n저장 위치: " + SettingsDirectory +
                    "\n\n변경 내용은 이번 실행 중에는 적용되지만 다음 실행 시 복원되지 않을 수 있습니다." +
                    "\n위 폴더의 쓰기 권한과 백신·보안 프로그램의 차단 여부를 확인하세요.",
                    "설정 저장 실패",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }

            return true;
        }

        private static string SettingsDirectory
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Folderss");
            }
        }

        private static void TrySave(List<string> failures, string label, string fileName, Action save)
        {
            try
            {
                save();
            }
            catch (Exception ex)
            {
                failures.Add(string.Format("- {0} ({1}): {2}", label, fileName, ex.Message));
            }
        }

        private void OpenWithList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var entry = OpenWithList.SelectedItem as OpenWithEntry;
            if (entry == null) return;
            _editingOpenWithId = entry.Id;
            OpenWithNameBox.Text = entry.Name;
            OpenWithDescBox.Text = entry.Description;
            OpenWithExeBox.Text = entry.ExecutablePath;
            OpenWithArgsBox.Text = entry.Arguments;
            OpenWithMaskBox.Text = entry.ExtensionMask;
        }

        private void OpenWithNew_Click(object sender, RoutedEventArgs e)
        {
            OpenWithList.SelectedItem = null;
            ClearOpenWithForm();
        }

        private void OpenWithSaveEntry_Click(object sender, RoutedEventArgs e)
        {
            var name = OpenWithNameBox.Text.Trim();
            var exe = OpenWithExeBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(exe))
            {
                MessageBox.Show("이름과 실행 파일 경로는 필수입니다.", "입력 오류", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (_editingOpenWithId != null)
            {
                var existing = _workingOpenWith.FirstOrDefault(x => x.Id == _editingOpenWithId);
                if (existing != null)
                {
                    existing.Name = name;
                    existing.Description = OpenWithDescBox.Text.Trim();
                    existing.ExecutablePath = exe;
                    existing.Arguments = OpenWithArgsBox.Text;
                    existing.ExtensionMask = string.IsNullOrWhiteSpace(OpenWithMaskBox.Text) ? "*" : OpenWithMaskBox.Text.Trim();
                    // Refresh ListView
                    var idx = _workingOpenWith.IndexOf(existing);
                    _workingOpenWith.RemoveAt(idx);
                    _workingOpenWith.Insert(idx, existing);
                    OpenWithList.SelectedItem = existing;
                    return;
                }
            }

            var entry = new OpenWithEntry
            {
                Name = name,
                Description = OpenWithDescBox.Text.Trim(),
                ExecutablePath = exe,
                Arguments = OpenWithArgsBox.Text,
                ExtensionMask = string.IsNullOrWhiteSpace(OpenWithMaskBox.Text) ? "*" : OpenWithMaskBox.Text.Trim()
            };
            _workingOpenWith.Add(entry);
            _editingOpenWithId = entry.Id;
            OpenWithList.SelectedItem = entry;
        }

        private void OpenWithDelete_Click(object sender, RoutedEventArgs e)
        {
            if (_editingOpenWithId == null) return;
            var existing = _workingOpenWith.FirstOrDefault(x => x.Id == _editingOpenWithId);
            if (existing == null) return;
            _workingOpenWith.Remove(existing);
            ClearOpenWithForm();
        }

        private void OpenWithBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "실행 파일 선택",
                Filter = "실행 파일 (*.exe)|*.exe|모든 파일 (*.*)|*.*",
                CheckFileExists = true
            };
            if (dlg.ShowDialog(this) == true)
                OpenWithExeBox.Text = dlg.FileName;
        }

        private void ClearOpenWithForm()
        {
            _editingOpenWithId = null;
            OpenWithNameBox.Text = "";
            OpenWithDescBox.Text = "";
            OpenWithExeBox.Text = "";
            OpenWithArgsBox.Text = "\"{0}\"";
            OpenWithMaskBox.Text = "*";
        }

        private void RefreshConsoleProfileOptions()
        {
            var selectedKey = ConsoleDefaultProfileCombo == null ? null : ConsoleDefaultProfileCombo.SelectedValue as string;
            var temporarySettings = _workingConsoleSettings.Clone();
            temporarySettings.CustomProfiles = _workingConsoleProfiles.Select(profile => profile.Clone()).ToList();

            _consoleProfileOptions.Clear();
            foreach (var profile in ConsoleSessionService.GetAvailableProfiles(temporarySettings))
            {
                _consoleProfileOptions.Add(new ConsoleProfileOption
                {
                    Key = profile.Key,
                    DisplayName = profile.DisplayName
                });
            }

            if (ConsoleDefaultProfileCombo == null)
                return;

            var resolvedKey = !string.IsNullOrWhiteSpace(selectedKey)
                ? selectedKey
                : _workingConsoleSettings.PreferredProfileKey;
            if (_consoleProfileOptions.Any(option => option.Key == resolvedKey))
                ConsoleDefaultProfileCombo.SelectedValue = resolvedKey;
            else if (_consoleProfileOptions.Count > 0)
                ConsoleDefaultProfileCombo.SelectedValue = _consoleProfileOptions[0].Key;
        }

        private void ConsoleProfileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var profile = ConsoleProfileList.SelectedItem as ConsoleCommandProfile;
            if (profile == null) return;

            _editingConsoleProfileKey = profile.Key;
            ConsoleProfileNameBox.Text = profile.DisplayName;
            ConsoleProfileExeBox.Text = profile.FileName;
            ConsoleProfileArgsBox.Text = profile.Arguments;

            foreach (ComboBoxItem item in ConsoleProfileShellKindCombo.Items)
            {
                if ((item.Tag as string) == profile.ShellKind)
                {
                    ConsoleProfileShellKindCombo.SelectedItem = item;
                    return;
                }
            }

            ConsoleProfileShellKindCombo.SelectedIndex = 0;
        }

        private void ConsoleProfileNew_Click(object sender, RoutedEventArgs e)
        {
            ConsoleProfileList.SelectedItem = null;
            ClearConsoleProfileForm();
        }

        private void ConsoleProfileSave_Click(object sender, RoutedEventArgs e)
        {
            var displayName = ConsoleProfileNameBox.Text.Trim();
            var fileName = ConsoleProfileExeBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(displayName) || string.IsNullOrWhiteSpace(fileName))
            {
                MessageBox.Show("표시 이름과 실행 파일 경로는 필수입니다.", "입력 오류", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var shellKind = (ConsoleProfileShellKindCombo.SelectedItem as ComboBoxItem)?.Tag as string;
            if (string.IsNullOrWhiteSpace(shellKind))
                shellKind = ConsoleShellKind.WindowsPowerShell.ToString();

            if (_editingConsoleProfileKey != null)
            {
                var existing = _workingConsoleProfiles.FirstOrDefault(profile => profile.Key == _editingConsoleProfileKey);
                if (existing != null)
                {
                    existing.DisplayName = displayName;
                    existing.FileName = fileName;
                    existing.Arguments = ConsoleProfileArgsBox.Text;
                    existing.ShellKind = shellKind;

                    var index = _workingConsoleProfiles.IndexOf(existing);
                    _workingConsoleProfiles.RemoveAt(index);
                    _workingConsoleProfiles.Insert(index, existing);
                    ConsoleProfileList.SelectedItem = existing;
                    RefreshConsoleProfileOptions();
                    return;
                }
            }

            var profile = new ConsoleCommandProfile
            {
                Key = "custom:" + System.Guid.NewGuid().ToString("N"),
                DisplayName = displayName,
                FileName = fileName,
                Arguments = ConsoleProfileArgsBox.Text,
                ShellKind = shellKind,
                IsBuiltIn = false
            };
            _workingConsoleProfiles.Add(profile);
            _editingConsoleProfileKey = profile.Key;
            ConsoleProfileList.SelectedItem = profile;
            RefreshConsoleProfileOptions();
        }

        private void ConsoleProfileDelete_Click(object sender, RoutedEventArgs e)
        {
            if (_editingConsoleProfileKey == null) return;

            var existing = _workingConsoleProfiles.FirstOrDefault(profile => profile.Key == _editingConsoleProfileKey);
            if (existing == null) return;

            _workingConsoleProfiles.Remove(existing);
            RefreshConsoleProfileOptions();
            ClearConsoleProfileForm();
        }

        private void ConsoleProfileBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "콘솔 실행 파일 선택",
                Filter = "실행 파일 (*.exe)|*.exe|모든 파일 (*.*)|*.*",
                CheckFileExists = true
            };
            if (dlg.ShowDialog(this) == true)
                ConsoleProfileExeBox.Text = dlg.FileName;
        }

        private void ClearConsoleProfileForm()
        {
            _editingConsoleProfileKey = null;
            ConsoleProfileNameBox.Text = "";
            ConsoleProfileExeBox.Text = "";
            ConsoleProfileArgsBox.Text = "";
            ConsoleProfileShellKindCombo.SelectedIndex = 0;
        }

        private static string ToViewerDisplayName(string key)
        {
            return ViewerConfigService.GetDisplayName(key);
        }

        // ── 플러그인 ────────────────────────────────────────────────────────

        private sealed class PluginPageEntry
        {
            public string PluginId;
            public string Title;
            public IPluginSettingsPage Page;
            public ListBoxItem NavItem;
            public FrameworkElement Panel;
            public bool ViewCreated;
        }

        private readonly List<PluginPageEntry> _pluginPages = new List<PluginPageEntry>();

        /// <summary>
        /// 플러그인 목록을 채우고 설정 탭을 붙인다. 설정 창은 플러그인을 로드하지 않는다 — 로드는 사용자가 ⋯ 메뉴에서 실행할 때만.
        /// 이번 실행에서 이미 실행한 플러그인은 등록한 탭을, 아직 실행하지 않았고 plugin.json에 hasSettings가 있으면
        /// plugin.json 이름으로 안내 탭만 붙인다. 플러그인 코드(Title·CreateView) 실패는 그 탭에만 표시한다.
        /// </summary>
        private void InitializePluginPages()
        {
            foreach (var row in RefreshPluginList())
            {
                var loaded = PluginManager.GetLoaded(row.Manifest.Id);
                if (loaded != null)
                {
                    foreach (var page in loaded.Host.SettingsPages)
                        AddPluginPage(row.Manifest, page);
                }
                else if (row.Manifest.HasSettings)
                {
                    AddPluginPlaceholder(row.Manifest);
                }
            }
        }

        private void AddPluginPlaceholder(PluginManifest manifest)
        {
            var text = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = "이 플러그인은 아직 실행되지 않았습니다.\n\n플러그인은 ⋯ 메뉴 > 플러그인에서 실행할 때만 로드됩니다. " +
                       "한 번 실행한 뒤 설정 창을 다시 열면 이 탭에서 설정할 수 있습니다."
            };
            AddPluginPanel(new PluginPageEntry { PluginId = manifest.Id, Title = manifest.DisplayName }, text, manifest.Id);
        }

        private void AddPluginPage(PluginManifest manifest, IPluginSettingsPage page)
        {
            var entry = new PluginPageEntry { PluginId = manifest.Id, Page = page };
            try { entry.Title = page.Title; } catch { }
            if (string.IsNullOrWhiteSpace(entry.Title))
                entry.Title = manifest.DisplayName;

            FrameworkElement view;
            try
            {
                view = page.CreateView();
                entry.ViewCreated = view != null;
                if (view == null)
                    view = new TextBlock { Text = "설정 화면이 없습니다 (CreateView()가 null)." };
            }
            catch (Exception ex)
            {
                view = new TextBlock { Text = "플러그인 설정 화면을 만들지 못했습니다.\n\n" + ex.GetType().Name + ": " + ex.Message, TextWrapping = TextWrapping.Wrap };
            }

            AddPluginPanel(entry, view, manifest.Id);
        }

        private void AddPluginPanel(PluginPageEntry entry, FrameworkElement view, string toolTip)
        {
            entry.Panel = new Border { Margin = new Thickness(24, 16, 24, 16), Child = view, Visibility = Visibility.Collapsed };
            entry.NavItem = new ListBoxItem { Content = new TextBlock { Text = entry.Title }, ToolTip = toolTip };
            ContentHost.Children.Add(entry.Panel);
            TabNav.Items.Add(entry.NavItem);
            _pluginPages.Add(entry);
        }

        private List<PluginListItem> RefreshPluginList()
        {
            var errors = new List<string>();
            var installed = PluginManager.ListInstalled(errors);
            // 팝업 전용 플러그인에 예전에 저장한 표시 방식은 저장할 때 지운다.
            foreach (var manifest in installed.Where(m => m.PopupOnly))
                _workingPluginDisplay.Remove(manifest.Id);
            var items = installed
                .Select(m => new PluginListItem
                {
                    Manifest = m,
                    Status = PluginManager.IsLoaded(m.Id) ? "로드됨" : string.Empty,
                    DisplayModes = _workingPluginDisplay
                })
                .ToList();
            // 기본 기능 Git은 플러그인이 아니지만 표시 방식(팝업/메인 창)을 같은 곳에서 고르도록 항상 맨 위에 둔다.
            items.Insert(0, new PluginListItem
            {
                Manifest = new PluginManifest { Id = PluginDisplayStore.BuiltinGitId, Name = "Git (기본 기능)", Version = "-" },
                Status = "기본 기능",
                IsBuiltIn = true,
                DisplayModes = _workingPluginDisplay
            });
            PluginList.ItemsSource = items;
            PluginErrorText.Text = errors.Count == 0 ? string.Empty : string.Format("읽지 못한 zip {0}개", errors.Count);
            PluginErrorText.ToolTip = errors.Count == 0 ? null : string.Join("\n", errors);
            return items;
        }

        private void PluginBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Title = "플러그인 찾기", Filter = "플러그인 zip (*.zip)|*.zip" };
            if (dialog.ShowDialog(this) != true)
                return;

            InstallPluginPackage(dialog.FileName, PluginSourceStore.LocalFile);
        }

        // async void 이벤트 처리기라 예외가 밖으로 나가면 앱이 종료된다. 전체를 try/catch로 감싼다.
        private async void PluginGitHub_Click(object sender, RoutedEventArgs e)
        {
            var temporary = Path.Combine(Path.GetTempPath(), "folderss-plugin-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                var input = new PluginGitHubInstallDialog { Owner = this };
                if (input.ShowDialog() != true)
                    return;

                if (!await DownloadReleaseZipAsync(input.Release, temporary))
                    return;
                InstallPluginPackage(temporary, PluginGitHubSource.SourceKey(input.RepoOwner, input.Repo));
            }
            catch (Exception ex)
            {
                if (IsLoaded)
                    MessageBox.Show(this, "GitHub에서 플러그인을 설치하지 못했습니다.\n\n" + ex.Message, "GitHub에서 플러그인 설치",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                // 임시 파일 삭제 실패는 설치 결과와 무관하고 TEMP 정리 대상이라 알리지 않는다.
                try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>
        /// 선택한 플러그인을 설치 출처로 기록된 GitHub 저장소의 최신 정식 릴리스로 교체한다. 로컬 zip 출처·기록 없음은 안내만 한다.
        /// 태그가 현재 버전과 같으면 받지 않고, 받은 zip의 plugin.json 버전이 현재와 같아도 교체하지 않는다(태그와 manifest가 다를 수 있음).
        /// </summary>
        private async void PluginUpdate_Click(object sender, RoutedEventArgs e)
        {
            var row = PluginList.SelectedItem as PluginListItem;
            if (row == null || ExplainBuiltIn(row, "업데이트"))
                return;

            var temporary = Path.Combine(Path.GetTempPath(), "folderss-plugin-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                var source = PluginSourceStore.Get(PluginManager.PluginsDirectory, row.Id);
                string owner, repo;
                if (!PluginGitHubSource.TryParseSourceKey(source, out owner, out repo))
                {
                    MessageBox.Show(this, string.Format("{0}({1})은(는) GitHub에서 설치한 플러그인이 아니라 업데이트할 수 없습니다.\n출처: {2}\n\n" +
                        "새 zip을 플러그인 찾기…로 선택하거나 GitHub에서 설치…로 저장소를 입력해 교체하세요.",
                        row.Name, row.Id, PluginSourceStore.Describe(source)), "플러그인 업데이트", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                GitHubRelease release;
                PluginUpdateButton.IsEnabled = false;
                PluginErrorText.Text = owner + "/" + repo + " 최신 릴리스 확인 중…";
                try
                {
                    release = await PluginGitHubSource.GetLatestReleaseAsync(PluginGitHubSource.SharedClient, owner, repo, System.Threading.CancellationToken.None);
                }
                finally
                {
                    PluginUpdateButton.IsEnabled = true;
                    RefreshPluginList();
                }
                if (!IsLoaded)
                    return;

                if (release.ZipAssets.Count == 0)
                {
                    MessageBox.Show(this, "최신 릴리스(" + release.TagName + ")에 zip 첨부 파일이 없어 업데이트할 수 없습니다.", "플러그인 업데이트",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (PluginGitHubSource.IsSameVersion(release.TagName, row.Version))
                {
                    MessageBox.Show(this, string.Format("{0}은(는) 이미 최신 버전입니다.\n현재 {1}, 최신 릴리스 {2}", row.Name, row.Version, release.TagName),
                        "플러그인 업데이트", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                if (MessageBox.Show(this, string.Format("{0}({1})\n현재 {2} → 최신 릴리스 {3}\n출처: {4}\n\n릴리스 zip을 받아 교체할까요?",
                        row.Name, row.Id, row.Version, release.TagName, PluginSourceStore.Describe(source)),
                        "플러그인 업데이트", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                    return;

                if (!await DownloadReleaseZipAsync(release, temporary))
                    return;

                var downloaded = PluginPackage.ReadManifest(temporary);
                if (!string.Equals(downloaded.Id, row.Id, StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show(this, string.Format("받은 zip의 플러그인 ID({0})가 현재 플러그인({1})과 달라 업데이트하지 않습니다.", downloaded.Id, row.Id),
                        "플러그인 업데이트", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (PluginGitHubSource.IsSameVersion(downloaded.Version, row.Version))
                {
                    MessageBox.Show(this, string.Format("받은 zip의 버전({0})이 현재와 같아 교체하지 않습니다. 릴리스 태그 {1}의 plugin.json 버전이 올라가지 않았습니다.",
                        downloaded.Version, release.TagName), "플러그인 업데이트", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                InstallPluginPackage(temporary, source);
            }
            catch (Exception ex)
            {
                if (IsLoaded)
                    MessageBox.Show(this, "플러그인을 업데이트하지 못했습니다.\n\n" + ex.Message, "플러그인 업데이트",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>
        /// 릴리스의 zip(여러 개면 고르게 함)을 <paramref name="temporary"/>로 받는다. 취소했거나 받는 동안 설정 창이 닫혔으면 false
        /// (닫힌 창을 소유자로 대화상자를 띄울 수 없음). 다운로드 실패는 예외.
        /// </summary>
        private async Task<bool> DownloadReleaseZipAsync(GitHubRelease release, string temporary)
        {
            var assets = release.ZipAssets;
            var asset = assets[0];
            if (assets.Count > 1)
            {
                var choice = new PluginAssetChoiceDialog(release) { Owner = this };
                if (choice.ShowDialog() != true || choice.Selected == null)
                    return false;
                asset = choice.Selected;
            }

            PluginGitHubButton.IsEnabled = false;
            PluginUpdateButton.IsEnabled = false;
            PluginErrorText.Text = asset.Name + " 내려받는 중…";
            try
            {
                await PluginGitHubSource.DownloadAsync(PluginGitHubSource.SharedClient, asset, temporary, System.Threading.CancellationToken.None);
            }
            finally
            {
                PluginGitHubButton.IsEnabled = true;
                PluginUpdateButton.IsEnabled = true;
                RefreshPluginList();
            }
            return IsLoaded;
        }

        /// <summary>
        /// zip 설치 공통 단계: plugin.json·계약 버전 확인 → 출처 비교·경고 → 등록 → 출처 기록.
        /// <paramref name="source"/>는 <see cref="PluginSourceStore"/>의 출처 값.
        /// </summary>
        private void InstallPluginPackage(string zipPath, string source)
        {
            PluginManifest manifest;
            try
            {
                manifest = PluginPackage.ReadManifest(zipPath);
                PluginPackage.EnsureContractCompatible(
                    PluginPackage.ReadAssemblyReference(zipPath, manifest, PluginPackage.ContractAssemblyName),
                    typeof(IFolderssPlugin).Assembly.GetName().Version);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "플러그인을 설치할 수 없습니다.\n\n" + ex.Message, "플러그인 추가", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string previousSource;
            try
            {
                previousSource = PluginSourceStore.Get(PluginManager.PluginsDirectory, manifest.Id);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "플러그인 추가", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var exists = File.Exists(PluginPackage.GetPackagePath(PluginManager.PluginsDirectory, manifest.Id));
            if (exists && previousSource != null && !PluginSourceStore.IsSameSource(previousSource, source))
            {
                if (new PluginSourceChangeDialog(manifest, previousSource, source) { Owner = this }.ShowDialog() != true)
                    return;
            }
            else
            {
                var message = string.Format(
                    "{0} {1} ({2})\n출처: {3}\n\n플러그인은 Folderss와 같은 권한으로 실행되어 파일을 읽고 쓰거나 프로그램을 실행할 수 있습니다. " +
                    "신뢰할 수 있는 출처의 플러그인만 추가하세요.{4}\n\n추가할까요?",
                    manifest.DisplayName, manifest.Version, manifest.Id, PluginSourceStore.Describe(source),
                    exists ? "\n\n같은 ID의 플러그인이 이미 있어 교체합니다." : string.Empty);
                if (MessageBox.Show(this, message, "플러그인 추가", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                    return;
            }

            try
            {
                PluginPackage.Install(zipPath, PluginManager.PluginsDirectory);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "플러그인을 추가하지 못했습니다.\n\n" + ex.Message + "\n\n저장 위치: " + PluginManager.PluginsDirectory,
                    "플러그인 추가", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            RefreshPluginList();
            try
            {
                PluginSourceStore.Set(PluginManager.PluginsDirectory, manifest.Id, source);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "플러그인은 추가했지만 설치 출처를 기록하지 못했습니다. 다음에 다른 출처에서 같은 ID를 설치할 때 경고가 나오지 않을 수 있습니다.\n\n" + ex.Message,
                    "플러그인 추가", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            if (PluginManager.IsLoaded(manifest.Id))
                MessageBox.Show(this, "이미 로드된 플러그인이라 교체한 버전은 다시 시작한 뒤에 적용됩니다.", "플러그인 추가",
                    MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>기본 기능 행이면 안내하고 true.</summary>
        private bool ExplainBuiltIn(PluginListItem row, string action)
        {
            if (!row.IsBuiltIn)
                return false;
            MessageBox.Show(this, string.Format("{0}은(는) 플러그인이 아닌 기본 기능이라 {1}할 수 없습니다. 표시 방식만 바꿀 수 있습니다.", row.Name, action),
                "플러그인 " + action, MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }

        private void PluginRemove_Click(object sender, RoutedEventArgs e)
        {
            var row = PluginList.SelectedItem as PluginListItem;
            if (row == null || ExplainBuiltIn(row, "제거"))
                return;
            if (MessageBox.Show(string.Format("{0}({1})을 제거할까요?\n플러그인 설정·데이터(plugin-data)는 남겨 둡니다.", row.Name, row.Id),
                    "플러그인 제거", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;

            try
            {
                File.Delete(row.Manifest.PackagePath);
            }
            catch (Exception ex)
            {
                MessageBox.Show("플러그인을 제거하지 못했습니다.\n\n" + ex.Message, "플러그인 제거", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            RefreshPluginList();
            try
            {
                PluginSourceStore.Set(PluginManager.PluginsDirectory, row.Id, null);
            }
            catch (Exception ex)
            {
                MessageBox.Show("플러그인은 제거했지만 설치 출처 기록을 지우지 못했습니다.\n\n" + ex.Message, "플러그인 제거", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            if (PluginManager.IsLoaded(row.Id))
                MessageBox.Show("이미 로드된 플러그인은 다시 시작할 때까지 메모리에 남아 있습니다.", "플러그인 제거",
                    MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            if (ThemeManager.CurrentTheme != _originalTheme)
                ThemeManager.ApplyTheme(_originalTheme);
            Close();
        }
    }
}
