using Folderss.Controls;
using Folderss.Services;
using AvalonDock.Layout;
using AvalonDock.Layout.Serialization;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Xml;
using Forms = System.Windows.Forms;

namespace Folderss
{
    public partial class MainWindow : Window
    {
        private FolderBrowser _activePane;
        private SessionState _sessionState;
        private bool _openingPanelFromAddTab;
        private Forms.NotifyIcon _trayIcon;
        private bool _reallyClose;
        private bool _fixingAddPanelLayout;
        private bool _shownTrayBalloon;
        private bool _isCut;
        private HashSet<string> _cutPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private Window _searchWindow;
        private Controls.SearchPanel _searchPanel;
        private Controls.ConsolePanel _consolePanel;
        private Controls.DiskUsagePanel _diskUsagePanel;
        private readonly KeyBindingService _keyBindingService = new KeyBindingService();
        private readonly ViewerConfigService _viewerConfigService = new ViewerConfigService();
        private bool _isPanelMaximized = false;
        private string _savedLayoutXml = null;
        private string _maximizedContentId = null;
        private object _maximizedContent = null;
        private bool _restoringPanelLayout;

        private FolderBrowser ActivePane
        {
            get { return _activePane ?? LeftPane; }
        }

        private FolderBrowser TargetPane
        {
            get
            {
                return GetFolderBrowsers().FirstOrDefault(pane => pane != ActivePane) ?? ActivePane;
            }
        }

        public MainWindow()
        {
            InitializeComponent();
            PluginManager.OpenFileHandler = OpenViewerTab;
            InitializePerspectives();

            // ViewerHost가 문서 탭 전환 방지를 위해 Handled 처리한 WebView2 발생 Home/End를
            // 라우팅 마지막 단계(Window)에서 되돌려, WebView2 래퍼가 브라우저 기본 동작
            // (편집 캐럿 이동)을 수행하도록 허용한다. ViewerHost.SuppressDocumentTabNavigation 참고.
            AddHandler(KeyDownEvent, new KeyEventHandler(RestoreWebViewNavigationKey), handledEventsToo: true);
        }

        private void RestoreWebViewNavigationKey(object sender, KeyEventArgs e)
        {
            if (e.Handled && (e.Key == Key.Home || e.Key == Key.End) &&
                e.OriginalSource is Microsoft.Web.WebView2.Wpf.WebView2)
            {
                e.Handled = false;
            }
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            StartRuntimeWatch();
            // 구버전 콘솔 레이아웃(LayoutAnchorable 방식)만 정리한다.
            var layoutPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Folderss",
                "dock-layout.xml");
            if (File.Exists(layoutPath))
            {
                try
                {
                    var xml = File.ReadAllText(layoutPath);
                    if (Regex.IsMatch(xml, "<LayoutAnchorable\\b[^>]*\\bContentId=\"console\"[^>]*>"))
                    {
                        File.Delete(layoutPath);
                    }
                }
                catch { }
            }

            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            _sessionState = SessionStateService.Load();
            _keyBindingService.Load();
            PathCopyService.ShortcutTextProvider = () =>
            {
                var binding = _keyBindingService.GetBinding("CopyFolderPath");
                return binding == null || binding.Key == Key.None ? null : binding.KeyDisplayText;
            };

            AttachFolderBrowser(LeftPane);
            AttachFolderBrowser(RightPane);
            LeftPane.Initialize(GetExistingPath(_sessionState.LeftFolderPath, home));
            RightPane.Initialize(GetExistingPath(
                _sessionState.RightFolderPath,
                Directory.Exists(documents) ? documents : home));
            ActivatePane(LeftPane);
            BuildThemeMenu();
            UpdateThemeMenuChecks();
            if (ThemeManager.LoadErrors.Count > 0)
                Dispatcher.BeginInvoke(new Action(ReportThemeLoadErrors), DispatcherPriority.ApplicationIdle);

            var restored = DockLayoutService.Restore(DockManager, ResolveDockContent);
            if (!restored)
            {
                BuildDefaultDockLayout();
                RestoreAdditionalPanels(_sessionState.OpenFolderPaths);
                if (File.Exists(DockLayoutService.RestoreErrorPath))
                {
                    try
                    {
                        var restoreError = File.ReadAllText(DockLayoutService.RestoreErrorPath);
                        MessageBox.Show(
                            "저장된 레이아웃을 복원하지 못해 기본 레이아웃으로 시작했습니다.\n\n" + restoreError,
                            "레이아웃 복원 실패",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                    catch
                    {
                    }
                }
            }
            else
            {
                AttachRestoredViewerDocuments();
                EnsureDiskUsageMiniDock();
            }

            // 저장된 레이아웃에 console 탭이 포함된 경우에만 콘솔 패널 인스턴스를 주입한다.
            var consoleDoc = DockManager.Layout.Descendents()
                .OfType<LayoutDocument>()
                .FirstOrDefault(d => d.ContentId == "console");
            if (consoleDoc != null)
            {
                consoleDoc.Content = GetConsolePanel();
            }

            if (restored && DockLayoutService.RequiresLegacyConsoleMigration)
                MigrateLegacyConsoleTabLayout();

            EnsureAddPanelTab();
            ApplyPanelLockStates();
            RestoreTreeViewStates(_sessionState.TreeViews);
            DockManager.LayoutChanged += DockManager_LayoutChanged;

            var previousActive = GetFolderBrowsers().FirstOrDefault(
                pane => string.Equals(pane.CurrentPath, _sessionState.ActiveFolderPath, StringComparison.OrdinalIgnoreCase));
            if (previousActive != null)
                ActivatePane(previousActive);

            UpdateMaximizeButton();
            InitTrayIcon();
            CheckUpdateOnStartup();

            // 레이아웃·폴더 복원과 첫 화면 배치·콘솔 시작이 느린 것을 멈춤으로 기록하지 않도록, 처음 한가해졌을 때 건다.
            Dispatcher.BeginInvoke(new Action(() => HangWatch.Start(
                action => Dispatcher.BeginInvoke(DispatcherPriority.Send, action),
                () => Dispatcher.HasShutdownStarted,
                message => CrashLog.Write(message, null, "콘솔 터미널 크기: " + Controls.ConsolePanel.LastTerminalSize, includeStack: false))),
                DispatcherPriority.ApplicationIdle);
        }

        private void InitTrayIcon()
        {
            _trayIcon = new Forms.NotifyIcon { Text = "Folderss" };

            var resource = Application.GetResourceStream(new Uri("pack://application:,,,/app.ico"));
            if (resource != null)
                _trayIcon.Icon = new System.Drawing.Icon(resource.Stream);

            var menu = new Forms.ContextMenuStrip { ShowItemToolTips = true };
            menu.Items.Add("열기", null, (s, e) => Dispatcher.Invoke(ShowFromTray));
            menu.Items.Add(new Forms.ToolStripSeparator());
            // 플러그인은 본체 창을 열지 않고도 트레이에서 바로 실행한다. 하위 항목은 열 때마다 plugins 폴더 기준으로 다시 채운다
            // (빈 하위 메뉴는 ▸가 안 보이고 DropDownOpening도 안 오므로 자리표시 항목을 하나 둔다).
            var plugins = new Forms.ToolStripMenuItem("플러그인");
            plugins.DropDownItems.Add(new Forms.ToolStripMenuItem("(목록 읽는 중…)") { Enabled = false });
            plugins.DropDownOpening += (s, e) => PopulateTrayPluginMenu(plugins);
            menu.Items.Add(plugins);
            menu.Items.Add("플러그인 관리…", null, (s, e) => Dispatcher.Invoke(OpenPluginSettingsFromTray));
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("종료", null, (s, e) => Dispatcher.Invoke(ExitApp));
            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.DoubleClick += (s, e) => Dispatcher.Invoke(ShowFromTray);
            _trayIcon.BalloonTipClicked += TrayIcon_BalloonTipClicked;
            _trayIcon.Visible = true;
        }

        private void ShowFromTray()
        {
            Show();
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            Activate();
        }

        /// <summary>트레이 > 플러그인: ⋯ 메뉴와 같은 규칙으로 등록된 플러그인 목록·읽기 오류·"플러그인 관리…"를 채운다.</summary>
        private void PopulateTrayPluginMenu(Forms.ToolStripMenuItem root)
        {
            root.DropDownItems.Clear();
            var errors = new List<string>();
            var plugins = PluginManager.ListInstalled(errors);
            foreach (var manifest in plugins)
            {
                var target = manifest;
                var item = new Forms.ToolStripMenuItem(manifest.DisplayName)
                {
                    ToolTipText = string.IsNullOrWhiteSpace(manifest.Description)
                        ? manifest.Id + " " + manifest.Version
                        : manifest.Description + "\n" + manifest.Id + " " + manifest.Version
                };
                item.Click += (s, e) => Dispatcher.Invoke(() => ShowPluginFromTray(target));
                root.DropDownItems.Add(item);
            }
            if (plugins.Count == 0)
                root.DropDownItems.Add(new Forms.ToolStripMenuItem("(등록된 플러그인 없음)") { Enabled = false });
            if (errors.Count > 0)
                root.DropDownItems.Add(new Forms.ToolStripMenuItem(string.Format("읽지 못한 플러그인 {0}개", errors.Count))
                {
                    Enabled = false,
                    ToolTipText = string.Join("\n", errors)
                });

            root.DropDownItems.Add(new Forms.ToolStripSeparator());
            var manage = new Forms.ToolStripMenuItem("플러그인 관리…");
            manage.Click += (s, e) => Dispatcher.Invoke(OpenPluginSettingsFromTray);
            root.DropDownItems.Add(manage);
        }

        /// <summary>트레이에서 플러그인 창 열기. 본체 창이 숨어 있으면 소유자 없이 연다 — 숨은 창을 Owner로 두면 플러그인 창도 같이 숨는다.</summary>
        private void ShowPluginFromTray(PluginManifest manifest)
        {
            RunPlugin(manifest);
        }

        /// <summary>트레이에서 플러그인 관리: 설정 창은 본체 창을 소유자로 쓰므로 먼저 본체 창을 보인다.</summary>
        private void OpenPluginSettingsFromTray()
        {
            ShowFromTray();
            OpenSettings(this, "Plugins");
        }

        private void ExitApp()
        {
            _reallyClose = true;
            Close();
        }

        private static string GetExistingPath(string savedPath, string fallbackPath)
        {
            return FolderOrArchiveExists(savedPath)
                ? savedPath
                : fallbackPath;
        }

        /// <summary>트리뷰를 연 채 종료한 패널에 트리뷰를 다시 연다. 레이아웃 복원에 실패해 패널 ID가 바뀌었으면 왼쪽·오른쪽만 맞는다.</summary>
        private void RestoreTreeViewStates(IEnumerable<FolderTreeViewState> states)
        {
            var byKey = (states ?? Enumerable.Empty<FolderTreeViewState>())
                .Where(state => !string.IsNullOrWhiteSpace(state.PanelKey))
                .GroupBy(state => state.PanelKey)
                .ToDictionary(group => group.Key, group => group.First());
            foreach (var browser in GetFolderBrowsers())
            {
                var key = GetFolderPanelKey(browser);
                if (key != null && byKey.TryGetValue(key, out var state))
                    browser.RestoreTreeView(state.RootPath, state.Pinned);
            }
        }

        /// <summary>폴더 패널이 들어 있는 도킹 탭의 키: left-folder, right-folder, folder-panel|&lt;ID&gt;. 폴더를 옮겨도 바뀌지 않는다.</summary>
        private string GetFolderPanelKey(FolderBrowser browser)
        {
            var contentId = GetAllLayoutDocuments().FirstOrDefault(doc => ReferenceEquals(doc.Content, browser))?.ContentId;
            if (contentId == "left-folder" || contentId == "right-folder")
                return contentId;
            var panelId = TryGetFolderPanelId(contentId);
            return panelId == null ? null : "folder-panel|" + panelId;
        }

        private void RestoreAdditionalPanels(IEnumerable<string> paths)
        {
            foreach (var path in paths ?? Enumerable.Empty<string>())
            {
                if (!FolderOrArchiveExists(path) ||
                    string.Equals(path, LeftPane.CurrentPath, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(path, RightPane.CurrentPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                AddFolderPanel(path);
            }
        }

        private void MainMenuButton_Click(object sender, RoutedEventArgs e)
        {
            PopulateOpenWithMenu();
            ActivePane?.FillPathCopyMenu(CopyPathMenuItem);
            UpdateViewMenuChecks();
            UpdateUndoMenuItem();
            UpdateMainMenuForPerspective();
            MainContextMenu.PlacementTarget = MainMenuButton;
            MainContextMenu.Placement = PlacementMode.Bottom;
            MainContextMenu.IsOpen = true;
        }

        private void PopulateOpenWithMenu()
        {
            var selected = ActivePane?.SelectedItems?.ToList();
            List<string> paths;
            if (ActivePane != null && ActivePane.IsInArchive)
                paths = new List<string>(); // zip 안 가상 경로는 외부 프로그램에 넘길 수 없다
            else if (selected != null && selected.Count > 0)
                paths = selected.Select(item => item.FullPath).ToList();
            else if (!string.IsNullOrEmpty(ActivePane?.CurrentPath))
                paths = new List<string> { ActivePane.CurrentPath };
            else
                paths = new List<string>();

            OpenWithMenuItem.Items.Clear();

            if (paths.Count == 0)
            {
                OpenWithSeparator.Visibility = System.Windows.Visibility.Collapsed;
                OpenWithMenuItem.Visibility = System.Windows.Visibility.Collapsed;
                return;
            }

            var entries = OpenWithService.GetMatchingEntries(paths);

            if (entries.Count == 0)
            {
                OpenWithSeparator.Visibility = System.Windows.Visibility.Collapsed;
                OpenWithMenuItem.Visibility = System.Windows.Visibility.Collapsed;
                return;
            }

            OpenWithSeparator.Visibility = System.Windows.Visibility.Visible;
            OpenWithMenuItem.Visibility = System.Windows.Visibility.Visible;

            var capturedPaths = paths.ToList();
            foreach (var entry in entries)
            {
                var captured = entry;
                var item = new System.Windows.Controls.MenuItem { Header = entry.Name };
                if (!string.IsNullOrWhiteSpace(entry.Description))
                    item.ToolTip = entry.Description;
                item.Click += (s, args) => OpenWithService.Launch(captured, capturedPaths);
                OpenWithMenuItem.Items.Add(item);
            }
        }

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                ToggleMaximizeRestore();
                return;
            }

            if (e.LeftButton != MouseButtonState.Pressed)
                return;

            if (WindowState == WindowState.Maximized)
            {
                var mousePosition = e.GetPosition(this);
                var horizontalRatio = mousePosition.X / ActualWidth;
                WindowState = WindowState.Normal;
                Left = mousePosition.X - (RestoreBounds.Width * horizontalRatio);
                Top = 0;
            }

            DragMove();
        }

        private void Minimize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void MaximizeRestore_Click(object sender, RoutedEventArgs e)
        {
            ToggleMaximizeRestore();
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            UpdateMaximizeButton();
        }

        private void ToggleMaximizeRestore()
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
        }

        private void TogglePanelMaximize()
        {
            if (!_isPanelMaximized)
            {
                var activeDoc = DockManager.Layout.Descendents()
                    .OfType<LayoutDocument>()
                    .FirstOrDefault(d => d.IsActive);
                if (activeDoc == null) return;

                var sb = new StringBuilder();
                using (var xmlWriter = XmlWriter.Create(sb, new XmlWriterSettings { Indent = false }))
                {
                    new XmlLayoutSerializer(DockManager).Serialize(xmlWriter);
                }
                _savedLayoutXml = sb.ToString();
                _maximizedContentId = activeDoc.ContentId;
                _maximizedContent = activeDoc.Content;

                var content = activeDoc.Content;
                var title = activeDoc.Title;
                var contentId = activeDoc.ContentId;

                var newRoot = new LayoutRoot();
                var panel = new LayoutPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
                var docPane = new LayoutDocumentPane();
                var doc = new LayoutDocument
                {
                    Title = title,
                    ContentId = contentId,
                    Content = content,
                    CanClose = false
                };
                docPane.Children.Add(doc);
                panel.Children.Add(docPane);
                newRoot.RootPanel = panel;

                _restoringPanelLayout = true;
                try
                {
                    DockManager.Layout = newRoot;
                }
                finally
                {
                    _restoringPanelLayout = false;
                }
                doc.IsActive = true;

                _isPanelMaximized = true;
                UpdateConsolePanelMaximizeButton();
            }
            else
            {
                var activeBrowser = _activePane;
                var maxContentId = _maximizedContentId;
                var maxContent = _maximizedContent;

                _restoringPanelLayout = true;
                try
                {
                    var serializer = new XmlLayoutSerializer(DockManager);
                    serializer.LayoutSerializationCallback += (sender, args) =>
                    {
                        if (maxContentId != null && args.Model.ContentId == maxContentId && maxContent != null)
                        {
                            args.Content = maxContent;
                            return;
                        }
                        var content = ResolveDockContent(args.Model.ContentId);
                        if (content != null)
                            args.Content = content;
                        else
                            args.Cancel = true;
                    };
                    using (var reader = XmlReader.Create(new StringReader(_savedLayoutXml)))
                    {
                        serializer.Deserialize(reader);
                    }

                    _savedLayoutXml = null;
                    _maximizedContentId = null;
                    _maximizedContent = null;
                    _isPanelMaximized = false;

                    EnsureAddPanelTab();
                    ApplyPanelLockStates();

                    if (activeBrowser != null)
                        ActivatePane(activeBrowser);
                }
                finally
                {
                    _restoringPanelLayout = false;
                }

                UpdateConsolePanelMaximizeButton();

                var capturedContentId = maxContentId;
                var capturedBrowser = activeBrowser;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _restoringPanelLayout = true;
                    try
                    {
                        if (capturedContentId != null)
                        {
                            var docToActivate = DockManager.Layout.Descendents()
                                .OfType<LayoutDocument>()
                                .FirstOrDefault(d => d.ContentId == capturedContentId);
                            if (docToActivate != null)
                                docToActivate.IsActive = true;
                        }
                        if (capturedBrowser != null)
                            ActivatePane(capturedBrowser);
                    }
                    finally
                    {
                        _restoringPanelLayout = false;
                    }
                }), System.Windows.Threading.DispatcherPriority.ContextIdle);
            }
        }

        private void UpdateConsolePanelMaximizeButton()
        {
            if (_consolePanel != null)
                _consolePanel.UpdateMaximizeButton(_isPanelMaximized);
        }

        private void UpdateMaximizeButton()
        {
            if (MaximizeButton == null)
                return;

            MaximizeButton.Content = WindowState == WindowState.Maximized ? "❐" : "□";
            MaximizeButton.ToolTip = WindowState == WindowState.Maximized ? "이전 크기로 복원" : "최대화";
        }

        private object ResolveDockContent(string contentId)
        {
            if (contentId == "favorites")
                return FavoritesPanel;
            if (contentId == "disk-usage-mini")
                return DiskUsageMiniPanel;
            if (contentId == "left-folder")
                return LeftPane;
            if (contentId == "right-folder")
                return RightPane;
            if (contentId == "console")
                return GetConsolePanel();
            if (contentId == "add-folder-panel")
                return new System.Windows.Controls.Grid();
            if (string.IsNullOrWhiteSpace(contentId))
                return null;

            const string viewerPrefix = "viewer|";
            if (contentId.StartsWith(viewerPrefix, StringComparison.Ordinal))
            {
                var filePath = Uri.UnescapeDataString(contentId.Substring(viewerPrefix.Length));
                if (!File.Exists(filePath))
                    return null;

                var viewerHost = CreateViewerHost(filePath, false);
                if (viewerHost == null)
                    return null;

                viewerHost.OpenFile(filePath);
                return viewerHost;
            }

            const string prefix = "folder-panel|";
            if (!contentId.StartsWith(prefix, StringComparison.Ordinal))
                return null;

            var separatorIndex = contentId.IndexOf('|', prefix.Length);
            if (separatorIndex < 0 || separatorIndex == contentId.Length - 1)
                return null;

            var path = Uri.UnescapeDataString(contentId.Substring(separatorIndex + 1));
            if (!FolderOrArchiveExists(path))
                return null;

            return CreateFolderBrowser(path);
        }

        private void AddFolderPanel_Click(object sender, RoutedEventArgs e)
        {
            using (var dialog = new Forms.FolderBrowserDialog())
            {
                dialog.Description = "새 패널에서 열 폴더를 선택하세요.";
                dialog.ShowNewFolderButton = true;
                dialog.SelectedPath = Directory.Exists(ActivePane.CurrentPath)
                    ? ActivePane.CurrentPath
                    : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

                if (dialog.ShowDialog() != Forms.DialogResult.OK)
                    return;

                AddFolderPanel(dialog.SelectedPath);
            }
        }

        private void AddFolderPanel(string path)
        {
            if (TryActivateExistingFolderDocument(path))
                return;

            var addDocument = GetAddPanelDocument();
            var pane = addDocument == null
                ? DockManager.Layout.Descendents().OfType<LayoutDocumentPane>().FirstOrDefault()
                : addDocument.Parent as LayoutDocumentPane;
            if (pane == null)
                return;

            var browser = CreateFolderBrowser(path);
            var title = new DirectoryInfo(path).Name;
            if (string.IsNullOrWhiteSpace(title))
                title = path;

            var document = new LayoutDocument
            {
                Title = title,
                ContentId = string.Format(
                    "folder-panel|{0}|{1}",
                    Guid.NewGuid().ToString("N"),
                    Uri.EscapeDataString(path)),
                Content = browser,
                CanClose = true
            };
            var insertIndex = addDocument == null ? pane.ChildrenCount : pane.IndexOfChild(addDocument);
            pane.InsertChildAt(insertIndex, document);
            document.IsActive = true;
            ActivatePane(browser);
        }

        private void EnsureAddPanelTab()
        {
            var addDocument = GetAddPanelDocument();
            if (addDocument == null)
            {
                var pane = DockManager.Layout.Descendents()
                    .OfType<LayoutDocumentPane>()
                    .FirstOrDefault();
                if (pane == null)
                    return;

                addDocument = new LayoutDocument
                {
                    Title = "＋",
                    ContentId = "add-folder-panel",
                    CanClose = false,
                    Content = new System.Windows.Controls.Grid()
                };
                pane.Children.Add(addDocument);
            }

            addDocument.IsActiveChanged -= AddPanelDocument_IsActiveChanged;
            addDocument.IsActiveChanged += AddPanelDocument_IsActiveChanged;
            addDocument.Title = "＋ 새 패널";
            MoveAddPanelTabToEnd();

            // If the add tab is already active after layout restore, IsActiveChanged
            // will not fire on the next click. Move focus back to a folder tab first.
            if (addDocument.IsActive && !_openingPanelFromAddTab && !_restoringPanelLayout)
            {
                var folderDoc = DockManager.Layout.Descendents()
                    .OfType<LayoutDocument>()
                    .FirstOrDefault(d => d.ContentId != "add-folder-panel" && d.Content is FolderBrowser);
                if (folderDoc != null)
                    Dispatcher.BeginInvoke(
                        new Action(() => folderDoc.IsActive = true),
                        DispatcherPriority.Background);
            }
        }

        private void DockManager_LayoutChanged(object sender, EventArgs e)
        {
            if (_fixingAddPanelLayout)
                return;

            var addDocFloating = DockManager.Layout.FloatingWindows
                .SelectMany(fw => fw.Descendents().OfType<LayoutDocument>())
                .FirstOrDefault(d => d.ContentId == "add-folder-panel");

            if (addDocFloating == null)
                return;

            _fixingAddPanelLayout = true;
            try
            {
                addDocFloating.Parent?.RemoveChild(addDocFloating);
                var targetPane = DockManager.Layout.Descendents()
                    .OfType<LayoutDocumentPane>()
                    .FirstOrDefault();
                targetPane?.Children.Add(addDocFloating);
                EnsureAddPanelTab();
            }
            finally
            {
                _fixingAddPanelLayout = false;
            }
        }

        private LayoutDocument GetAddPanelDocument()
        {
            return DockManager.Layout.Descendents()
                .OfType<LayoutDocument>()
                .FirstOrDefault(document => document.ContentId == "add-folder-panel");
        }

        private void MoveAddPanelTabToEnd()
        {
            var addDocument = GetAddPanelDocument();
            var pane = addDocument == null ? null : addDocument.Parent as LayoutDocumentPane;
            if (pane == null)
                return;

            var index = pane.IndexOfChild(addDocument);
            if (index < 0 || index == pane.ChildrenCount - 1)
                return;

            pane.RemoveChild(addDocument);
            pane.Children.Add(addDocument);
        }

        private void AddPanelDocument_IsActiveChanged(object sender, EventArgs e)
        {
            var addDocument = sender as LayoutDocument;
            if (addDocument == null || !addDocument.IsActive || _openingPanelFromAddTab || _restoringPanelLayout)
                return;

            Dispatcher.BeginInvoke(new Action(() =>
            {
                var fallbackDocument = DockManager.Layout.Descendents()
                    .OfType<LayoutDocument>()
                    .FirstOrDefault(d => d.ContentId != "add-folder-panel" && d.Content is FolderBrowser);
                if (fallbackDocument != null)
                    fallbackDocument.IsActive = true;
            }), DispatcherPriority.Background);
        }

        private FolderBrowser CreateFolderBrowser(string path)
        {
            var browser = new FolderBrowser();
            AttachFolderBrowser(browser);
            browser.Initialize(path);
            return browser;
        }

        private void AttachFolderBrowser(FolderBrowser browser)
        {
            browser.Activated -= Pane_Activated;
            browser.PathChanged -= FolderBrowser_PathChanged;
            browser.FileOpenRequested -= Browser_FileOpenRequested;
            browser.CompareFilesRequested -= Browser_CompareFilesRequested;
            browser.CompareFoldersRequested -= Browser_CompareFoldersRequested;
            browser.ViewerSettingsRequested -= Browser_ViewerSettingsRequested;
            browser.InspectLockingProcessesRequested -= Browser_InspectLockingProcessesRequested;
            browser.Activated += Pane_Activated;
            browser.PathChanged += FolderBrowser_PathChanged;
            browser.FileOpenRequested += Browser_FileOpenRequested;
            browser.CompareFilesRequested += Browser_CompareFilesRequested;
            browser.CompareFoldersRequested += Browser_CompareFoldersRequested;
            // 우클릭 "뷰어 설정": 뷰어 탭이 쓰는 것과 같은 매핑 저장소를 넘겨 바꾼 값이 새로 여는 파일에 바로 적용되게 한다.
            browser.ViewerConfig = _viewerConfigService;
            browser.ViewerSettingsRequested += Browser_ViewerSettingsRequested;
            browser.InspectLockingProcessesRequested += Browser_InspectLockingProcessesRequested;
            // 경로 복사 "상대 경로 (반대편 패널 기준)": 이 패널이 아닌 첫 폴더 패널(⋯ 메뉴 "반대편 패널"과 같은 규칙)
            browser.OppositeFolderProvider = () => GetFolderBrowsers().FirstOrDefault(pane => !ReferenceEquals(pane, browser))?.CurrentPath;
        }

        private void Browser_ViewerSettingsRequested(object sender, EventArgs e)
        {
            OpenSettings(this, "Viewers");
        }

        private void Browser_CompareFilesRequested(object sender, string[] files)
        {
            OpenFileCompare(files);
        }

        private void Browser_InspectLockingProcessesRequested(object sender, string path)
        {
            ShowFileLockInspectionWindow(path);
        }

        private void InspectLockedFile_Click(object sender, RoutedEventArgs e)
        {
            if (BlockedInArchive("압축 파일 내 가상 경로에서는 프로세스 조회를 지원하지 않습니다."))
                return;
            var path = ActivePane?.SelectedItems?.FirstOrDefault()?.FullPath ?? ActivePane?.CurrentPath;
            if (string.IsNullOrWhiteSpace(path))
            {
                MessageBox.Show(this, "확인할 파일이나 폴더를 선택하세요.", "사용 중인 프로세스 확인", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            ShowFileLockInspectionWindow(path);
        }

        private void CompareFiles_Click(object sender, RoutedEventArgs e)
        {
            if (BlockedInArchive("파일을 비교할 수 없습니다(먼저 꺼낸 뒤 비교하세요)"))
                return;
            var files = ActivePane?.GetSelectedFilePair();
            if (files == null)
            {
                MessageBox.Show("폴더 패널에서 비교할 파일 두 개를 선택하세요. (폴더는 비교할 수 없습니다)", "두 파일 비교",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            OpenFileCompare(files);
        }

        /// <summary>
        /// [왼쪽(변경 전), 오른쪽(변경 후)] 두 파일을 비교한다(⋯ 메뉴·우클릭·폴더 비교 창 공통).
        /// 설정 > 비교에서 외부 비교 도구를 골랐으면 그 도구로 바로 열고, 아니면 내장 비교 창을 연다.
        /// </summary>
        private void OpenFileCompare(string[] files)
        {
            if (CurrentDiffSettings.DiffToolMode != GitDiffToolMode.None)
                OpenExternalFileCompare(files);
            else
                OpenBuiltInFileCompare(files);
        }

        /// <summary>외부 비교 도구(<c>git difftool --no-index</c>, 원래 두 파일을 그대로 넘김)로 연다. 도구를 못 띄우면 알린 뒤 내장 비교 창을 연다.</summary>
        private async void OpenExternalFileCompare(string[] files)
        {
            var settings = CurrentDiffSettings.Clone();
            GitCommandRunner.ConfiguredGitPath = CurrentGitSettings.GitExecutablePath;
            try
            {
                // 도구 창을 닫을 때까지 돌아오지 않는다(BComp.exe·--wait 등). 사전 검사에서 막히면 안내 후 null.
                var run = await DiffToolLauncher.RunAsync(this, GitDiffCommands.Files(files[0], files[1], settings.IgnoreWhitespace), settings, null,
                    () => OpenSettings(this, "Diff"), null, System.Threading.CancellationToken.None);
                if (run != null && run.Succeeded)
                    return;
                if (run != null)
                {
                    var detail = string.IsNullOrWhiteSpace(run.Result.StdErr) ? "종료 코드 " + run.Result.ExitCode : run.Result.StdErr.Trim();
                    MessageBox.Show(this, "외부 비교 도구가 실패해 내장 비교 창으로 엽니다.\n$ " + run.Result.CommandLine + "\n\n" + detail, "두 파일 비교",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                // git이 없음(FileNotFoundException) 등. async void라 여기서 막는다.
                MessageBox.Show(this, "외부 비교 도구를 실행하지 못해 내장 비교 창으로 엽니다: " + ex.Message, "두 파일 비교",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            OpenBuiltInFileCompare(files);
        }

        private void OpenBuiltInFileCompare(string[] files)
        {
            FileCompareWindow window = null;
            window = new FileCompareWindow(files[0], files[1], CurrentDiffSettings, CurrentGitSettings.GitExecutablePath,
                () => OpenSettings(window, "Diff")) { Owner = this };
            window.Show();
        }

        private void Browser_CompareFoldersRequested(object sender, string[] folders)
        {
            OpenDirectoryCompare(folders[0], folders[1]);
        }

        /// <summary>
        /// 활성 패널에서 폴더 두 개를 골랐으면 그 둘, 아니면 활성 패널 현재 폴더(왼쪽)와 반대편 패널 현재 폴더(오른쪽).
        /// 폴더 패널이 하나뿐이면 오른쪽은 비워 두고 창에서 고르게 한다.
        /// </summary>
        private void CompareFolders_Click(object sender, RoutedEventArgs e)
        {
            if (BlockedInArchive("폴더를 비교할 수 없습니다(먼저 꺼낸 뒤 비교하세요)", true))
                return;
            var pair = ActivePane?.GetSelectedFolderPair();
            if (pair != null)
            {
                OpenDirectoryCompare(pair[0], pair[1]);
                return;
            }
            var target = TargetPane;
            OpenDirectoryCompare(ActivePane?.CurrentPath, ReferenceEquals(target, ActivePane) ? null : target?.CurrentPath);
        }

        private void OpenDirectoryCompare(string left, string right)
        {
            new DirectoryCompareWindow(left, right, (oldFile, newFile) => OpenFileCompare(new[] { oldFile, newFile })) { Owner = this }.Show();
        }

        private void Browser_FileOpenRequested(object sender, string filePath)
        {
            OpenViewerTab(filePath);
        }

        private void OpenViewerTab(string filePath)
        {
            // 플러그인 퍼스펙티브의 폴더 패널에서 연 파일도 파일 퍼스펙티브의 뷰어 탭에 열리므로 그쪽을 보인다.
            ShowFilePerspective();
            if (TryActivateExistingViewerDocument(filePath))
                return;

            var viewerHost = CreateViewerHost(filePath, true);
            if (viewerHost == null)
            {
                try
                {
                    System.Diagnostics.Process.Start(
                        new System.Diagnostics.ProcessStartInfo(filePath) { UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message, "파일을 열 수 없습니다", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                return;
            }

            var pane = DockManager.Layout.Descendents()
                .OfType<LayoutDocumentPane>().FirstOrDefault();
            if (pane == null)
            {
                viewerHost.Dispose();
                return;
            }

            var fileName = Path.GetFileName(filePath);
            var document = new LayoutDocument
            {
                Title = fileName,
                ContentId = string.Format("viewer|{0}", Uri.EscapeDataString(filePath)),
                Content = viewerHost,
                CanClose = true
            };
            ApplyPanelLockState(document);
            AttachViewerDocument(document, viewerHost);
            var addDocument = GetAddPanelDocument();
            var insertIndex = addDocument != null && ReferenceEquals(addDocument.Parent, pane)
                ? pane.IndexOfChild(addDocument)
                : pane.ChildrenCount;
            if (insertIndex < 0)
                insertIndex = pane.ChildrenCount;

            pane.InsertChildAt(insertIndex, document);
            MoveAddPanelTabToEnd();
            document.IsActive = true;
            UpdateViewerActivation(document, viewerHost);

            viewerHost.OpenFile(filePath);
        }

        private ViewerHost CreateViewerHost(string filePath, bool isActive)
        {
            var viewerHost = new ViewerHost(_viewerConfigService);
            if (!viewerHost.CanOpen(filePath))
                return null;

            viewerHost.SetActive(isActive);
            viewerHost.TitleChanged += (s, title) =>
            {
                var doc = DockManager.Layout.Descendents()
                    .OfType<LayoutDocument>()
                    .FirstOrDefault(d => ReferenceEquals(d.Content, s));
                if (doc != null)
                    SetDocumentTitle(doc, title);
            };
            viewerHost.FileOpenRequested += (s, requestedPath) => OpenViewerTab(requestedPath);
            viewerHost.ModifiedChanged += (s, modified) =>
            {
                // 탭 제목의 ' *' 표시는 SetDocumentTitle이 호스트의 IsModified를 보고 붙이므로 제목을 다시 쓰기만 하면 된다.
                var doc = DockManager.Layout.Descendents()
                    .OfType<LayoutDocument>()
                    .FirstOrDefault(d => ReferenceEquals(d.Content, s));
                if (doc != null)
                    SetDocumentTitle(doc, doc.Title);
            };
            return viewerHost;
        }

        /// <summary>
        /// 검색 창의 결과 집합을 활성 폴더 패널의 목록 필터로 건다. 패널이 검색 대상 폴더와 다른 곳을 보고 있으면
        /// 먼저 그 폴더로 이동한다 — 그렇지 않으면 필터에 걸리는 항목이 없어 빈 목록만 보인다.
        /// </summary>
        private void ApplySearchResultFilterToActivePane(SearchFilterEventArgs e)
        {
            var pane = ActivePane;
            if (!string.IsNullOrWhiteSpace(e.RootPath) && Directory.Exists(e.RootPath) &&
                !string.Equals(NormalizeDirectoryPath(pane.CurrentPath), NormalizeDirectoryPath(e.RootPath), StringComparison.OrdinalIgnoreCase))
                pane.NavigateTo(e.RootPath);

            pane.ApplySearchResultFilter(e.RootPath, e.FilePaths, e.Description);
            ActivatePane(pane);
        }

        /// <summary>저장하지 않은 변경이 있는 뷰어를 닫기 전에 확인한다. 닫아도 되면 true.</summary>
        private bool ConfirmDiscardViewerChanges(ViewerHost viewerHost)
        {
            if (viewerHost == null || !viewerHost.IsModified)
                return true;

            var name = Path.GetFileName(viewerHost.CurrentFilePath ?? string.Empty);
            var answer = MessageBox.Show(
                this,
                string.Format(
                    "'{0}'에 저장하지 않은 변경이 있습니다.\n닫으면 변경 내용이 사라집니다. 그래도 닫을까요?\n\n" +
                    "저장하려면 '아니요'를 누른 뒤 뷰어에서 Ctrl+S를 누르세요.",
                    name),
                "저장하지 않은 변경",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
            return answer == MessageBoxResult.Yes;
        }

        private void AttachViewerDocument(LayoutDocument document, ViewerHost viewerHost)
        {
            // IsActive(포커스)만 보면 세션 복원 직후처럼 포커스를 한 번도 받지 않은 탭은
            // 화면에 보이는데도 비활성으로 남아 외부 변경 확인창이 뜨지 않는다.
            // 선택되어 보이는 탭(IsSelected)도 활성으로 취급한다.
            document.IsActiveChanged += (s, e) => UpdateViewerActivation(document, viewerHost);
            document.IsSelectedChanged += (s, e) => UpdateViewerActivation(document, viewerHost);
            // X 버튼·탭 메뉴·코드의 Close() 모두 DockingManager를 거쳐 Closing을 올리므로 여기 한 곳에서 저장 확인을 건다.
            document.Closing += (s, e) =>
            {
                if (!ConfirmDiscardViewerChanges(viewerHost))
                    e.Cancel = true;
            };
            document.Closed += (s, e) => DisposeDocumentContent(document);
        }

        private static void UpdateViewerActivation(LayoutDocument document, ViewerHost viewerHost)
        {
            viewerHost.SetActive(document.IsActive || document.IsSelected);
        }

        private void AttachRestoredViewerDocuments()
        {
            foreach (var document in DockManager.Layout.Descendents().OfType<LayoutDocument>())
            {
                var viewerHost = document.Content as ViewerHost;
                if (viewerHost == null)
                    continue;

                AttachViewerDocument(document, viewerHost);
                UpdateViewerActivation(document, viewerHost);
            }
        }

        private bool TryActivateExistingFolderDocument(string path)
        {
            var normalizedPath = NormalizeDirectoryPath(path);
            if (normalizedPath == null)
                return false;

            foreach (var document in GetAllLayoutDocuments())
            {
                var browser = document.Content as FolderBrowser;
                if (browser == null)
                    continue;

                var currentPath = NormalizeDirectoryPath(browser.CurrentPath);
                if (!string.Equals(currentPath, normalizedPath, StringComparison.OrdinalIgnoreCase))
                    continue;

                document.IsActive = true;
                ActivatePane(browser);
                return true;
            }

            return false;
        }

        private bool TryActivateExistingViewerDocument(string filePath)
        {
            var normalizedPath = NormalizeFilePath(filePath);
            if (normalizedPath == null)
                return false;

            foreach (var document in GetAllLayoutDocuments())
            {
                var existingPath = GetViewerPathFromContentId(document.ContentId);
                if (existingPath == null)
                    continue;

                if (!string.Equals(NormalizeFilePath(existingPath), normalizedPath, StringComparison.OrdinalIgnoreCase))
                    continue;

                document.IsActive = true;
                var viewerHost = document.Content as ViewerHost;
                if (viewerHost != null)
                    viewerHost.SetActive(true);
                return true;
            }

            return false;
        }

        private IEnumerable<LayoutDocument> GetAllLayoutDocuments()
        {
            var docked = DockManager.Layout.Descendents().OfType<LayoutDocument>();
            var floating = DockManager.Layout.FloatingWindows
                .SelectMany(window => window.Descendents().OfType<LayoutDocument>());
            return docked.Concat(floating).Distinct();
        }

        private static string GetViewerPathFromContentId(string contentId)
        {
            const string prefix = "viewer|";
            if (string.IsNullOrWhiteSpace(contentId) || !contentId.StartsWith(prefix, StringComparison.Ordinal))
                return null;

            return Uri.UnescapeDataString(contentId.Substring(prefix.Length));
        }

        private static string NormalizeFilePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;

            try
            {
                return Path.GetFullPath(path);
            }
            catch
            {
                return null;
            }
        }

        private static string NormalizeDirectoryPath(string path)
        {
            var normalizedPath = NormalizeFilePath(path);
            if (normalizedPath == null)
                return null;

            return normalizedPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private void FolderBrowser_PathChanged(object sender, EventArgs e)
        {
            var browser = sender as FolderBrowser;
            if (browser == null)
                return;

            var layoutContent = DockManager.Layout.Descendents()
                .OfType<LayoutContent>()
                .FirstOrDefault(content => ReferenceEquals(content.Content, browser));
            if (layoutContent == null)
                return;

            var title = new DirectoryInfo(browser.CurrentPath).Name;
            SetDocumentTitle(layoutContent, string.IsNullOrWhiteSpace(title) ? browser.CurrentPath : title);

            if (layoutContent.ContentId != "left-folder" && layoutContent.ContentId != "right-folder")
            {
                var id = ExtractPanelId(layoutContent.ContentId);
                layoutContent.ContentId = string.Format(
                    "folder-panel|{0}|{1}",
                    id,
                    Uri.EscapeDataString(browser.CurrentPath));
            }

            if (ReferenceEquals(browser, ActivePane))
                UpdateActivePaneText();
        }

        private static string ExtractPanelId(string contentId)
        {
            return TryGetFolderPanelId(contentId) ?? Guid.NewGuid().ToString("N");
        }

        // folder-panel|<패널 ID>|<경로> 형태에서 패널 ID만 뽑는다. 형식이 다르면 null.
        private static string TryGetFolderPanelId(string contentId)
        {
            const string prefix = "folder-panel|";
            if (string.IsNullOrWhiteSpace(contentId) || !contentId.StartsWith(prefix, StringComparison.Ordinal))
                return null;

            var separator = contentId.IndexOf('|', prefix.Length);
            return separator > prefix.Length
                ? contentId.Substring(prefix.Length, separator - prefix.Length)
                : null;
        }

        private IList<FolderBrowser> GetFolderBrowsers()
        {
            return DockManager.Layout.Descendents()
                .OfType<LayoutContent>()
                .Select(content => content.Content as FolderBrowser)
                .Where(browser => browser != null)
                .Distinct()
                .ToList();
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            if (!_reallyClose && TryClosePerspectiveForPluginClose())
            {
                e.Cancel = true;
                return;
            }

            if (!_reallyClose)
            {
                SaveCurrentLayoutState();
                e.Cancel = true;
                Hide();
                if (!_shownTrayBalloon)
                {
                    _shownTrayBalloon = true;
                    _balloonUpdate = null; // 이 풍선을 눌러도 업데이트 질문이 뜨지 않게
                    _trayIcon?.ShowBalloonTip(
                        3000,
                        "Folderss",
                        "트레이에서 계속 실행 중입니다. 아이콘을 더블클릭하면 창이 열립니다.",
                        Forms.ToolTipIcon.Info);
                }
                return;
            }

            // 저장하지 않은 뷰어가 있으면 종료 전에 한 번 묻는다. 탭 닫기 확인(Closing)은 종료 시 거치지 않으므로 여기서 따로 본다.
            var modifiedCount = DockManager.Layout.Descendents()
                .OfType<LayoutDocument>()
                .Select(d => d.Content as ViewerHost)
                .Count(host => host != null && host.IsModified);
            if (modifiedCount > 0)
            {
                var answer = MessageBox.Show(
                    string.Format("저장하지 않은 변경이 있는 문서가 {0}개 있습니다.\n종료하면 변경 내용이 사라집니다. 그래도 종료할까요?", modifiedCount),
                    "저장하지 않은 변경",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No);
                if (answer != MessageBoxResult.Yes)
                {
                    e.Cancel = true;
                    _reallyClose = false;
                    return;
                }
            }

            // 진행 중인 파일 작업이 있으면 묻고, 종료하면 취소 후 진행 중 항목을 되돌릴 때까지 잠시 기다린다(MainWindow.FileJobs.cs).
            if (!ConfirmExitWithFileJobs())
            {
                e.Cancel = true;
                _reallyClose = false;
                return;
            }

            // 여기까지 오면 본체가 스스로 끝내는 정상 종료다(취소 가능한 확인을 모두 지남). 플러그인 종료 감지가 이것과 구분한다.
            PluginManager.MarkUserRequestedExit();

            // If the window is hidden, the visible layout was already saved before Hide().
            // Serializing the unloaded visual state again can overwrite that last good layout.
            if (IsVisible)
                SaveCurrentLayoutState();
            DisposeAllDisposableDocumentContent();
            ShutdownPerspectives();

            _trayIcon?.Dispose();
            _trayIcon = null;
        }

        private void SaveSessionState()
        {
            try
            {
                var browsers = GetFolderBrowsers();
                SessionStateService.Save(new SessionState
                {
                    LeftFolderPath = LeftPane.CurrentPath,
                    RightFolderPath = RightPane.CurrentPath,
                    ActiveFolderPath = ActivePane.CurrentPath,
                    OpenFolderPaths = browsers
                        .Select(browser => browser.CurrentPath)
                        .Where(FolderOrArchiveExists)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList(),
                    TreeViews = browsers
                        .Where(browser => browser.IsTreeViewVisible)
                        .Select(browser => new FolderTreeViewState
                        {
                            PanelKey = GetFolderPanelKey(browser),
                            RootPath = browser.TreeRootPath,
                            Pinned = browser.IsFolderPinned
                        })
                        .Where(state => state.PanelKey != null)
                        .ToList()
                });
            }
            catch
            {
                // 세션 저장 실패는 앱 종료를 막지 않는다.
            }
        }

        private void SaveCurrentLayoutState()
        {
            SaveSessionState();

            try
            {
                DockLayoutService.Save(DockManager);
            }
            catch
            {
                // 배치 저장 실패는 UI 흐름을 막지 않는다.
            }
        }

        private void FavoritesPanel_AddCurrentRequested(object sender, EventArgs e)
        {
            if (BlockedInArchive("즐겨찾기에 추가할 수 없습니다(zip 파일이 있는 폴더를 추가하세요)"))
                return;
            var selectedItems = ActivePane.SelectedItems;
            if (selectedItems != null && selectedItems.Count == 1 && !selectedItems[0].IsDirectory)
            {
                if (FavoritesPanel.AddFavorite(selectedItems[0].FullPath))
                {
                    MessageBox.Show(
                        "선택한 파일을 즐겨찾기에 추가했습니다.",
                        "Folderss",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                return;
            }

            if (FavoritesPanel.AddFavorite(ActivePane.CurrentPath))
            {
                MessageBox.Show(
                    "현재 폴더를 즐겨찾기에 추가했습니다.",
                    "Folderss",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }

        private void FavoritesPanel_NavigateRequested(object sender, FavoriteNavigateEventArgs e)
        {
            if (e.SpecialKind == "diskusage")
            {
                ShowDiskUsagePanel();
                return;
            }

            if (e.IsFile)
            {
                OpenViewerTab(e.Path);
                return;
            }

            ActivePane.NavigateTo(e.Path);
        }

        private void ShowFavorites_Click(object sender, RoutedEventArgs e)
        {
            var dock = FindDock("favorites") ?? CreateFavoritesDock();
            dock?.Show();
        }

        private void ShowDiskUsageMini_Click(object sender, RoutedEventArgs e)
        {
            EnsureDiskUsageMiniDock();
            var dock = FindDock("disk-usage-mini");
            if (dock == null)
                return;
            dock.Show();
            DiskUsageMiniPanel.Refresh();
        }

        private void ShowDiskUsage_Click(object sender, RoutedEventArgs e)
        {
            ShowDiskUsagePanel();
        }

        private Controls.DiskUsagePanel GetDiskUsagePanel()
        {
            if (_diskUsagePanel == null)
                _diskUsagePanel = new Controls.DiskUsagePanel();
            return _diskUsagePanel;
        }

        private void ShowDiskUsagePanel()
        {
            var doc = DockManager.Layout.Descendents()
                .OfType<LayoutDocument>()
                .FirstOrDefault(d => d.ContentId == "disk-usage");

            if (doc == null)
            {
                var pane = DockManager.Layout.Descendents()
                    .OfType<LayoutDocumentPane>().FirstOrDefault();
                if (pane == null)
                    return;

                doc = new LayoutDocument
                {
                    Title = "디스크 사용량",
                    ContentId = "disk-usage",
                    Content = GetDiskUsagePanel(),
                    CanClose = true
                };
                ApplyPanelLockState(doc);
                doc.Closed += (s, e) => DisposeDocumentContent(doc);

                var addDocument = GetAddPanelDocument();
                var insertIndex = addDocument != null && ReferenceEquals(addDocument.Parent, pane)
                    ? pane.IndexOfChild(addDocument)
                    : pane.ChildrenCount;
                if (insertIndex < 0)
                    insertIndex = pane.ChildrenCount;

                pane.InsertChildAt(insertIndex, doc);
                MoveAddPanelTabToEnd();
            }
            else
            {
                GetDiskUsagePanel().Refresh();
            }

            doc.IsActive = true;
        }

        private void ResetDockLayout_Click(object sender, RoutedEventArgs e)
        {
            DockLayoutService.Reset();
            BuildDefaultDockLayout();
            EnsureAddPanelTab();
            // 초기화로 사라진 패널의 잠금 기록도 함께 정리한다.
            PanelLockService.Prune(GetAllLayoutDocuments().Select(GetPanelLockKey));
            ApplyPanelLockStates();
            ActivatePane(LeftPane);
            MessageBox.Show(
                "도킹 배치가 기본 구성으로 초기화되었습니다.",
                "Folderss",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        private void BuildThemeMenu()
        {
            ThemeMenu.Items.Clear();
            foreach (var theme in ThemeManager.Themes)
            {
                var item = new System.Windows.Controls.MenuItem { Header = theme.DisplayName, IsCheckable = true, Tag = theme };
                item.Click += (sender, e) => ApplyTheme((ThemeInfo)((System.Windows.Controls.MenuItem)sender).Tag);
                ThemeMenu.Items.Add(item);
            }
        }

        private void ReportThemeLoadErrors()
        {
            MessageBox.Show(this,
                "다음 테마 파일을 읽지 못해 테마 목록에서 뺐습니다.\n폴더: " + ThemeManager.ExternalThemesDirectory + "\n\n"
                + string.Join("\n", ThemeManager.LoadErrors),
                "테마 불러오기", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private void ApplyTheme(ThemeInfo theme)
        {
            ThemeManager.ApplyTheme(theme);
            foreach (var pane in GetFolderBrowsers())
                pane.SetActive(ActivePane == pane);
            UpdateThemeMenuChecks();
        }

        private void UpdateThemeMenuChecks()
        {
            foreach (var item in ThemeMenu.Items.OfType<System.Windows.Controls.MenuItem>())
                item.IsChecked = item.Tag == ThemeManager.CurrentTheme;
        }

        private void ActivatePane(FolderBrowser pane)
        {
            _activePane = pane;
            foreach (var folderPane in GetFolderBrowsers())
                folderPane.SetActive(pane == folderPane);
            UpdateActivePaneText();
            UpdateViewMenuChecks();
        }

        private void UpdateViewMenuChecks()
        {
            if (ToggleTreeViewMenuItem != null)
                ToggleTreeViewMenuItem.IsChecked = ActivePane != null && ActivePane.IsTreeViewVisible;
        }

        private void UpdateActivePaneText()
        {
            ActivePaneText.Text = string.Format("활성 패널: {0}", ActivePane.CurrentPath ?? string.Empty);
        }

        private void Pane_Activated(object sender, EventArgs e)
        {
            if (_restoringPanelLayout)
                return;
            var pane = sender as FolderBrowser;
            if (pane != null)
                ActivatePane(pane);
        }

        private void Copy_Click(object sender, RoutedEventArgs e)
        {
            ExecuteTransfer(false);
        }

        private void Move_Click(object sender, RoutedEventArgs e)
        {
            ExecuteTransfer(true);
        }

        private void ExecuteTransfer(bool move)
        {
            if (TryHandleArchiveTransfer(move))
                return;
            var selected = ActivePane.SelectedItems.ToList();
            if (selected.Count == 0)
            {
                MessageBox.Show("복사하거나 이동할 항목을 선택하세요.", "Folderss", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (string.IsNullOrWhiteSpace(TargetPane.CurrentPath) || !Directory.Exists(TargetPane.CurrentPath))
                return;

            if (IsDestinationPinLocked(TargetPane.CurrentPath) ||
                (move && selected.Any(item => IsPathPinLocked(item.FullPath))))
            {
                ShowPinLockedMessage();
                return;
            }

            var verb = move ? "이동" : "복사";
            var answer = MessageBox.Show(
                string.Format("{0}개 항목을 다음 폴더로 {1}하시겠습니까?\n\n{2}", selected.Count, verb, TargetPane.CurrentPath),
                verb,
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (answer != MessageBoxResult.Yes)
                return;

            // 백그라운드 대기열에서 실행한다(진행률·일시정지·취소, 끝나면 새로 고침과 실패 요약 — MainWindow.FileJobs.cs).
            QueueFileTransfer(selected.Select(item => item.FullPath).ToList(), TargetPane.CurrentPath, move);
        }

        private void CreateLink_Click(object sender, RoutedEventArgs e)
        {
            if (BlockedInArchive("링크를 만들 수 없습니다", true))
                return;
            var selected = ActivePane.SelectedItems.ToList();
            if (selected.Count == 0)
            {
                MessageBox.Show("링크를 만들 항목을 선택하세요.", "Folderss", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (string.IsNullOrWhiteSpace(TargetPane.CurrentPath) || !Directory.Exists(TargetPane.CurrentPath))
                return;

            if (IsDestinationPinLocked(TargetPane.CurrentPath))
            {
                ShowPinLockedMessage();
                return;
            }

            var answer = MessageBox.Show(
                string.Format(
                    "{0}개 항목을 가리키는 링크를 다음 폴더에 만들까요?\n\n{1}\n\n" +
                    "심볼릭 링크를 먼저 시도하고, 권한이 없으면 폴더는 junction으로 만듭니다.\n" +
                    "파일 링크는 관리자 권한 또는 Windows 개발자 모드가 필요합니다.",
                    selected.Count, TargetPane.CurrentPath),
                "링크 만들기",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (answer != MessageBoxResult.Yes)
                return;

            var errors = new List<string>();
            foreach (var item in selected)
            {
                try
                {
                    FileOperationService.CreateLink(item.FullPath, TargetPane.CurrentPath);
                }
                catch (Exception exception)
                {
                    errors.Add(item.Name + ": " + exception.Message);
                }
            }

            RefreshBothPanes();
            ShowErrorsIfAny("링크 만들기", errors);
        }

        private void Delete_Click(object sender, RoutedEventArgs e)
        {
            DeleteSelected(false);
        }

        private void DeleteSelected(bool permanently)
        {
            // 트리에 포커스가 있으면 파일 목록 선택이 아니라 트리에서 고른 폴더를 지운다.
            var treePath = ActivePane.GetFolderTreeSelectedPath();
            if (treePath != null)
            {
                DeleteTreeFolder(treePath, permanently);
                return;
            }

            if (BlockedInArchive("삭제할 수 없습니다"))
                return;
            var selected = ActivePane.SelectedItems.ToList();
            if (selected.Count == 0)
            {
                MessageBox.Show("삭제할 항목을 선택하세요.", "Folderss", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (selected.Any(item => IsPathPinLocked(item.FullPath)))
            {
                ShowPinLockedMessage();
                return;
            }

            // 확인(휴지통 없는 위치는 영구 삭제 경고 + 확인 체크)과 백그라운드 실행 — MainWindow.FileJobs.cs
            QueueFileDelete(selected.Select(item => item.FullPath).ToList(), permanently);
        }

        /// <summary>트리에서 고른 폴더 안 항목이 이만큼 이상이면(= 하나라도 있으면) 일반 삭제 확인 전에 한 번 더 확인받는다.</summary>
        private const int TreeDeleteManyItemsThreshold = 1;

        /// <summary>셀 때 이만큼에서 멈춘다(아주 큰 폴더에서 화면이 오래 멈추지 않게).</summary>
        private const int TreeDeleteCountLimit = 10000;

        private void DeleteTreeFolder(string path, bool permanently)
        {
            if (ActivePane.IsTreeRootPath(path))
            {
                MessageBox.Show(this, "트리 맨 위 폴더(루트)는 트리뷰에서 삭제할 수 없습니다.\n상위 폴더에서 삭제하세요.",
                    "Folderss", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (!Directory.Exists(path))
            {
                ActivePane.PruneMissingTreeItems();
                return;
            }

            if (IsPathPinLocked(path))
            {
                ShowPinLockedMessage();
                return;
            }

            if (!ConfirmDeleteFolderContents(path))
                return;

            QueueFileDelete(new List<string> { path }, permanently);
        }

        /// <summary>폴더 안에 항목이 있으면 개수를 보여 주고 확인 체크를 받는다. 빈 폴더면 바로 true.</summary>
        private bool ConfirmDeleteFolderContents(string path)
        {
            int files = 0, folders = 0;
            var reachedLimit = false;
            try
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = 0 // 숨김·시스템 파일도 함께 지워지므로 센다
                };
                foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos("*", options))
                {
                    if (entry is DirectoryInfo)
                        folders++;
                    else
                        files++;
                    if (files + folders >= TreeDeleteCountLimit)
                    {
                        reachedLimit = true;
                        break;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // 다 세지 못해도 아래 일반 삭제 확인은 거친다.
            }

            if (files + folders < TreeDeleteManyItemsThreshold)
                return true;

            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            var countText = reachedLimit
                ? string.Format("{0:N0}개 이상", TreeDeleteCountLimit)
                : string.Format("{0:N0}개(파일 {1:N0}개 · 폴더 {2:N0}개)", files + folders, files, folders);
            var dialog = new CompareConfirmDialog("폴더 삭제 확인",
                string.Format("'{0}' 폴더 안에 하위 항목이 {1} 있습니다. 폴더를 지우면 이 항목이 모두 함께 삭제됩니다.", name, countText),
                new List<string> { path },
                "트리에서 고른 폴더 전체가 삭제됩니다. 지울 폴더가 맞는지 확인하세요.",
                "하위 항목이 모두 함께 삭제된다는 것을 확인했습니다", required: true, okText: "계속")
            { Owner = this };
            return dialog.ShowDialog() == true;
        }

        private void Rename_Click(object sender, RoutedEventArgs e)
        {
            if (BlockedInArchive("이름을 바꿀 수 없습니다"))
                return;
            var item = ActivePane.SelectedItem;
            if (item == null)
            {
                MessageBox.Show("이름을 바꿀 항목을 하나 선택하세요.", "Folderss", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // 파일 이름 변경은 폴더 구조를 바꾸지 않으므로 고정 잠금은 폴더에만 적용
            if (item.IsDirectory && IsPathPinLocked(item.FullPath))
            {
                ShowPinLockedMessage();
                return;
            }

            if (!EnsureNoUndoRunning("이름 변경"))
                return;

            var prompt = new PromptWindow("이름 변경", "새 이름을 입력하세요.", item.Name) { Owner = this };
            if (prompt.ShowDialog() != true || string.Equals(prompt.Value.Trim(), item.Name, StringComparison.Ordinal))
                return;

            try
            {
                RenameRecorded(item.FullPath, prompt.Value);
                RefreshBothPanes();
            }
            catch (Exception exception)
            {
                MessageBox.Show(exception.Message, "이름을 변경할 수 없습니다", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void NewFolder_Click(object sender, RoutedEventArgs e)
        {
            if (BlockedInArchive("새 폴더를 만들 수 없습니다"))
                return;
            if (IsDestinationPinLocked(ActivePane.CurrentPath))
            {
                ShowPinLockedMessage();
                return;
            }

            if (!EnsureNoUndoRunning("새 폴더"))
                return;

            var prompt = new PromptWindow("새 폴더", "폴더 이름을 입력하세요.", "새 폴더") { Owner = this };
            if (prompt.ShowDialog() != true)
                return;

            try
            {
                CreateFolderRecorded(ActivePane.CurrentPath, prompt.Value);
                ActivePane.RefreshItems();
            }
            catch (Exception exception)
            {
                MessageBox.Show(exception.Message, "폴더를 만들 수 없습니다", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void NewFile_Click(object sender, RoutedEventArgs e)
        {
            if (BlockedInArchive("새 파일을 만들 수 없습니다"))
                return;
            if (IsDestinationPinLocked(ActivePane.CurrentPath))
            {
                ShowPinLockedMessage();
                return;
            }

            if (!EnsureNoUndoRunning("새 파일"))
                return;

            var prompt = new PromptWindow("새 파일", "파일 이름을 입력하세요.", "새 파일.txt") { Owner = this };
            if (prompt.ShowDialog() != true)
                return;

            try
            {
                CreateFileRecorded(ActivePane.CurrentPath, prompt.Value);
                ActivePane.RefreshItems();
            }
            catch (Exception exception)
            {
                MessageBox.Show(exception.Message, "파일을 만들 수 없습니다", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Refresh_Click(object sender, RoutedEventArgs e)
        {
            RefreshBothPanes();
        }

        private void RefreshBothPanes()
        {
            foreach (var pane in GetFolderBrowsers())
                pane.RefreshItems();
            UpdateActivePaneText();
        }

        private void ShowGit_Click(object sender, RoutedEventArgs e)
        {
            // 메인 창에 띄운 Git이 있으면 그 화면으로 전환만 한다(작성 중인 커밋 메시지·선택 유지). 기준 폴더는 화면 안 "변경…"으로 바꾼다.
            var gitPerspective = FindPerspective(PluginDisplayStore.BuiltinGitId);
            if (gitPerspective != null)
            {
                ShowPerspective(gitPerspective);
                return;
            }

            var pane = ActivePane;
            if (pane == null || BlockedInArchive("Git 창을 열 수 없습니다"))
                return;

            // 기준 폴더: 옵션이 "선택한 폴더 우선"이고 폴더 하나만 골랐으면 그 폴더, 아니면 패널의 현재 폴더.
            var settings = CurrentGitSettings;
            var selected = pane.SelectedItems;
            var basePath = settings.BaseFolderMode == GitBaseFolderMode.SelectedFolderFirst
                           && selected.Count == 1 && selected[0].IsDirectory
                ? selected[0].FullPath
                : pane.CurrentPath;

            if (string.IsNullOrWhiteSpace(basePath) || !Directory.Exists(basePath))
            {
                MessageBox.Show("폴더를 찾을 수 없습니다.", "Git", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            // 드라이브 루트 전체 탐색은 수 분 걸릴 수 있어 한 번 묻는다.
            var fullPath = Path.GetFullPath(basePath);
            if (string.Equals(fullPath.TrimEnd('\\'), (Path.GetPathRoot(fullPath) ?? string.Empty).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                && MessageBox.Show(string.Format("드라이브 루트({0}) 전체에서 저장소를 찾습니다. 오래 걸릴 수 있습니다. 계속할까요?", fullPath),
                    "Git", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;

            GitView gitView = null;
            gitView = new GitView(fullPath, settings, CurrentDiffSettings, CountModifiedDocumentsUnder, OpenViewerTab,
                tab => OpenSettings(Window.GetWindow(gitView), tab));
            // 표시 방식은 설정 > 플러그인의 "Git (기본 기능)" 행(plugins\display.json). 기본은 팝업.
            if (PluginManager.GetDisplayMode(PluginDisplayStore.BuiltinGitId) == PluginDisplayStore.Main)
                OpenGitPerspective(gitView);
            else
                new GitWindow(gitView) { Owner = this }.Show();
        }

        private GitSettings _gitSettings;

        /// <summary>
        /// 이번 실행의 Git 설정. 설정 창에서 저장하면 파일 쓰기가 실패해도 이 값은 바뀐다 —
        /// 다른 설정들과 같이 "이번 실행 중에는 적용, 다음 실행에 복원 안 될 수 있음"을 따른다.
        /// </summary>
        private GitSettings CurrentGitSettings => _gitSettings ?? (_gitSettings = GitSettingsService.Load());

        private DiffSettings _diffSettings;

        /// <summary>이번 실행의 비교(diff) 설정. Git 창·두 파일 비교 창·HTML 보고서가 함께 쓴다. 저장 규칙은 <see cref="CurrentGitSettings"/>와 같다.</summary>
        private DiffSettings CurrentDiffSettings => _diffSettings ?? (_diffSettings = DiffSettingsService.Load());

        /// <summary>폴더 아래 파일을 열어 둔 채 저장하지 않은 뷰어 탭 수. Git 브랜치 전환·pull 전 경고에 쓴다.</summary>
        private int CountModifiedDocumentsUnder(string folder)
        {
            var prefix = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
            return DockManager.Layout.Descendents()
                .OfType<LayoutDocument>()
                .Select(d => d.Content as ViewerHost)
                .Count(host => host != null && host.IsModified
                    && !string.IsNullOrEmpty(host.CurrentFilePath)
                    && Path.GetFullPath(host.CurrentFilePath).StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>⋯ 메뉴 `탐색기로 열기…`: 경로 대화상자(활성 패널의 선택 항목·현재 폴더를 미리 채움)를 거쳐 탐색기로 연다.</summary>
        private void OpenInExplorer_Click(object sender, RoutedEventArgs e)
        {
            OpenExternalPathInExplorerWithPrompt();
        }

        public bool IsPathPinLocked(string path)
        {
            return GetFolderBrowsers().Any(pane => pane.IsPinLockedPath(path));
        }

        public bool IsDestinationPinLocked(string directory)
        {
            return GetFolderBrowsers().Any(pane => pane.IsPinLockedDestination(directory));
        }

        /// <summary>고정(📌) 중인 폴더 패널마다 "• 탭 제목 — 고정 경로" 한 줄. 없으면 빈 문자열.</summary>
        private string DescribePinnedPanels()
        {
            var documents = GetAllLayoutDocuments().ToList();
            return string.Join("\n", GetFolderBrowsers()
                .Where(pane => pane.IsFolderPinned)
                .Select(pane =>
                {
                    var title = documents.FirstOrDefault(doc => ReferenceEquals(doc.Content, pane))?.Title;
                    return "• " + (string.IsNullOrWhiteSpace(title) ? "폴더 패널" : title) + " — " + pane.PinnedPath;
                }));
        }

        public static void ShowPinLockedMessage()
        {
            // 잠금은 모든 폴더 패널의 고정을 검사하므로, 다른(가려진) 패널의 고정 때문에 막혀도 원인을 알 수 있게 고정 중인 패널을 모두 보인다.
            var pinned = (Application.Current?.MainWindow as MainWindow)?.DescribePinnedPanels();
            MessageBox.Show(
                "고정된 폴더입니다. 폴더 구조를 변경할 수 없습니다.\n트리뷰의 고정(📌) 버튼을 해제하면 변경할 수 있습니다." +
                (string.IsNullOrEmpty(pinned) ? string.Empty : "\n\n현재 고정 중인 패널:\n" + pinned),
                "폴더 고정",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        private static void ShowErrorsIfAny(string operation, IList<string> errors)
        {
            if (errors.Count == 0)
                return;

            var details = string.Join(Environment.NewLine, errors.Take(8));
            if (errors.Count > 8)
                details += Environment.NewLine + string.Format("외 {0}개", errors.Count - 8);

            MessageBox.Show(details, operation + " 중 일부 항목 실패", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private bool IsConsoleFocused()
        {
            return _consolePanel != null && _consolePanel.IsKeyboardFocusWithin;
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            var kb = _keyBindingService;

            if (kb.Matches(e, "NextPerspective") && _perspectives.Count > 0)
            {
                ShowNextPerspective();
                e.Handled = true;
                return;
            }

            // 명령 팔레트는 어디서나(플러그인 퍼스펙티브·콘솔·뷰어 포커스 포함) 연다. 패널 대상 명령은 팔레트 안에서 끈다.
            if (kb.Matches(e, "CommandPalette"))
            {
                ShowCommandPalette();
                e.Handled = true;
                return;
            }

            // 플러그인 퍼스펙티브가 보이는 동안 본체 단축키는 숨겨진 패널을 대상으로 하므로 처리하지 않고 플러그인에 넘긴다.
            if (IsPluginPerspectiveActive)
                return;

            if (IsConsoleFocused())
                return;

            if (TryHandleActiveViewerShortcut(e))
            {
                e.Handled = true;
                return;
            }

            // 전역 단축키 — 포커스 위치와 무관하게 동작
            if (kb.Matches(e, "AddPanel"))
            {
                AddFolderPanel_Click(sender, e);
                e.Handled = true;
                return;
            }
            if (kb.Matches(e, "OpenFile"))
            {
                OpenExternalFileWithDialog();
                e.Handled = true;
                return;
            }
            if (kb.Matches(e, "SwitchPaneLeft"))
            {
                SwitchToAdjacentPane(-1);
                e.Handled = true;
                return;
            }
            if (kb.Matches(e, "SwitchPaneRight"))
            {
                SwitchToAdjacentPane(1);
                e.Handled = true;
                return;
            }
            if (kb.Matches(e, "ShowSearch"))
            {
                ShowSearchPanel();
                e.Handled = true;
                return;
            }
            if (kb.Matches(e, "PanelMaximize"))
            {
                TogglePanelMaximize();
                e.Handled = true;
                return;
            }

            // 즐겨찾기 패널 포커스 — 즐겨찾기 전용 단축키만 처리하고 파일 작업으로 넘기지 않음
            if (FavoritesPanel.IsKeyboardFocusWithin)
            {
                if (kb.Matches(e, "Rename"))
                {
                    FavoritesPanel.RenameSelected();
                    e.Handled = true;
                }
                else if (kb.Matches(e, "CopyClipboard"))
                {
                    FavoritesPanel.CopySelectedFavoritePath();
                    e.Handled = true;
                }
                return;
            }

            // 파일 관리 단축키 — 뷰어에 포커스가 없고, 키보드 포커스가 폴더 패널 내부일 때만
            if (IsViewerFocused() || !ShouldHandlePaneShortcut())
                return;

            if (kb.Matches(e, "Rename"))
            {
                Rename_Click(sender, e);
                e.Handled = true;
            }
            else if (kb.Matches(e, "Refresh") || kb.Matches(e, "RefreshAlt"))
            {
                RefreshBothPanes();
                e.Handled = true;
            }
            else if (kb.Matches(e, "Move"))
            {
                Move_Click(sender, e);
                e.Handled = true;
            }
            else if (kb.Matches(e, "Delete", ModifierKeys.Shift))
            {
                DeleteSelected((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift);
                e.Handled = true;
            }
            else if (kb.Matches(e, "NewFolder"))
            {
                NewFolder_Click(sender, e);
                e.Handled = true;
            }
            else if (kb.Matches(e, "NewFile"))
            {
                NewFile_Click(sender, e);
                e.Handled = true;
            }
            else if (kb.Matches(e, "CopyClipboard"))
            {
                if (ActivePane.SelectedItems.Count > 0)
                {
                    ActivePane.CopySelectedToClipboard();
                    e.Handled = true;
                }
            }
            else if (kb.Matches(e, "CopyFolderPath"))
            {
                // 경로 복사: 포커스가 있는 패널이 트리면 트리 폴더, 파일 목록이면 선택(없으면 현재 폴더)을 설정 형식으로 복사
                if (GetFolderBrowsers().Any(pane => pane.CopyPathForShortcut()))
                    e.Handled = true;
            }
            else if (kb.Matches(e, "CutClipboard"))
            {
                if (ActivePane.SelectedItems.Count > 0)
                {
                    ActivePane.CutSelectedToClipboard();
                    e.Handled = true;
                }
            }
            else if (kb.Matches(e, "PasteClipboard"))
            {
                if (TryPasteFromClipboardInto(ActivePane))
                    e.Handled = true;
            }
            else if (kb.Matches(e, "NavigateBack"))
            {
                ActivePane.NavigateBack();
                e.Handled = true;
            }
            else if (kb.Matches(e, "NavigateForward"))
            {
                ActivePane.NavigateForward();
                e.Handled = true;
            }
            else if (kb.Matches(e, "NavigateUp"))
            {
                ActivePane.NavigateUp();
                e.Handled = true;
            }
            else if (kb.Matches(e, "UndoFileOperation"))
            {
                UndoLastFileOperation();
                e.Handled = true;
            }
        }

        /// <summary>
        /// 파일 관리 단축키를 처리해도 되는 포커스 상태인지 판정.
        /// 텍스트 입력 중(경로/필터 입력 포함)이 아니면서 키보드 포커스가 폴더 패널 내부일 때만 허용.
        /// </summary>
        private bool ShouldHandlePaneShortcut()
        {
            if (Keyboard.FocusedElement is TextBoxBase ||
                Keyboard.FocusedElement is System.Windows.Controls.PasswordBox)
                return false;

            return GetFolderBrowsers().Any(pane => pane.IsKeyboardFocusWithin);
        }

        /// <summary>
        /// 열린 뷰어 문서에 키보드 포커스가 있는지 판정.
        /// WebView2 기반 뷰어는 WPF TextBox 가드로 걸러지지 않으므로 별도 차단 필요.
        /// </summary>
        private bool IsViewerFocused()
        {
            return DockManager.Layout.Descendents()
                .OfType<LayoutDocument>()
                .Select(document => document.Content)
                .OfType<ViewerHost>()
                .Any(host => host.IsKeyboardFocusWithin);
        }

        private bool TryHandleActiveViewerShortcut(KeyEventArgs e)
        {
            var viewerDocuments = DockManager.Layout.Descendents()
                .OfType<LayoutDocument>()
                .Where(document => document.Content is ViewerHost)
                .ToList();

            var activeDocument = viewerDocuments.FirstOrDefault(document => document.IsActive);
            var viewerHost = activeDocument?.Content as ViewerHost;

            // WebView2 등 네이티브 HWND 포커스 상태에서는 LayoutDocument.IsActive가
            // 어긋날 수 있으므로 키보드 포커스 기준 폴백을 둔다.
            if (viewerHost == null)
                viewerHost = viewerDocuments
                    .Select(document => document.Content as ViewerHost)
                    .FirstOrDefault(host => host != null && host.IsKeyboardFocusWithin);

            return viewerHost != null && viewerHost.HandleShortcut(e, _keyBindingService);
        }

        /// <summary>⋯ 메뉴 > 플러그인: 열 때마다 plugins 폴더의 zip 목록으로 다시 채운다 (플러그인 자체는 선택할 때 로드).</summary>
        private void PluginsMenu_SubmenuOpened(object sender, RoutedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, PluginsMenuItem))
                return;

            var errors = new List<string>();
            var plugins = PluginManager.ListInstalled(errors);
            PluginsMenuItem.Items.Clear();
            foreach (var manifest in plugins)
            {
                var item = new System.Windows.Controls.MenuItem
                {
                    Header = manifest.DisplayName,
                    ToolTip = string.IsNullOrWhiteSpace(manifest.Description)
                        ? manifest.Id + " " + manifest.Version
                        : manifest.Description + "\n" + manifest.Id + " " + manifest.Version
                };
                var target = manifest;
                // 메인 창에 열려 있는 플러그인은 체크 표시(선택하면 그 퍼스펙티브로 전환)
                item.IsChecked = FindPerspective(manifest.Id) != null;
                item.Click += (s, args) => RunPlugin(target);
                PluginsMenuItem.Items.Add(item);
            }
            if (plugins.Count == 0)
                PluginsMenuItem.Items.Add(new System.Windows.Controls.MenuItem { Header = "(등록된 플러그인 없음)", IsEnabled = false });
            if (errors.Count > 0)
                PluginsMenuItem.Items.Add(new System.Windows.Controls.MenuItem
                {
                    Header = string.Format("읽지 못한 플러그인 {0}개", errors.Count),
                    ToolTip = string.Join("\n", errors),
                    IsEnabled = false
                });

            PluginsMenuItem.Items.Add(new System.Windows.Controls.Separator());
            var manage = new System.Windows.Controls.MenuItem { Header = "플러그인 관리…" };
            manage.Click += (s, args) => OpenSettings(this, "Plugins");
            PluginsMenuItem.Items.Add(manage);
        }

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            OpenSettings(this, null);
        }

        /// <summary>설정 창을 연다. <paramref name="tab"/>은 처음 보일 탭(예: "Git"), null이면 기본 탭.</summary>
        private void OpenSettings(Window owner, string tab)
        {
            var win = new SettingsWindow(_keyBindingService, _viewerConfigService, CurrentGitSettings, CurrentDiffSettings) { Owner = owner ?? this };
            if (tab != null)
                win.SelectTab(tab);
            // 적용: 창을 닫지 않고 저장했을 때도 저장 후 닫을 때와 같이 반영한다.
            win.Applied += (s, e) => ApplySavedSettings(win);
            if (win.ShowDialog() == true)
                ApplySavedSettings(win);
        }

        /// <summary>설정 창에서 저장(또는 적용)한 값을 열린 화면에 반영한다.</summary>
        private void ApplySavedSettings(SettingsWindow win)
        {
            // 콘솔 패널은 설정을 자체 캐시하므로 저장 직후 다시 읽혀 열린 탭의 폰트 크기를 바로 바꾼다.
            _consolePanel?.ApplySettings();

            // 열려 있는 Git 창(팝업·퍼스펙티브)·두 파일 비교 창에도 바로 반영한다.
            if (win.SavedGitSettings != null && win.SavedDiffSettings != null)
            {
                _gitSettings = win.SavedGitSettings;
                _diffSettings = win.SavedDiffSettings;
                var gitViews = Application.Current.Windows.OfType<GitWindow>().Select(w => w.View)
                    .Concat(_perspectives.Select(p => p.View).OfType<GitView>());
                foreach (var gitView in gitViews.ToList())
                    gitView.ApplySettings(_gitSettings, _diffSettings);
                foreach (var compareWindow in Application.Current.Windows.OfType<FileCompareWindow>())
                    compareWindow.ApplySettings(_diffSettings);
            }
        }

        private LayoutAnchorable FindDock(string contentId)
        {
            // 도킹된 상태
            var docked = DockManager.Layout.Descendents()
                .OfType<LayoutAnchorable>()
                .FirstOrDefault(a => a.ContentId == contentId);
            if (docked != null)
                return docked;

            // Hide()로 숨겨진 상태
            var hidden = DockManager.Layout.Hidden
                .OfType<LayoutAnchorable>()
                .FirstOrDefault(a => a.ContentId == contentId);
            if (hidden != null)
                return hidden;

            // 플로팅 윈도우 상태
            return DockManager.Layout.FloatingWindows
                .SelectMany(fw => fw.Descendents().OfType<LayoutAnchorable>())
                .FirstOrDefault(a => a.ContentId == contentId);
        }

        private void ShowSearch_Click(object sender, RoutedEventArgs e)
        {
            ShowSearchPanel();
        }

        private void ToggleTreeView_Click(object sender, RoutedEventArgs e)
        {
            if (ActivePane == null)
                return;

            ActivePane.ToggleTreeView();
            UpdateViewMenuChecks();
        }

        private void ShowSearchPanel()
        {
            if (_searchPanel == null)
            {
                _searchPanel = new Controls.SearchPanel();
                _searchPanel.NavigateRequested += (s, e) => ActivePane.SelectAndScrollTo(e.Path);
                _searchPanel.HideRequested += (s, e) => _searchWindow?.Hide();
                _searchPanel.ActivePaneRootRequested += (s, e) => _searchPanel.FollowActivePaneRoot(ActivePaneCurrentPath);
                _searchPanel.ApplyFilterRequested += (s, e) => ApplySearchResultFilterToActivePane(e);
            }

            if (_searchWindow == null || !_searchWindow.IsLoaded)
            {
                _searchWindow = new Window
                {
                    Title = "파일 검색",
                    Width = 900,
                    Height = 420,
                    MinWidth = 500,
                    MinHeight = 250,
                    Content = _searchPanel,
                    Owner = this,
                    ShowInTaskbar = false,
                    WindowStyle = WindowStyle.ToolWindow
                };
                _searchWindow.Closing += (s, e) => { e.Cancel = true; _searchWindow.Hide(); };

                // 검색 창은 모달이 아니라 계속 떠 있는 도구 창이라, 창을 열어둔 채 트리뷰나 경로 이동으로
                // 활성 패널의 폴더가 바뀔 수 있다. 창이 다시 포커스를 받을 때마다 대상 폴더를 갱신하지
                // 않으면 창을 처음 열었던 폴더를 계속 검색해 오류 없이 결과 0건이 된다.
                _searchWindow.Activated += (s, e) => UpdateSearchRoot();
            }

            if (_searchWindow.IsVisible)
            {
                _searchWindow.Hide();
                return;
            }

            UpdateSearchRoot();
            _searchWindow.Show();
            Dispatcher.BeginInvoke(new Action(() => _searchPanel.FocusSearchBox()), DispatcherPriority.Input);
        }

        /// <summary>
        /// 검색 대상 폴더를 현재 활성 패널에 맞춰 갱신한다.
        /// 사용자가 검색 창에서 폴더를 직접 고른 상태면 SearchPanel 쪽에서 무시한다.
        /// 경로 자체는 검색 창의 '대상 폴더' 칸이 표시하므로 창 제목에는 넣지 않는다(표시처 이원화 방지).
        /// </summary>
        private void UpdateSearchRoot()
        {
            if (_searchPanel == null)
                return;

            _searchPanel.SetRootPath(ActivePaneCurrentPath);
        }

        private string ActivePaneCurrentPath
        {
            get { return ActivePane == null ? null : ActivePane.FileSystemPath; }
        }

        private void SwitchToAdjacentPane(int direction)
        {
            var browsers = GetFolderBrowsers();
            if (browsers.Count <= 1)
                return;

            var currentIndex = browsers.IndexOf(ActivePane);
            if (currentIndex < 0)
                return;

            var nextIndex = (currentIndex + direction + browsers.Count) % browsers.Count;
            var nextPane = browsers[nextIndex];

            var layoutContent = DockManager.Layout.Descendents()
                .OfType<LayoutContent>()
                .FirstOrDefault(c => ReferenceEquals(c.Content, nextPane));
            if (layoutContent != null)
                layoutContent.IsActive = true;

            // AvalonDock 레이아웃 업데이트 후 포커스를 이동해야 덮어쓰지 않는다.
            Dispatcher.BeginInvoke(new Action(() => nextPane.FocusFileList()), DispatcherPriority.Input);
        }

        public void ClearCutStateFromClipboard()
        {
            ClearCutState();
        }

        /// <summary>클립보드의 파일 목록이 이 창에서 잘라낸 것인가(붙여넣으면 이동이 되는 상태). 폴더 비교 창이 잘라낸 항목 붙여넣기를 거절할 때 쓴다.</summary>
        public bool IsCutPending(IEnumerable<string> files)
        {
            return _isCut && files != null && _cutPaths.SetEquals(files);
        }

        public void SetCutStateFromClipboard(IEnumerable<string> paths)
        {
            _isCut = true;
            _cutPaths = new HashSet<string>(paths ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);

            foreach (var pane in GetFolderBrowsers())
            {
                pane.CutPaths = _cutPaths;
                pane.RefreshItems();
            }
        }

        public bool TryPasteFromClipboardInto(FolderBrowser targetPane)
        {
            if (!ClipboardService.TryGetFileDropList(out var files))
                return true;
            if (files == null || files.Count == 0)
                return false;
            if (BlockedPasteIntoArchive(targetPane))
                return true;

            var targetPath = targetPane?.CurrentPath;
            if (string.IsNullOrWhiteSpace(targetPath) || !Directory.Exists(targetPath))
                return false;

            // 잘라낸 뒤 다른 프로그램에서 복사했으면 클립보드 목록이 바뀌어 있다. 그때는 이동이 아니라 복사.
            bool isCut = _isCut && _cutPaths.SetEquals(files.Cast<string>());
            if (!isCut)
                ClearCutState();
            if (IsDestinationPinLocked(targetPath) ||
                (isCut && files.Cast<string>().Any(IsPathPinLocked)))
            {
                ShowPinLockedMessage();
                return true;
            }
            // 백그라운드 대기열에서 실행한다(끝나면 새로 고침·실패 요약). 잘라내기 표시는 원본 목록을 넘긴 지금 푼다.
            QueueFileTransfer(files.Cast<string>().ToList(), targetPath, isCut);

            if (isCut)
            {
                _isCut = false;
                _cutPaths.Clear();
                foreach (var pane in GetFolderBrowsers())
                {
                    pane.CutPaths = null;
                    pane.RefreshItems();
                }
            }
            return true;
        }

        private void CopyToClipboard()
        {
            var selected = ActivePane.SelectedItems.ToList();
            if (selected.Count == 0)
                return;

            var paths = new System.Collections.Specialized.StringCollection();
            foreach (var item in selected)
                paths.Add(item.FullPath);

            Clipboard.SetFileDropList(paths);
            ClearCutState();
        }

        private void CutToClipboard()
        {
            var selected = ActivePane.SelectedItems.ToList();
            if (selected.Count == 0)
                return;

            var paths = new System.Collections.Specialized.StringCollection();
            foreach (var item in selected)
                paths.Add(item.FullPath);

            Clipboard.SetFileDropList(paths);

            _isCut = true;
            _cutPaths = new HashSet<string>(selected.Select(i => i.FullPath), StringComparer.OrdinalIgnoreCase);

            foreach (var pane in GetFolderBrowsers())
            {
                pane.CutPaths = _cutPaths;
                pane.RefreshItems();
            }
        }

        private void ClearCutState()
        {
            if (!_isCut)
                return;

            _isCut = false;
            _cutPaths.Clear();

            foreach (var pane in GetFolderBrowsers())
            {
                pane.CutPaths = null;
                pane.RefreshItems();
            }
        }

        private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
        {
            var info = await Services.UpdateService.CheckAsync();
            if (info == null)
            {
                MessageBox.Show(
                    "현재 최신 버전입니다.",
                    "업데이트 확인",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            await PromptUpdateAsync(info);
        }

        /// <summary>시작할 때 업데이트 확인에 기다리는 최대 시간. 넘으면 조용히 건너뛴다.</summary>
        private static readonly TimeSpan StartupUpdateTimeout = TimeSpan.FromSeconds(5);

        /// <summary>시작 시 알린 새 버전. 알림 풍선을 누르면 설치를 묻는다(트레이 안내 풍선과 구분).</summary>
        private Services.UpdateService.UpdateInfo _balloonUpdate;

        /// <summary>
        /// 프로그램을 처음 띄울 때 한 번, 화면을 막지 않고 새 버전을 확인한다. 연결할 수 없거나 5초 안에 응답이 없으면 아무것도 하지 않는다.
        /// 새 버전이 있으면 트레이 알림 풍선을 띄우고(누르면 설치 질문), ⋯ 메뉴 "업데이트 확인" 항목에도 새 버전을 표시한다.
        /// </summary>
        private async void CheckUpdateOnStartup()
        {
            if (!Services.GeneralSettingsService.Current.CheckUpdateOnStartup)
                return;   // 설정 창 일반 탭에서 끔
            Services.UpdateService.UpdateInfo info;
            try
            {
                info = await Services.UpdateService.CheckAsync(StartupUpdateTimeout);
            }
            catch
            {
                return;
            }
            if (info == null || !IsLoaded)
                return;

            CheckUpdateMenuItem.Header = string.Format("업데이트 확인 — 새 버전 {0}", info.TagName);
            if (_trayIcon == null)
                return;
            _balloonUpdate = info;
            _trayIcon.ShowBalloonTip(
                10000,
                "Folderss 업데이트",
                string.Format("새 버전 {0}이(가) 있습니다. 여기를 눌러 설치할 수 있습니다.", info.TagName),
                Forms.ToolTipIcon.Info);
        }

        private void TrayIcon_BalloonTipClicked(object sender, EventArgs e)
        {
            var info = _balloonUpdate;
            _balloonUpdate = null;
            if (info == null)
                return;
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                ShowFromTray();
                await PromptUpdateAsync(info);
            }));
        }

        private async Task PromptUpdateAsync(Services.UpdateService.UpdateInfo info)
        {
            if (info.DownloadUrl == null)
            {
                // 인스톨러 asset 없음 → 브라우저로 릴리즈 페이지 열기
                var result = MessageBox.Show(
                    string.Format("새 버전 {0}이(가) 있습니다.\n다운로드 페이지를 여시겠습니까?", info.TagName),
                    "업데이트 확인",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);
                if (result == MessageBoxResult.Yes)
                    OpenUrl(info.HtmlUrl);
                return;
            }

            // 인스톨러 asset 있음 → 자동 설치 제안
            var install = MessageBox.Show(
                string.Format("새 버전 {0}이(가) 있습니다.\n지금 설치하시겠습니까?", info.TagName),
                "업데이트 확인",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);

            if (install != MessageBoxResult.Yes)
                return;

            await DownloadAndInstallAsync(info);
        }

        private async Task DownloadAndInstallAsync(Services.UpdateService.UpdateInfo info)
        {
            var ext = System.IO.Path.GetExtension(info.DownloadUrl);
            var tempPath = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "Folderss-update",
                string.Format("Folderss-{0}{1}", info.TagName, ext));

            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(tempPath));

            // 다운로드 진행률 창 구성
            var progressBar = new System.Windows.Controls.ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Height = 20
            };
            var statusLabel = new System.Windows.Controls.TextBlock
            {
                Text = string.Format("Folderss {0} 다운로드 중...", info.TagName),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var panel = new System.Windows.Controls.StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(statusLabel);
            panel.Children.Add(progressBar);

            var progressWindow = new Window
            {
                Title = "업데이트 다운로드",
                Width = 420,
                Height = 110,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.ToolWindow,
                Content = panel
            };
            progressWindow.Show();

            try
            {
                var progress = new Progress<int>(p => progressBar.Value = p);
                await Services.UpdateService.DownloadAsync(info.DownloadUrl, tempPath, progress);

                progressWindow.Close();

                if (ext.Equals(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    var packageDir = ExtractUpdatePackageDirectory(tempPath);
                    if (packageDir == null)
                    {
                        MessageBox.Show(
                            "zip 파일에서 Folderss 전체 배포본을 찾을 수 없습니다.",
                            "업데이트 오류",
                            MessageBoxButton.OK,
                            MessageBoxImage.Error);
                        return;
                    }

                    LaunchZipUpdaterBatch(packageDir);
                    ExitApp();
                    return;
                }

                LaunchInstallerBatch(tempPath);
                ExitApp();
            }
            catch (Exception ex)
            {
                progressWindow.Close();
                MessageBox.Show(
                    "다운로드 중 오류가 발생했습니다.\n" + ex.Message,
                    "업데이트 오류",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private static string ExtractUpdatePackageDirectory(string zipPath)
        {
            var extractDir = System.IO.Path.Combine(
                System.IO.Path.GetDirectoryName(zipPath), "extracted");

            if (System.IO.Directory.Exists(extractDir))
                System.IO.Directory.Delete(extractDir, true);

            System.IO.Compression.ZipFile.ExtractToDirectory(zipPath, extractDir);

            var exePath = System.IO.Directory.GetFiles(
                extractDir,
                "Folderss.exe",
                System.IO.SearchOption.AllDirectories).FirstOrDefault();
            if (exePath == null)
                return null;

            var packageDir = System.IO.Path.GetDirectoryName(exePath);
            var dllPath = System.IO.Path.Combine(packageDir, "Folderss.dll");
            var depsPath = System.IO.Path.Combine(packageDir, "Folderss.deps.json");
            var runtimeConfigPath = System.IO.Path.Combine(packageDir, "Folderss.runtimeconfig.json");

            if (!File.Exists(dllPath) || !File.Exists(depsPath) || !File.Exists(runtimeConfigPath))
                return null;

            return packageDir;
        }

        private static void LaunchZipUpdaterBatch(string packageDir)
        {
            var currentExePath = GetCurrentProcessExecutablePath();
            var installDir = System.IO.Path.GetDirectoryName(currentExePath);
            var batchPath = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "folderss_update.bat");

            // 현재 프로세스가 종료될 때까지 전체 배포본 복사를 재시도한 뒤 새 앱을 실행한다.
            var batch =
                "@echo off\r\n" +
                ":retry\r\n" +
                "xcopy /e /i /y \"" + packageDir + "\\*\" \"" + installDir + "\\\" >nul 2>&1\r\n" +
                "if errorlevel 1 (\r\n" +
                "    ping -n 2 127.0.0.1 >nul\r\n" +
                "    goto retry\r\n" +
                ")\r\n" +
                "start \"\" \"" + currentExePath + "\"\r\n" +
                "del \"%~f0\"\r\n";

            System.IO.File.WriteAllText(batchPath, batch, System.Text.Encoding.Default);

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/c \"" + batchPath + "\"",
                CreateNoWindow = true,
                UseShellExecute = false
            });
        }

        private static void LaunchInstallerBatch(string installerPath)
        {
            var batchPath = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "folderss_update.bat");

            // 설치형 자산은 현재 앱을 덮어쓰지 않고 종료 후 그대로 실행한다.
            var batch =
                "@echo off\r\n" +
                ":retry\r\n" +
                "start \"\" \"" + installerPath + "\"\r\n" +
                "if errorlevel 1 (\r\n" +
                "    ping -n 2 127.0.0.1 >nul\r\n" +
                "    goto retry\r\n" +
                ")\r\n" +
                "del \"%~f0\"\r\n";

            System.IO.File.WriteAllText(batchPath, batch, System.Text.Encoding.Default);

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = "/c \"" + batchPath + "\"",
                CreateNoWindow = true,
                UseShellExecute = false
            });
        }

        private static string GetCurrentProcessExecutablePath()
        {
            var processPath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(processPath))
                return processPath;

            using (var process = Process.GetCurrentProcess())
            {
                return process.MainModule.FileName;
            }
        }

        private static void OpenUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return;
            try
            {
                System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch { }
        }

        /// <summary>
        /// ⋯ > 화면 캡쳐: 본체 창을 숨기고 전체 화면을 찍은 뒤 오버레이에서 영역을 고르게 하고, 고르면 결과 창을 연다.
        /// 숨기는 동안 다른 프로그램 화면을 찍을 수 있지만, Folderss 자신은 찍히지 않는다.
        /// </summary>
        private async void ScreenCapture_Click(object sender, RoutedEventArgs e)
        {
            System.Windows.Media.Imaging.BitmapSource region = null;
            Hide();
            try
            {
                // ⋯ 메뉴 닫힘과 창 숨김(DWM 페이드)이 끝난 뒤 찍어야 Folderss가 캡쳐에 남지 않는다.
                await Task.Delay(300);
                System.Windows.Media.Imaging.BitmapSource screen;
                try
                {
                    screen = CaptureOverlayWindow.CaptureVirtualScreen();
                }
                catch (Exception exception) when (exception is Win32Exception || exception is System.Runtime.InteropServices.ExternalException || exception is ArgumentException || exception is OutOfMemoryException)
                {
                    // 잠긴 화면·보안 데스크톱(UAC)에서는 화면 DC를 얻지 못한다.
                    Show();
                    MessageBox.Show(this, "화면을 찍지 못했습니다.\n" + exception.Message, "화면 캡쳐", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var overlay = new CaptureOverlayWindow(screen);
                overlay.ShowDialog();
                region = overlay.Result;
            }
            finally
            {
                Show();
                Activate();
            }

            if (region != null)
                new CaptureResultWindow(region, GetCaptureSaveFolder, OnCaptureSaved, () => CaptureSettingsService.Load().SaveFolder) { Owner = this }.Show();
        }

        /// <summary>캡쳐 빠른 저장 폴더 = 설정 > 캡쳐의 기본 저장 폴더(기본: 사진 폴더). 저장할 때마다 다시 읽어 설정 변경이 열린 결과 창에도 반영된다. 폴더가 없거나 고정(📌)이면 알리고 null.</summary>
        private string GetCaptureSaveFolder()
        {
            var folder = CaptureSettingsService.Load().SaveFolder;
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                MessageBox.Show(this, "캡쳐 저장 폴더를 찾을 수 없습니다.\n" + folder + "\n\n설정 > 캡쳐에서 폴더를 바꾸거나 ▾ > 다른 이름으로 저장을 쓰세요.", "캡쳐 저장", MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }
            if (IsDestinationPinLocked(folder))
            {
                ShowPinLockedMessage();
                return null;
            }
            return folder;
        }

        private void OnCaptureSaved(string path)
        {
            if (!string.Equals(NormalizeDirectoryPath(Path.GetDirectoryName(path)), NormalizeDirectoryPath(ActivePane.CurrentPath), StringComparison.OrdinalIgnoreCase))
                return;
            ActivePane.RefreshItems();
            ActivePane.SelectAndScrollTo(path);
        }

        private void About_Click(object sender, RoutedEventArgs e)
        {
            new AboutWindow { Owner = this }.ShowDialog();
        }

        private CrashReportWindow _crashReportWindow;

        /// <summary>⋯ 메뉴 > 보기 > 크래시 정보: 하나만 띄우고, 이미 열려 있으면 앞으로 가져온다.</summary>
        private void ShowCrashReports_Click(object sender, RoutedEventArgs e)
        {
            if (_crashReportWindow != null)
            {
                if (_crashReportWindow.WindowState == WindowState.Minimized)
                    _crashReportWindow.WindowState = WindowState.Normal;
                _crashReportWindow.Activate();
                return;
            }
            _crashReportWindow = new CrashReportWindow { Owner = this };
            _crashReportWindow.Closed += (s, args) => _crashReportWindow = null;
            _crashReportWindow.Show();
        }

        private void Exit_Click(object sender, RoutedEventArgs e)
        {
            ExitApp();
        }

        // ── Tab context menu ──────────────────────────────────────────────

        private void DockManager_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            var tab = Controls.ElementTree.FindAncestor<AvalonDock.Controls.LayoutDocumentTabItem>(
                e.OriginalSource as DependencyObject);
            if (tab == null) return;

            var document = tab.Model as LayoutDocument;
            if (document == null) return;

            e.Handled = true;

            // `+ 새 패널` 탭은 닫기·잠금 대상이 아니므로 여는 방법 메뉴를 띄운다.
            if (document.ContentId == "add-folder-panel")
            {
                ShowAddPanelMenu(tab, true);
                return;
            }

            var menu = new System.Windows.Controls.ContextMenu();

            var closeItem = new System.Windows.Controls.MenuItem { Header = "닫기" };
            closeItem.IsEnabled = document.CanClose;
            closeItem.Click += (s, _) => document.Close();
            menu.Items.Add(closeItem);

            menu.Items.Add(new System.Windows.Controls.Separator());

            var lockKey = GetPanelLockKey(document);
            if (lockKey != null)
            {
                var lockItem = new System.Windows.Controls.MenuItem
                {
                    Header = "패널 잠금",
                    IsCheckable = true,
                    IsChecked = PanelLockService.IsLocked(lockKey),
                    ToolTip = "잠근 패널은 닫기가 비활성화되고, 프로그램을 다시 시작해도 잠금이 유지됩니다."
                };
                lockItem.Click += (s, _) => TogglePanelLock(document);
                menu.Items.Add(lockItem);

                menu.Items.Add(new System.Windows.Controls.Separator());
            }

            var closeOthers = new System.Windows.Controls.MenuItem { Header = "다른 탭 닫기" };
            closeOthers.Click += (s, _) => CloseTabsExcept(document);
            menu.Items.Add(closeOthers);

            var closeLeft = new System.Windows.Controls.MenuItem { Header = "왼쪽 탭 닫기" };
            closeLeft.Click += (s, _) => CloseTabsToLeft(document);
            menu.Items.Add(closeLeft);

            var closeRight = new System.Windows.Controls.MenuItem { Header = "오른쪽 탭 닫기" };
            closeRight.Click += (s, _) => CloseTabsToRight(document);
            menu.Items.Add(closeRight);

            var tabPath = GetDocumentPathForExplorer(document);
            if (tabPath != null)
            {
                menu.Items.Add(new System.Windows.Controls.Separator());

                var openInExplorer = new System.Windows.Controls.MenuItem { Header = "탐색기로 열기" };
                openInExplorer.Click += (s, _) => OpenPathInExplorer(tabPath);
                menu.Items.Add(openInExplorer);
            }

            menu.PlacementTarget = tab;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            menu.IsOpen = true;
        }

        private static string GetDocumentPathForExplorer(LayoutDocument document)
        {
            var browser = document.Content as FolderBrowser;
            if (browser != null && browser.IsInArchive)
                return browser.ArchivePath;
            if (browser != null)
                return string.IsNullOrWhiteSpace(browser.CurrentPath) ? null : browser.CurrentPath;

            var viewerHost = document.Content as ViewerHost;
            if (viewerHost != null)
                return string.IsNullOrWhiteSpace(viewerHost.CurrentFilePath) ? null : viewerHost.CurrentFilePath;

            return null;
        }

        private static void OpenPathInExplorer(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;

            if (!File.Exists(path) && !Directory.Exists(path))
            {
                MessageBox.Show("경로를 찾을 수 없습니다.", "탐색기를 열 수 없습니다", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"")
                {
                    UseShellExecute = true
                });
            }
            catch (Exception exception)
            {
                MessageBox.Show(exception.Message, "탐색기를 열 수 없습니다", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ── Panel lock ────────────────────────────────────────────────────

        // 잠긴 패널의 탭 제목에 붙는 표시. 제목은 레이아웃 XML에도 함께 저장되므로
        // 잠금 상태를 반영할 때마다 접두사를 떼고 다시 붙여 중복을 막는다.
        private const string LockedTitlePrefix = "🔒 ";

        // 항상 닫을 수 없는 고정 탭 — 잠금 대상이 아니다.
        private static readonly HashSet<string> FixedDocumentContentIds =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "left-folder",
                "right-folder",
                "add-folder-panel"
            };

        // 잠금 상태를 저장할 키. 잠글 수 없는 탭이면 null이다.
        // 폴더 패널은 폴더를 이동해도 잠금이 유지되도록 패널 ID만, 뷰어 탭은 파일 경로를 키로 쓴다.
        private static string GetPanelLockKey(LayoutDocument document)
        {
            var contentId = document == null ? null : document.ContentId;
            if (string.IsNullOrWhiteSpace(contentId) || FixedDocumentContentIds.Contains(contentId))
                return null;

            var panelId = TryGetFolderPanelId(contentId);
            if (panelId != null)
                return "folder-panel|" + panelId;

            var viewerPath = GetViewerPathFromContentId(contentId);
            if (!string.IsNullOrWhiteSpace(viewerPath))
                return "viewer|" + (NormalizeFilePath(viewerPath) ?? viewerPath).ToLowerInvariant();

            return contentId;
        }

        private static bool IsPanelLocked(LayoutDocument document)
        {
            var lockKey = GetPanelLockKey(document);
            return lockKey != null && PanelLockService.IsLocked(lockKey);
        }

        private void TogglePanelLock(LayoutDocument document)
        {
            var lockKey = GetPanelLockKey(document);
            if (lockKey == null)
                return;

            PanelLockService.SetLocked(lockKey, !PanelLockService.IsLocked(lockKey));
            ApplyPanelLockState(document);
            CommandManager.InvalidateRequerySuggested();
        }

        // 저장된 잠금 상태를 모든 문서 탭의 닫기 가능 여부와 제목에 반영한다.
        private void ApplyPanelLockStates()
        {
            foreach (var document in GetAllLayoutDocuments().ToList())
                ApplyPanelLockState(document);
            CommandManager.InvalidateRequerySuggested();
        }

        private void ApplyPanelLockState(LayoutDocument document)
        {
            if (document == null)
                return;

            // 레이아웃 XML에 CanClose가 남아 있어도 고정 탭은 항상 닫을 수 없어야 한다.
            if (FixedDocumentContentIds.Contains(document.ContentId ?? string.Empty))
            {
                document.CanClose = false;
                return;
            }

            var lockKey = GetPanelLockKey(document);
            if (lockKey == null)
                return;

            var locked = PanelLockService.IsLocked(lockKey);
            // 패널 최대화 중에는 잠금과 무관하게 닫기가 막혀 있으므로 CanClose를 되돌리지 않는다.
            if (!_isPanelMaximized)
                document.CanClose = !locked;
            document.Title = FormatDocumentTitle(document.Title, locked);
        }

        // 탭 제목을 갱신하면서 잠금 표시를 유지한다.
        private const string ModifiedTitleSuffix = " *";

        /// <summary>
        /// 탭 제목을 쓴다. 잠금 접두사(🔒)와 미저장 표시(' *')는 여기서 상태를 보고 다시 붙이므로,
        /// 호출자는 기본 제목이든 현재 제목이든 그대로 넘겨도 된다.
        /// </summary>
        private static void SetDocumentTitle(LayoutContent content, string title)
        {
            if (content == null)
                return;

            var baseTitle = StripModifiedTitleSuffix(title);
            var viewerHost = content.Content as ViewerHost;
            if (viewerHost != null && viewerHost.IsModified)
                baseTitle = StripLockedTitlePrefix(baseTitle) + ModifiedTitleSuffix;

            content.Title = FormatDocumentTitle(baseTitle, IsPanelLocked(content as LayoutDocument));
        }

        private static string StripModifiedTitleSuffix(string title)
        {
            while (!string.IsNullOrEmpty(title) &&
                title.EndsWith(ModifiedTitleSuffix, StringComparison.Ordinal))
            {
                title = title.Substring(0, title.Length - ModifiedTitleSuffix.Length);
            }

            return title;
        }

        private static string FormatDocumentTitle(string title, bool locked)
        {
            var baseTitle = StripLockedTitlePrefix(title);
            return locked ? LockedTitlePrefix + baseTitle : baseTitle;
        }

        private static string StripLockedTitlePrefix(string title)
        {
            while (!string.IsNullOrEmpty(title) &&
                title.StartsWith(LockedTitlePrefix, StringComparison.Ordinal))
            {
                title = title.Substring(LockedTitlePrefix.Length);
            }

            return title;
        }

        private List<LayoutDocument> GetSiblingDocuments(LayoutDocument target)
        {
            var pane = target.Parent as LayoutDocumentPane;
            if (pane == null) return new List<LayoutDocument>();
            return pane.Children.OfType<LayoutDocument>().ToList();
        }

        private void CloseTabsExcept(LayoutDocument target)
        {
            foreach (var doc in GetSiblingDocuments(target)
                .Where(d => !ReferenceEquals(d, target) && d.CanClose).ToList())
                doc.Close();
        }

        private void CloseTabsToLeft(LayoutDocument target)
        {
            var siblings = GetSiblingDocuments(target);
            var idx = siblings.IndexOf(target);
            foreach (var doc in siblings.Take(idx).Where(d => d.CanClose).ToList())
                doc.Close();
        }

        private void CloseTabsToRight(LayoutDocument target)
        {
            var siblings = GetSiblingDocuments(target);
            var idx = siblings.IndexOf(target);
            foreach (var doc in siblings.Skip(idx + 1).Where(d => d.CanClose).ToList())
                doc.Close();
        }

        private void DisposeAllDisposableDocumentContent()
        {
            foreach (var doc in DockManager.Layout.Descendents().OfType<LayoutDocument>().ToList())
                DisposeDocumentContent(doc);
        }

        private void DisposeDocumentContent(LayoutDocument document)
        {
            var disposable = document == null ? null : document.Content as IDisposable;
            if (disposable != null)
                disposable.Dispose();
            if (document != null && document.ContentId == "console")
                _consolePanel = null;
            if (document != null && document.ContentId == "disk-usage")
                _diskUsagePanel = null;
        }

        private Controls.ConsolePanel GetConsolePanel()
        {
            if (_consolePanel != null)
                return _consolePanel;

            _consolePanel = new Controls.ConsolePanel();
            _consolePanel.ActiveDirectoryProvider = () => ActivePane.FileSystemPath;
            _consolePanel.GotFocus += ConsolePanel_GotFocus;
            _consolePanel.MaximizeRequested += (s, ev) => TogglePanelMaximize();
            _consolePanel.MinimizeRequested += (s, ev) => CloseConsoleDocument();
            return _consolePanel;
        }

        private void ConsolePanel_GotFocus(object sender, RoutedEventArgs e)
        {
            if (_restoringPanelLayout)
                return;

            var doc = DockManager.Layout.Descendents()
                .OfType<LayoutDocument>()
                .FirstOrDefault(d => d.ContentId == "console");
            if (doc != null && !doc.IsActive)
                doc.IsActive = true;
        }

        private void CloseConsoleDocument()
        {
            var doc = DockManager.Layout.Descendents()
                .OfType<LayoutDocument>()
                .FirstOrDefault(d => d.ContentId == "console");
            // 잠긴 콘솔 패널은 패널 안의 닫기 버튼으로도 닫지 않는다.
            if (doc != null && doc.CanClose)
                doc.Close();
        }

        private void BuildDefaultDockLayout()
        {
            var root = new LayoutRoot();
            var rootPanel = new LayoutPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal
            };
            var favoritesColumn = new LayoutPanel
            {
                Orientation = System.Windows.Controls.Orientation.Vertical,
                DockWidth = new GridLength(230)
            };
            var diskUsageMiniPane = new LayoutAnchorablePane
            {
                DockHeight = new GridLength(170)
            };
            diskUsageMiniPane.Children.Add(CreateDiskUsageMiniAnchorable());
            var favoritesPane = new LayoutAnchorablePane();
            favoritesPane.Children.Add(new LayoutAnchorable
            {
                Title = "즐겨찾기",
                ContentId = "favorites",
                Content = FavoritesPanel,
                CanClose = true,
                CanHide = true,
                CanAutoHide = true
            });
            favoritesColumn.Children.Add(diskUsageMiniPane);
            favoritesColumn.Children.Add(favoritesPane);
            var leftPane = new LayoutDocumentPane();
            leftPane.Children.Add(new LayoutDocument
            {
                Title = "왼쪽 폴더",
                ContentId = "left-folder",
                Content = LeftPane,
                CanClose = false
            });
            leftPane.Children.Add(new LayoutDocument
            {
                Title = "＋ 새 패널",
                ContentId = "add-folder-panel",
                Content = new System.Windows.Controls.Grid(),
                CanClose = false
            });

            var rightPane = new LayoutDocumentPane();
            rightPane.Children.Add(new LayoutDocument
            {
                Title = "오른쪽 폴더",
                ContentId = "right-folder",
                Content = RightPane,
                CanClose = false
            });

            var consolePane = new LayoutDocumentPane
            {
                DockHeight = new GridLength(230)
            };
            DockLayoutService.ApplyConsoleMinimumSize(consolePane);
            consolePane.Children.Add(new LayoutDocument
            {
                Title = "콘솔",
                ContentId = "console",
                Content = GetConsolePanel(),
                CanClose = true
            });

            var leftColumn = new LayoutDocumentPaneGroup
            {
                Orientation = System.Windows.Controls.Orientation.Vertical
            };
            leftColumn.Children.Add(leftPane);
            leftColumn.Children.Add(consolePane);

            var documents = new LayoutDocumentPaneGroup
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal
            };
            documents.Children.Add(leftColumn);
            documents.Children.Add(rightPane);

            rootPanel.Children.Add(favoritesColumn);
            rootPanel.Children.Add(documents);
            root.RootPanel = rootPanel;
            DockManager.Layout = root;
        }

        private LayoutAnchorable CreateDiskUsageMiniAnchorable()
        {
            return new LayoutAnchorable
            {
                Title = "디스크 사용량",
                ContentId = "disk-usage-mini",
                Content = DiskUsageMiniPanel,
                CanClose = false,
                CanHide = true,
                CanAutoHide = true
            };
        }

        // 저장된 레이아웃(구버전)에 disk-usage-mini 앵커러블이 없으면 즐겨찾기 위에 삽입한다.
        private void EnsureDiskUsageMiniDock()
        {
            if (FindDock("disk-usage-mini") != null)
                return;

            var pane = new LayoutAnchorablePane
            {
                DockHeight = new GridLength(170)
            };
            pane.Children.Add(CreateDiskUsageMiniAnchorable());

            var favoritesPane = FindDock("favorites")?.Parent as LayoutAnchorablePane;
            var parentPanel = favoritesPane?.Parent as LayoutPanel;
            if (favoritesPane == null || parentPanel == null)
            {
                var rootPanel = DockManager.Layout == null ? null : DockManager.Layout.RootPanel;
                rootPanel?.InsertChildAt(0, pane);
                return;
            }

            var index = parentPanel.IndexOfChild(favoritesPane);
            if (parentPanel.Orientation == System.Windows.Controls.Orientation.Vertical)
            {
                parentPanel.InsertChildAt(index, pane);
                return;
            }

            // 가로 패널 안에 즐겨찾기만 있는 구버전 레이아웃: 세로 컬럼으로 감싼다.
            var column = new LayoutPanel
            {
                Orientation = System.Windows.Controls.Orientation.Vertical,
                DockWidth = favoritesPane.DockWidth
            };
            parentPanel.InsertChildAt(index, column);
            column.Children.Add(pane);
            column.Children.Add(favoritesPane);
        }

        private LayoutAnchorable CreateFavoritesDock()
        {
            var rootPanel = DockManager.Layout == null ? null : DockManager.Layout.RootPanel;
            if (rootPanel == null)
                return null;
            var hostPanel = rootPanel.Children
                .OfType<LayoutPanel>()
                .FirstOrDefault(panel => panel.Orientation == System.Windows.Controls.Orientation.Horizontal)
                ?? rootPanel;

            var pane = new LayoutAnchorablePane
            {
                DockWidth = new GridLength(230)
            };
            var dock = new LayoutAnchorable
            {
                Title = "즐겨찾기",
                ContentId = "favorites",
                Content = FavoritesPanel,
                CanClose = true,
                CanHide = true,
                CanAutoHide = true
            };

            pane.Children.Add(dock);
            hostPanel.InsertChildAt(0, pane);
            return dock;
        }

        private LayoutDocumentPane EnsureConsolePane()
        {
            var existingConsolePane = DockManager.Layout.Descendents()
                .OfType<LayoutDocumentPane>()
                .FirstOrDefault(pane => pane.Children.OfType<LayoutDocument>()
                    .Any(child => child.ContentId == "console"));
            if (existingConsolePane != null)
                return existingConsolePane;

            var leftPane = DockManager.Layout.Descendents()
                .OfType<LayoutDocumentPane>()
                .FirstOrDefault(pane => pane.Children.OfType<LayoutDocument>()
                    .Any(child => child.ContentId == "left-folder"));
            if (leftPane == null)
                return null;

            var consolePane = new LayoutDocumentPane
            {
                DockHeight = new GridLength(230)
            };
            DockLayoutService.ApplyConsoleMinimumSize(consolePane);

            var parentGroup = leftPane.Parent as LayoutDocumentPaneGroup;
            if (parentGroup != null &&
                parentGroup.Orientation == System.Windows.Controls.Orientation.Vertical)
            {
                parentGroup.Children.Add(consolePane);
                return consolePane;
            }

            if (parentGroup == null)
                return null;

            var leftPaneIndex = parentGroup.IndexOfChild(leftPane);
            if (leftPaneIndex < 0)
                return null;

            var leftColumn = new LayoutDocumentPaneGroup
            {
                Orientation = System.Windows.Controls.Orientation.Vertical,
                DockWidth = leftPane.DockWidth
            };
            parentGroup.RemoveChild(leftPane);
            parentGroup.InsertChildAt(leftPaneIndex, leftColumn);
            leftColumn.Children.Add(leftPane);
            leftColumn.Children.Add(consolePane);
            return consolePane;
        }

        private void MigrateLegacyConsoleTabLayout()
        {
            var leftDocument = DockManager.Layout.Descendents()
                .OfType<LayoutDocument>()
                .FirstOrDefault(document => document.ContentId == "left-folder");
            var consoleDocument = DockManager.Layout.Descendents()
                .OfType<LayoutDocument>()
                .FirstOrDefault(document => document.ContentId == "console");
            var sourcePane = leftDocument == null ? null : leftDocument.Parent as LayoutDocumentPane;

            if (sourcePane == null || consoleDocument == null ||
                !ReferenceEquals(sourcePane, consoleDocument.Parent))
            {
                return;
            }

            sourcePane.RemoveChild(consoleDocument);
            var targetPane = EnsureConsolePane();
            if (targetPane == null)
            {
                sourcePane.Children.Add(consoleDocument);
                return;
            }

            targetPane.Children.Add(consoleDocument);
        }

        private void ShowConsolePanel()
        {
            var doc = DockManager.Layout.Descendents()
                .OfType<LayoutDocument>()
                .FirstOrDefault(d => d.ContentId == "console");

            if (doc == null)
            {
                var targetPane = EnsureConsolePane();
                if (targetPane == null)
                    return;

                doc = new LayoutDocument
                {
                    Title = "콘솔",
                    ContentId = "console",
                    Content = GetConsolePanel(),
                    CanClose = true
                };
                ApplyPanelLockState(doc);
                doc.Closed += (s, e) => DisposeDocumentContent(doc);
                targetPane.Children.Add(doc);
            }

            doc.IsActive = true;

            var panel = GetConsolePanel();
            if (panel != null)
            {
                panel.EnsureStarted();
                Dispatcher.BeginInvoke(new Action(panel.FocusCommandBox), DispatcherPriority.Input);
            }
        }

        private void ShowConsole_Click(object sender, RoutedEventArgs e)
        {
            ShowConsolePanel();
        }

        private void DockManager_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            var tab = Controls.ElementTree.FindAncestor<AvalonDock.Controls.LayoutDocumentTabItem>(
                e.OriginalSource as DependencyObject);
            var document = tab == null ? null : tab.Model as LayoutDocument;
            if (document == null || document.ContentId != "add-folder-panel" || _openingPanelFromAddTab)
                return;

            e.Handled = true;
            if (IsAddPanelMenuArrow(e.OriginalSource as DependencyObject))
            {
                ShowAddPanelMenu(tab, false);
                return;
            }
            _openingPanelFromAddTab = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    AddFolderPanel(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
                }
                finally
                {
                    _openingPanelFromAddTab = false;
                }
            }), DispatcherPriority.Background);
        }
    }
}

