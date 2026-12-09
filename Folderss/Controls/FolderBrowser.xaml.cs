using Folderss.Models;
using Folderss.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Folderss.Controls
{
    public partial class FolderBrowser : UserControl
    {
        private const int HistoryLimit = 10;
        private readonly ObservableCollection<FileSystemItem> _items = new ObservableCollection<FileSystemItem>();
        private readonly Stack<string> _backHistory = new Stack<string>();
        private readonly Stack<string> _forwardHistory = new Stack<string>();
        private int _previewRequestId;
        private bool _showHidden;
        private string _sortProperty = "Name";
        private bool _sortAscending = true;
        private bool _updatingDriveCombo;
        private FileSystemWatcher _watcher;
        private DispatcherTimer _refreshDebounce;
        private Point _dragStartPoint;
        private bool _dragPending;
        private bool _treeViewVisible;
        private string _treeRootPath;
        private string _pinnedPath;
        private bool _treeNavigationInProgress;
        private bool _updatingTreeSelection;
        private bool _updatingPinButton;
        private bool _applyIgnoreRules;
        private int _ignoredCount;
        // 검색 창에서 넘어온 결과 파일 집합. 폴더는 결과를 품고 있는 것만 보인다. null이면 필터 없음.
        private HashSet<string> _resultFilterFiles;
        private HashSet<string> _resultFilterFolders;
        private string _resultFilterRoot;
        private static readonly GridLength VisibleTreeColumnWidth = new GridLength(220);
        private static readonly GridLength VisibleTreeSplitterWidth = new GridLength(6);

        public event EventHandler Activated;
        public event EventHandler PathChanged;
        public event EventHandler<string> FileOpenRequested;
        /// <summary>파일 두 개를 골라 "선택한 두 파일 비교"를 눌렀다. 목록 순서대로 [왼쪽(변경 전), 오른쪽(변경 후)].</summary>
        public event EventHandler<string[]> CompareFilesRequested;
        /// <summary>폴더 두 개를 골라 "선택한 두 폴더 비교"를 눌렀다. 목록 순서대로 [왼쪽, 오른쪽].</summary>
        public event EventHandler<string[]> CompareFoldersRequested;
        /// <summary>안전 모드에서 Ctrl+V. 붙여넣기는 호스트(폴더 비교 창)가 작업 이력으로 실행한다.</summary>
        public event EventHandler PasteRequested;
        /// <summary>안전 모드에서 목록 우클릭. 호스트가 이력에 남는 동작만 담은 메뉴를 띄운다(선택은 이미 맞춰져 있음).</summary>
        public event EventHandler ContextMenuRequested;
        /// <summary>목록 선택이 바뀌었다(폴더 비교 창이 반대쪽 같은 이름을 따라 고를 때 쓴다).</summary>
        public event EventHandler SelectedItemsChanged;
        /// <summary>선택한 파일의 사용 중인 프로세스 조회를 요청했다.</summary>
        public event EventHandler<string> InspectLockingProcessesRequested;

        private bool _safeMode;
        private Action<FileSystemItem> _compareDecorator;
        private bool _hideCompareSame;
        private GridViewColumn _compareColumn;

        public string CurrentPath { get; private set; }
        public bool IsActive { get; private set; }
        public bool IsTreeViewVisible { get { return _treeViewVisible; } }
        public string TreeRootPath { get { return _treeRootPath; } }
        public bool IsFolderPinned { get { return !string.IsNullOrWhiteSpace(_pinnedPath); } }
        public string PinnedPath { get { return _pinnedPath; } }
        public HashSet<string> CutPaths { get; set; }

        public FileSystemItem SelectedItem
        {
            get { return FileList.SelectedItem as FileSystemItem; }
        }

        /// <summary>
        /// 파일 두 개(폴더 제외)만 골랐으면 [왼쪽, 오른쪽] 경로, 아니면 null. 선택 순서가 아니라 목록에 보이는 순서로 정한다.
        /// 우클릭 메뉴와 ⋯ 메뉴의 "두 파일 비교"가 같은 규칙을 쓴다.
        /// </summary>
        public string[] GetSelectedFilePair()
        {
            var selected = SelectedItems;
            if (selected.Count != 2 || selected.Any(item => item.IsDirectory))
                return null;
            return selected.OrderBy(item => FileList.Items.IndexOf(item)).Select(item => item.FullPath).ToArray();
        }

        /// <summary>폴더 두 개(파일 제외)만 골랐으면 [왼쪽, 오른쪽] 경로, 아니면 null. 규칙은 <see cref="GetSelectedFilePair"/>와 같다.</summary>
        public string[] GetSelectedFolderPair()
        {
            var selected = SelectedItems;
            if (selected.Count != 2 || selected.Any(item => !item.IsDirectory))
                return null;
            return selected.OrderBy(item => FileList.Items.IndexOf(item)).Select(item => item.FullPath).ToArray();
        }

        /// <summary>목록에 지금 보이는 항목(필터 적용 후, 화면 순서). 명령 팔레트 '@'용.</summary>
        public IReadOnlyList<FileSystemItem> CurrentItems
        {
            get
            {
                var view = CollectionViewSource.GetDefaultView(FileList.ItemsSource);
                return view == null ? _items.ToList() : view.Cast<object>().OfType<FileSystemItem>().ToList();
            }
        }

        public IList<FileSystemItem> SelectedItems
        {
            get { return FileList.SelectedItems.Cast<FileSystemItem>().ToList(); }
        }

        /// <summary>
        /// 폴더 비교 창용 "이력에 남는 작업만" 모드. 켜면 끌어다 놓기(들여오기·내보내기)·잘라내기·Windows 셸 우클릭 메뉴를 막고,
        /// 붙여넣기와 목록 우클릭은 <see cref="PasteRequested"/>/<see cref="ContextMenuRequested"/>로 호스트에 넘긴다.
        /// 메인 창 패널은 끈 채로 쓴다.
        /// </summary>
        public bool SafeMode
        {
            get { return _safeMode; }
            set
            {
                _safeMode = value;
                FileList.AllowDrop = !value;
            }
        }

        /// <summary>
        /// 목록 항목마다 비교 표시(<see cref="FileSystemItem.CompareMark"/> 등)를 채우는 함수를 건다. 새로 고칠 때마다 다시 입힌다.
        /// null이면 비교 표시와 비교 열을 없앤다.
        /// </summary>
        public void SetCompareOverlay(Action<FileSystemItem> decorate)
        {
            _compareDecorator = decorate;
            UpdateCompareColumn();
            ApplyCompareOverlay();
            if (FileList.ItemsSource != null)
                ApplyFilter();
        }

        /// <summary>비교 표시가 "같음"인 항목을 숨긴다(차이만 보기).</summary>
        public bool HideCompareSame
        {
            get { return _hideCompareSame; }
            set
            {
                _hideCompareSame = value;
                if (FileList.ItemsSource != null)
                    ApplyFilter();
            }
        }

        /// <summary>아래쪽 내용 미리보기·속성 영역을 보이거나 숨긴다.</summary>
        public void SetPreviewVisible(bool visible)
        {
            var visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            PreviewArea.Visibility = visibility;
            PreviewSplitter.Visibility = visibility;
            PreviewSplitterRow.Height = visible ? new GridLength(6) : new GridLength(0);
            PreviewRow.MinHeight = visible ? 120 : 0;
            PreviewRow.Height = visible ? new GridLength(3, GridUnitType.Star) : new GridLength(0);
        }

        /// <summary>이름(대소문자 무시)이 같은 항목을 하나만 골라 보이게 한다. 없으면 선택을 비운다.</summary>
        public void SelectByName(string name)
        {
            var match = FileList.Items.Cast<FileSystemItem>()
                .FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
            FileList.SelectedItems.Clear();
            if (match == null)
                return;
            FileList.SelectedItem = match;
            FileList.ScrollIntoView(match);
        }

        /// <summary>보이는 순서에서 선택 항목 다음(<paramref name="forward"/>가 false면 이전)의 차이 항목을 골라 보이게 한다. 없으면 false.</summary>
        public bool SelectNextDifference(bool forward)
        {
            var items = FileList.Items.Cast<FileSystemItem>().ToList();
            if (items.Count == 0)
                return false;
            var start = FileList.SelectedItem is FileSystemItem current ? items.IndexOf(current) : (forward ? -1 : items.Count);
            for (var i = start + (forward ? 1 : -1); i >= 0 && i < items.Count; i += forward ? 1 : -1)
            {
                var mark = items[i].CompareMark;
                if (mark == null || mark == "Same")
                    continue;
                FileList.SelectedItems.Clear();
                FileList.SelectedItem = items[i];
                FileList.ScrollIntoView(items[i]);
                return true;
            }
            return false;
        }

        private void ApplyCompareOverlay()
        {
            foreach (var item in _items)
            {
                item.CompareMark = null;
                item.CompareText = null;
                item.CompareTip = null;
                _compareDecorator?.Invoke(item);
            }
        }

        /// <summary>비교 표시가 걸려 있을 때만 "비교" 열을 맨 끝에 둔다(GridViewColumn은 숨길 수 없어 넣고 뺀다).</summary>
        private void UpdateCompareColumn()
        {
            var gridView = FileList.View as GridView;
            if (gridView == null)
                return;

            if (_compareDecorator == null)
            {
                if (_compareColumn != null)
                    gridView.Columns.Remove(_compareColumn);
                return;
            }
            if (_compareColumn == null)
            {
                var cell = new FrameworkElementFactory(typeof(TextBlock));
                cell.SetBinding(TextBlock.TextProperty, new Binding("CompareText"));
                cell.SetBinding(ToolTipProperty, new Binding("CompareTip"));
                _compareColumn = new GridViewColumn
                {
                    Width = 90,
                    Header = new GridViewColumnHeader { Content = GetBaseHeaderLabel("CompareText"), Tag = "CompareText" },
                    CellTemplate = new DataTemplate { VisualTree = cell }
                };
            }
            if (!gridView.Columns.Contains(_compareColumn))
                gridView.Columns.Add(_compareColumn);
        }

        public FolderBrowser()
        {
            InitializeComponent();
            FileList.ItemsSource = _items;
            FileList.AddHandler(GridViewColumnHeader.ClickEvent, new RoutedEventHandler(ColumnHeader_Click));
            CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, Copy_Executed, Copy_CanExecute));
            CommandBindings.Add(new CommandBinding(ApplicationCommands.Cut, Cut_Executed, Cut_CanExecute));
            CommandBindings.Add(new CommandBinding(ApplicationCommands.Paste, Paste_Executed, Paste_CanExecute));
            PopulateDrives();
            var view = CollectionViewSource.GetDefaultView(_items);
            view.SortDescriptions.Add(new SortDescription("IsDirectory", ListSortDirection.Descending));
            view.SortDescriptions.Add(new SortDescription("Name", ListSortDirection.Ascending));
        }

        private void FolderBrowser_Loaded(object sender, RoutedEventArgs e)
        {
            UpdateSortHeaders();
        }

        private void FolderBrowser_Unloaded(object sender, RoutedEventArgs e)
        {
            StopWatcher();
            _refreshDebounce?.Stop();
        }

        private void StartWatcher(string path)
        {
            StopWatcher();
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                return;

            try
            {
                _watcher = new FileSystemWatcher(path)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                    EnableRaisingEvents = true
                };
                _watcher.Created += OnFileSystemChanged;
                _watcher.Deleted += OnFileSystemChanged;
                _watcher.Renamed += OnFileSystemChanged;
                _watcher.Error += OnWatcherError;
            }
            catch
            {
                _watcher = null;
            }
        }

        private void StopWatcher()
        {
            if (_watcher == null)
                return;
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }

        private void OnFileSystemChanged(object sender, FileSystemEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(ScheduleRefresh), DispatcherPriority.Background);
        }

        private void OnWatcherError(object sender, ErrorEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(StopWatcher), DispatcherPriority.Background);
        }

        private void ScheduleRefresh()
        {
            if (_refreshDebounce == null)
            {
                _refreshDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
                _refreshDebounce.Tick += (s, e) =>
                {
                    _refreshDebounce.Stop();
                    RefreshItems();
                };
            }
            _refreshDebounce.Stop();
            _refreshDebounce.Start();
        }

        private void PopulateDrives()
        {
            foreach (var drive in DriveInfo.GetDrives())
                DriveComboBox.Items.Add(drive.RootDirectory.FullName);
        }

        public void Initialize(string initialPath)
        {
            NavigateTo(initialPath, false);
        }

        public void SetActive(bool active)
        {
            IsActive = active;
            PaneBorder.SetResourceReference(
                Border.BorderBrushProperty,
                active ? "AccentBrush" : "BorderBrush");
            PaneBorder.BorderThickness = new Thickness(1);
        }

        public void RefreshItems()
        {
            if (string.IsNullOrWhiteSpace(CurrentPath))
                return;
            if (IsInArchive)
            {
                LoadArchiveListing(null, false, false);
                return;
            }

            // 보고 있던 폴더가 지워졌으면(트리에서 지운 폴더를 보고 있던 경우 등) 남아 있는 가장 가까운 상위 폴더로 옮긴다.
            // 상위가 하나도 없으면(네트워크 끊김 등) 그대로 두어 아래에서 오류를 알린다.
            if (!Directory.Exists(CurrentPath))
            {
                var existingParent = FindExistingAncestor(CurrentPath);
                if (existingParent != null)
                {
                    NavigateTo(existingParent, false);
                    return;
                }
            }

            try
            {
                var entries = new List<FileSystemItem>();
                var directory = new DirectoryInfo(CurrentPath);
                // ignore 규칙은 새로 고침마다 다시 읽는다. 규칙 파일은 몇 개 안 되고 사용자가 .gitignore를 고친 직후에도 맞아야 한다.
                var ignoreRules = _applyIgnoreRules ? IgnoreRuleSet.LoadFor(CurrentPath) : null;
                var ignoredCount = 0;

                foreach (var childDirectory in directory.EnumerateDirectories())
                {
                    if (!_showHidden && (childDirectory.Attributes & FileAttributes.Hidden) != 0)
                        continue;
                    if (ignoreRules != null && ignoreRules.IsIgnored(childDirectory.FullName, true))
                    {
                        ignoredCount++;
                        continue;
                    }

                    var directoryLinkTarget = FilePreviewService.GetLinkTarget(childDirectory);
                    entries.Add(new FileSystemItem
                    {
                        Name = childDirectory.Name,
                        FullPath = childDirectory.FullName,
                        IsDirectory = true,
                        ModifiedAt = childDirectory.LastWriteTime,
                        IsCut = CutPaths != null && CutPaths.Contains(childDirectory.FullName),
                        IsLink = directoryLinkTarget != null,
                        LinkTarget = directoryLinkTarget
                    });
                }

                foreach (var file in directory.EnumerateFiles())
                {
                    if (!_showHidden && (file.Attributes & FileAttributes.Hidden) != 0)
                        continue;
                    if (ignoreRules != null && ignoreRules.IsIgnored(file.FullName, false))
                    {
                        ignoredCount++;
                        continue;
                    }

                    var fileLinkTarget = FilePreviewService.GetLinkTarget(file);
                    entries.Add(new FileSystemItem
                    {
                        Name = file.Name,
                        FullPath = file.FullName,
                        IsDirectory = false,
                        Size = file.Length,
                        ModifiedAt = file.LastWriteTime,
                        IsCut = CutPaths != null && CutPaths.Contains(file.FullName),
                        IsLink = fileLinkTarget != null,
                        LinkTarget = fileLinkTarget
                    });
                }

                _ignoredCount = ignoredCount;
                UpdateIgnoreRulesToolTip(ignoreRules);

                _items.Clear();
                foreach (var item in entries)
                    _items.Add(item);

                ApplyCompareOverlay();
                ApplyFilter();
                UpdateStatusText();
                ApplyPendingSelection();
            }
            catch (UnauthorizedAccessException)
            {
                MessageBox.Show("이 폴더에 접근할 권한이 없습니다.", "Folderss", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception exception)
            {
                MessageBox.Show(exception.Message, "폴더를 열 수 없습니다", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        public void NavigateTo(string path, bool addHistory = true)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')));
            }
            catch (Exception exception)
            {
                MessageBox.Show(exception.Message, "잘못된 경로", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!Directory.Exists(fullPath))
            {
                if (TryNavigateIntoArchive(fullPath, addHistory))
                    return;
                RemoveMissingTreePath(fullPath);
                MessageBox.Show("폴더가 존재하지 않습니다.", "Folderss", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (addHistory && !string.IsNullOrWhiteSpace(CurrentPath) &&
                !string.Equals(CurrentPath, fullPath, StringComparison.OrdinalIgnoreCase))
            {
                PushHistory(_backHistory, CurrentPath);
                _forwardHistory.Clear();
            }

            // 검색 결과 필터는 검색 대상 폴더 아래에서만 의미가 있다. 밖으로 나가면 조용히 풀어 빈 목록이 보이지 않게 한다.
            if (_resultFilterFiles != null && !IsUnderResultFilterRoot(fullPath))
                ClearSearchResultFilter();

            ExitArchiveState();
            CurrentPath = fullPath;
            SearchBox.Text = string.Empty;
            SyncTreeAfterNavigation(fullPath);
            UpdatePathBoxText();
            SyncDriveComboBox();
            RefreshItems();
            StartWatcher(fullPath);

            var handler = PathChanged;
            if (handler != null)
                handler(this, EventArgs.Empty);
        }

        private void ApplyFilter()
        {
            var view = CollectionViewSource.GetDefaultView(FileList.ItemsSource);
            var query = SearchBox.Text.Trim();
            var resultFiles = _resultFilterFiles;
            var resultFolders = _resultFilterFolders;
            var hideSame = _hideCompareSame && _compareDecorator != null;
            view.Filter = item =>
            {
                var fileItem = item as FileSystemItem;
                if (fileItem == null)
                    return false;
                if (query.Length > 0 && fileItem.Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) < 0)
                    return false;
                if (hideSame && fileItem.CompareMark == "Same")
                    return false;
                if (resultFiles == null)
                    return true;
                return fileItem.IsDirectory
                    ? resultFolders.Contains(fileItem.FullPath)
                    : resultFiles.Contains(fileItem.FullPath);
            };
            view.Refresh();
            var filtering = query.Length > 0 || resultFiles != null || hideSame;
            FilteredCountText.Text = !filtering
                ? string.Format("{0:N0}개", _items.Count)
                : string.Format("{0:N0}/{1:N0}개", view.Cast<object>().Count(), _items.Count);
        }

        private void UpdateStatusText()
        {
            if (IsInArchive)
            {
                UpdateArchiveStatusText();
                return;
            }
            StatusText.Text = _ignoredCount > 0
                ? string.Format("{0:N0}개 항목 · ignore 규칙으로 {1:N0}개 숨김", _items.Count, _ignoredCount)
                : string.Format("{0:N0}개 항목", _items.Count);
        }

        private void UpdateIgnoreRulesToolTip(IgnoreRuleSet rules)
        {
            const string baseText = ".gitignore / .folderssignore 규칙에 직접 해당하는 항목 숨기기";
            if (rules == null)
            {
                IgnoreRulesButton.ToolTip = baseText;
                return;
            }

            IgnoreRulesButton.ToolTip = rules.SourceFiles.Count == 0
                ? baseText + "\n적용 중인 규칙 파일 없음 (저장소 루트의 .git이 있는 곳부터 .gitignore를 읽습니다)"
                : baseText + "\n적용 중인 규칙 파일:\n" + string.Join("\n", rules.SourceFiles);
        }

        public bool HasSearchResultFilter
        {
            get { return _resultFilterFiles != null; }
        }

        /// <summary>
        /// 검색 창의 결과 파일들만 보이도록 목록을 걸러 낸다. 폴더는 결과를 하나라도 품고 있는 것만 남아 결과가 있는 하위 폴더로
        /// 내려갈 수 있고, 필터는 <paramref name="rootPath"/> 아래를 벗어나 이동하거나 배너의 해제 버튼을 누를 때까지 유지된다.
        /// </summary>
        public void ApplySearchResultFilter(string rootPath, IEnumerable<string> filePaths, string description)
        {
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var root = NormalizeFilterRoot(rootPath);

            foreach (var path in filePaths ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(path))
                    continue;

                string fullPath;
                try { fullPath = Path.GetFullPath(path); }
                catch (Exception) { continue; }

                files.Add(fullPath);
                var parent = Path.GetDirectoryName(fullPath);
                while (!string.IsNullOrEmpty(parent) && folders.Add(parent))
                {
                    if (root != null && string.Equals(parent.TrimEnd('\\', '/'), root, StringComparison.OrdinalIgnoreCase))
                        break;
                    parent = Path.GetDirectoryName(parent);
                }
            }

            _resultFilterFiles = files;
            _resultFilterFolders = folders;
            _resultFilterRoot = root;
            ResultFilterText.Text = string.Format(
                "검색 결과만 표시 — \"{0}\" ({1:N0}개 파일)",
                string.IsNullOrWhiteSpace(description) ? "(검색어 없음)" : description,
                files.Count);
            ResultFilterBanner.Visibility = Visibility.Visible;

            if (FileList.ItemsSource != null)
                ApplyFilter();
        }

        public void ClearSearchResultFilter()
        {
            if (_resultFilterFiles == null)
                return;

            _resultFilterFiles = null;
            _resultFilterFolders = null;
            _resultFilterRoot = null;
            ResultFilterBanner.Visibility = Visibility.Collapsed;

            if (FileList.ItemsSource != null)
                ApplyFilter();
        }

        private bool IsUnderResultFilterRoot(string fullPath)
        {
            if (_resultFilterRoot == null)
                return true;

            var normalized = fullPath.TrimEnd('\\', '/');
            return string.Equals(normalized, _resultFilterRoot, StringComparison.OrdinalIgnoreCase) ||
                   normalized.StartsWith(_resultFilterRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeFilterRoot(string rootPath)
        {
            if (string.IsNullOrWhiteSpace(rootPath))
                return null;

            try
            {
                var full = Path.GetFullPath(rootPath);
                var root = Path.GetPathRoot(full);
                return string.Equals(full, root, StringComparison.OrdinalIgnoreCase)
                    ? full.TrimEnd('\\', '/')
                    : full.TrimEnd('\\', '/');
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void ClearResultFilter_Click(object sender, RoutedEventArgs e)
        {
            ClearSearchResultFilter();
        }

        private void Activate()
        {
            var handler = Activated;
            if (handler != null)
                handler(this, EventArgs.Empty);
        }

        public void ToggleTreeView()
        {
            SetTreeViewVisible(!_treeViewVisible);
        }

        public void SetTreeViewVisible(bool visible)
        {
            if (_treeViewVisible == visible)
                return;

            _treeViewVisible = visible;
            TreePanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            TreeSplitter.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            TreeColumn.Width = visible ? VisibleTreeColumnWidth : new GridLength(0);
            TreeSplitterColumn.Width = visible ? VisibleTreeSplitterWidth : new GridLength(0);

            if (visible)
            {
                _treeRootPath = FileSystemPath;
                RebuildFolderTree();
                SetFolderPinned(true);
            }
            else
            {
                SetFolderPinned(false);
                _treeRootPath = null;
                FolderTree.Items.Clear();
                TreeRootPathText.Text = string.Empty;
            }

            UpdatePathBoxText();
        }

        /// <summary>
        /// 저장된 트리뷰 상태로 다시 연다(세션 복원). 루트 폴더가 없어졌으면 현재 폴더를 루트로 연다.
        /// </summary>
        public void RestoreTreeView(string rootPath, bool pinned)
        {
            SetTreeViewVisible(true);
            if (!string.IsNullOrWhiteSpace(rootPath) && Directory.Exists(rootPath)
                && !string.Equals(NormalizeDirectoryPath(rootPath), NormalizeDirectoryPath(_treeRootPath), StringComparison.OrdinalIgnoreCase))
            {
                _treeRootPath = rootPath;
                RebuildFolderTree();
            }
            SetFolderPinned(pinned);
            UpdatePathBoxText();
        }

        private void SyncTreeAfterNavigation(string fullPath)
        {
            if (!_treeViewVisible)
                return;

            if (_treeNavigationInProgress || IsFolderPinned)
            {
                SelectTreePath(fullPath);
                return;
            }

            _treeRootPath = fullPath;
            RebuildFolderTree();
        }

        private void PinFolder_Changed(object sender, RoutedEventArgs e)
        {
            if (_updatingPinButton)
                return;

            SetFolderPinned(PinFolderButton.IsChecked == true);
        }

        private void SetFolderPinned(bool pinned)
        {
            if (pinned && string.IsNullOrWhiteSpace(_treeRootPath))
                pinned = false;

            _pinnedPath = pinned ? NormalizeDirectoryPath(_treeRootPath) : null;

            _updatingPinButton = true;
            try
            {
                PinFolderButton.IsChecked = pinned;
            }
            finally
            {
                _updatingPinButton = false;
            }

            UpdateTreeRootPathText();
        }

        private void UpdateTreeRootPathText()
        {
            var rootPath = _treeRootPath ?? string.Empty;
            TreeRootPathText.Text = IsFolderPinned ? "📌 " + rootPath : rootPath;
        }

        /// <summary>
        /// 고정된 폴더 자신, 그 하위 항목, 또는 고정 폴더를 포함하는 상위 경로인지 판정.
        /// 이런 경로의 삭제·이름변경·이동은 고정된 폴더 구조를 바꾸므로 차단 대상.
        /// </summary>
        public bool IsPinLockedPath(string path)
        {
            if (!IsFolderPinned || string.IsNullOrWhiteSpace(path))
                return false;

            string normalized;
            try
            {
                normalized = NormalizeDirectoryPath(path);
            }
            catch
            {
                return false;
            }

            return string.Equals(normalized, _pinnedPath, StringComparison.OrdinalIgnoreCase) ||
                   IsPathUnder(normalized, _pinnedPath) ||
                   IsPathUnder(_pinnedPath, normalized);
        }

        /// <summary>
        /// 고정된 폴더 자신이거나 그 하위 폴더인지 판정.
        /// 이런 폴더에 항목을 추가(생성·복사·이동·붙여넣기)하는 작업은 차단 대상.
        /// </summary>
        public bool IsPinLockedDestination(string directory)
        {
            if (!IsFolderPinned || string.IsNullOrWhiteSpace(directory))
                return false;

            string normalized;
            try
            {
                normalized = NormalizeDirectoryPath(directory);
            }
            catch
            {
                return false;
            }

            return string.Equals(normalized, _pinnedPath, StringComparison.OrdinalIgnoreCase) ||
                   IsPathUnder(normalized, _pinnedPath);
        }

        private static bool IsPathUnder(string path, string root)
        {
            return path.StartsWith(
                root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
        }

        private void UpdatePathBoxText()
        {
            PathBox.Text = !IsInArchive && _treeViewVisible && !string.IsNullOrWhiteSpace(_treeRootPath)
                ? _treeRootPath
                : CurrentPath ?? string.Empty;
            PathBox.CaretIndex = PathBox.Text.Length;
        }

        private void RebuildFolderTree()
        {
            FolderTree.Items.Clear();
            UpdateTreeRootPathText();

            if (string.IsNullOrWhiteSpace(_treeRootPath) || !Directory.Exists(_treeRootPath))
                return;

            var rootItem = CreateTreeItem(_treeRootPath);
            FolderTree.Items.Add(rootItem);
            rootItem.IsExpanded = true;
            SelectTreePath(CurrentPath);
        }

        private TreeViewItem CreateTreeItem(string path)
        {
            var item = new TreeViewItem
            {
                Header = GetTreeItemHeader(path),
                Tag = path
            };
            item.Expanded += TreeItem_Expanded;
            if (HasChildDirectories(path))
                item.Items.Add(new TreeViewItem { Header = string.Empty });
            return item;
        }

        private static object GetTreeItemHeader(string path)
        {
            var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var displayName = string.IsNullOrWhiteSpace(name) ? path : name;

            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(new TextBlock
            {
                Text = "📁",
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            panel.Children.Add(new TextBlock
            {
                Text = displayName,
                VerticalAlignment = VerticalAlignment.Center
            });
            return panel;
        }

        private static bool HasChildDirectories(string path)
        {
            try
            {
                return Directory.EnumerateDirectories(path).Any();
            }
            catch
            {
                return false;
            }
        }

        private void TreeItem_Expanded(object sender, RoutedEventArgs e)
        {
            var item = sender as TreeViewItem;
            if (item == null)
                return;

            e.Handled = true;
            var path = item.Tag as string;
            if (!string.IsNullOrWhiteSpace(path) && !Directory.Exists(path))
            {
                Dispatcher.BeginInvoke(new Action(() => RemoveMissingTreeItem(item)));
                return;
            }

            EnsureTreeChildrenLoaded(item);
        }

        private void EnsureTreeChildrenLoaded(TreeViewItem item)
        {
            if (item.Items.Count != 1 || item.Items[0] is TreeViewItem loadedChild && loadedChild.Tag != null)
                return;

            ReloadTreeChildren(item);
        }

        private void ReloadTreeChildren(TreeViewItem item)
        {
            item.Items.Clear();
            var path = item.Tag as string;
            if (string.IsNullOrWhiteSpace(path))
                return;

            try
            {
                foreach (var childPath in Directory.EnumerateDirectories(path).OrderBy(child => child, StringComparer.CurrentCultureIgnoreCase))
                    item.Items.Add(CreateTreeItem(childPath));
            }
            catch
            {
            }
        }

        private void SelectTreePath(string path)
        {
            if (!_treeViewVisible || string.IsNullOrWhiteSpace(path))
                return;

            foreach (var rootObject in FolderTree.Items)
            {
                var rootItem = rootObject as TreeViewItem;
                if (rootItem == null)
                    continue;

                if (TrySelectTreeItem(rootItem, path))
                    return;
            }
        }

        private bool TrySelectTreeItem(TreeViewItem item, string path)
        {
            var itemPath = item.Tag as string;
            if (string.Equals(itemPath, path, StringComparison.OrdinalIgnoreCase))
            {
                _updatingTreeSelection = true;
                try
                {
                    item.IsSelected = true;
                }
                finally
                {
                    _updatingTreeSelection = false;
                }
                item.BringIntoView();
                return true;
            }

            if (string.IsNullOrWhiteSpace(itemPath) ||
                !path.StartsWith(itemPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            EnsureTreeChildrenLoaded(item);
            item.IsExpanded = true;
            foreach (var childObject in item.Items)
            {
                var child = childObject as TreeViewItem;
                if (child != null && TrySelectTreeItem(child, path))
                    return true;
            }

            return false;
        }

        private void FileList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var item = SelectedItem;
            if (item == null)
                return;
            if (TryOpenArchiveItem(item))
                return;

            // 목록을 읽은 뒤 다른 곳에서 지워진 항목이면 열지 않고 목록(폴더면 트리도)에서 뺀다.
            if (item.IsDirectory ? !Directory.Exists(item.FullPath) : !File.Exists(item.FullPath))
            {
                RemoveMissingListItem(item);
                return;
            }

            if (item.IsDirectory)
            {
                NavigateTo(item.FullPath);
                return;
            }

            var handler = FileOpenRequested;
            if (handler != null)
            {
                handler(this, item.FullPath);
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(item.FullPath) { UseShellExecute = true });
            }
            catch (Exception exception)
            {
                MessageBox.Show(exception.Message, "파일을 열 수 없습니다", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void RemoveMissingListItem(FileSystemItem item)
        {
            _items.Remove(item);
            if (item.IsDirectory)
                RemoveMissingTreePath(item.FullPath);
            ApplyFilter();
            UpdateStatusText();
        }

        private void FileList_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.None &&
                (e.Key == Key.Home || e.Key == Key.End))
            {
                e.Handled = true;

                if (FileList.Items.Count == 0)
                    return;

                var index = e.Key == Key.Home ? 0 : FileList.Items.Count - 1;
                FileList.SelectedItems.Clear();
                FileList.SelectedIndex = index;
                FileList.ScrollIntoView(FileList.Items[index]);
            }
        }

        private void FileList_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                FileList_MouseDoubleClick(sender, null);
                e.Handled = true;
            }
            else if (e.Key == Key.Back)
            {
                NavigateUp();
                e.Handled = true;
            }
        }

        private void FileList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _dragStartPoint = e.GetPosition(FileList);
            var container = ElementTree.FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject);
            _dragPending = container != null;
            // Ctrl 클릭은 ListView(SelectionMode=Extended)의 토글 선택에 맡긴다.
            // 여기서 단일 선택으로 바꾸면 그 뒤의 토글이 방금 선택한 항목을 다시 풀어 Ctrl 다중 선택이 되지 않는다.
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
                return;
            if (container != null && !container.IsSelected)
            {
                FileList.SelectedItems.Clear();
                container.IsSelected = true;
            }
        }

        private void FileList_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (_safeMode || !_dragPending || e.LeftButton != MouseButtonState.Pressed)
                return;

            var currentPoint = e.GetPosition(FileList);
            if (Math.Abs(currentPoint.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(currentPoint.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;

            _dragPending = false;
            if (IsInArchive)
            {
                BeginArchiveDrag();
                return;
            }
            var paths = SelectedItems
                .Select(item => item.FullPath)
                .Where(path => File.Exists(path) || Directory.Exists(path))
                .ToArray();
            if (paths.Length == 0)
                return;

            var data = new DataObject(DataFormats.FileDrop, paths);
            var allowedEffects = DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link;
            var window = Window.GetWindow(this) as MainWindow;
            if (window != null && paths.Any(path => window.IsPathPinLocked(path)))
                allowedEffects &= ~DragDropEffects.Move;
            DragDrop.DoDragDrop(FileList, data, allowedEffects);
        }

        private void FileList_DragOver(object sender, DragEventArgs e)
        {
            if (TryHandleArchiveDragOver(e))
                return;
            if (_safeMode)
            {
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                return;
            }
            var paths = GetDroppedPaths(e.Data);
            var destination = GetDropDestination(e.OriginalSource as DependencyObject);
            if (paths.Length == 0 || string.IsNullOrWhiteSpace(destination) || !Directory.Exists(destination))
            {
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                return;
            }

            var effect = GetDropEffect(e, paths, destination);
            if (IsDropBlockedByPin(paths, destination, effect))
            {
                e.Effects = DragDropEffects.None;
                StatusText.Text = "고정된 폴더: 구조를 변경할 수 없습니다.";
                e.Handled = true;
                return;
            }

            e.Effects = effect;
            StatusText.Text = string.Format("{0}: {1}", GetDropEffectLabel(e.Effects), destination);
            e.Handled = true;
        }

        private void FileList_DragLeave(object sender, DragEventArgs e)
        {
            UpdateStatusText();
        }

        private void FileList_Drop(object sender, DragEventArgs e)
        {
            if (TryHandleArchiveDrop(e))
                return;
            if (_safeMode)
            {
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                return;
            }
            var paths = GetDroppedPaths(e.Data);
            var destination = GetDropDestination(e.OriginalSource as DependencyObject);
            var effect = GetDropEffect(e, paths, destination);
            e.Effects = effect;
            e.Handled = true;

            if (paths.Length == 0 || effect == DragDropEffects.None ||
                string.IsNullOrWhiteSpace(destination) || !Directory.Exists(destination))
            {
                UpdateStatusText();
                return;
            }

            if (IsDropBlockedByPin(paths, destination, effect))
            {
                e.Effects = DragDropEffects.None;
                UpdateStatusText();
                MainWindow.ShowPinLockedMessage();
                return;
            }

            if (effect == DragDropEffects.Copy)
            {
                var answer = MessageBox.Show(
                    string.Format(
                        "{0}개 항목을 다음 폴더로 복사하시겠습니까?\n\n{1}",
                        paths.Length,
                        destination),
                    "파일 복사 확인",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question,
                    MessageBoxResult.Yes);
                if (answer != MessageBoxResult.Yes)
                {
                    e.Effects = DragDropEffects.None;
                    UpdateStatusText();
                    return;
                }
            }

            // 메인 창 패널의 복사·이동은 백그라운드 대기열로(진행률·취소·실행 취소). 이동은 이쪽이 끝까지 하므로(셸의 "최적화 이동")
            // 끌어 온 쪽(탐색기 등)이 원본을 지우지 않도록 Move를 돌려주지 않는다 — 아직 복사 중인 원본을 지우면 안 된다.
            var mainWindow = Window.GetWindow(this) as MainWindow;
            if (mainWindow != null && effect != DragDropEffects.Link)
            {
                mainWindow.QueueFileTransfer(paths, destination, effect == DragDropEffects.Move);
                if (effect == DragDropEffects.Move)
                    e.Effects = DragDropEffects.None;
                UpdateStatusText();
                return;
            }

            var errors = new List<string>();
            foreach (var source in paths)
            {
                try
                {
                    if (effect == DragDropEffects.Link)
                        FileOperationService.CreateShortcut(source, destination);
                    else if (effect == DragDropEffects.Move)
                        FileOperationService.Move(source, destination);
                    else
                        FileOperationService.Copy(source, destination);
                }
                catch (Exception exception)
                {
                    errors.Add(Path.GetFileName(source) + ": " + exception.Message);
                }
            }

            RefreshItems();
            if (errors.Count > 0)
            {
                MessageBox.Show(
                    string.Join(Environment.NewLine, errors),
                    GetDropEffectLabel(effect) + " 오류",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private bool IsDropBlockedByPin(string[] paths, string destination, DragDropEffects effect)
        {
            if (effect == DragDropEffects.None)
                return false;

            var window = Window.GetWindow(this) as MainWindow;
            if (window == null)
                return false;

            if (window.IsDestinationPinLocked(destination))
                return true;

            return effect == DragDropEffects.Move && paths.Any(path => window.IsPathPinLocked(path));
        }

        private string GetDropDestination(DependencyObject originalSource)
        {
            var container = ElementTree.FindAncestor<ListViewItem>(originalSource);
            var item = container == null ? null : container.DataContext as FileSystemItem;
            return item != null && item.IsDirectory ? item.FullPath : CurrentPath;
        }

        private static string[] GetDroppedPaths(IDataObject data)
        {
            if (data == null || !data.GetDataPresent(DataFormats.FileDrop))
                return new string[0];

            var paths = data.GetData(DataFormats.FileDrop) as string[];
            return paths == null
                ? new string[0]
                : paths.Where(path => File.Exists(path) || Directory.Exists(path)).ToArray();
        }

        private static DragDropEffects GetDropEffect(DragEventArgs e, IEnumerable<string> paths, string destination)
        {
            if (string.IsNullOrWhiteSpace(destination))
                return DragDropEffects.None;

            var allowed = e.AllowedEffects;
            var modifiers = Keyboard.Modifiers;
            if ((modifiers & ModifierKeys.Alt) != 0 && (allowed & DragDropEffects.Link) != 0)
                return DragDropEffects.Link;
            if ((modifiers & ModifierKeys.Control) != 0 && (allowed & DragDropEffects.Copy) != 0)
                return DragDropEffects.Copy;
            if ((modifiers & ModifierKeys.Shift) != 0 && (allowed & DragDropEffects.Move) != 0)
                return paths.All(path => !IsSameDirectory(Path.GetDirectoryName(path), destination))
                    ? DragDropEffects.Move
                    : DragDropEffects.None;

            if (paths.All(path => IsSameDirectory(Path.GetDirectoryName(path), destination)))
                return DragDropEffects.None;

            if ((allowed & DragDropEffects.Copy) != 0)
                return DragDropEffects.Copy;
            if ((allowed & DragDropEffects.Move) != 0)
                return DragDropEffects.Move;
            if ((allowed & DragDropEffects.Link) != 0)
                return DragDropEffects.Link;
            return DragDropEffects.None;
        }

        private static bool IsSameDirectory(string first, string second)
        {
            if (string.IsNullOrWhiteSpace(first) || string.IsNullOrWhiteSpace(second))
                return false;

            return string.Equals(
                NormalizeDirectoryPath(first),
                NormalizeDirectoryPath(second),
                StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeDirectoryPath(string path)
        {
            var fullPath = Path.GetFullPath(path);
            var root = Path.GetPathRoot(fullPath);
            return string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase)
                ? root
                : fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static string GetDropEffectLabel(DragDropEffects effect)
        {
            if (effect == DragDropEffects.Link)
                return "바로가기 만들기";
            if (effect == DragDropEffects.Move)
                return "이동";
            if (effect == DragDropEffects.Copy)
                return "복사";
            return "드롭할 수 없음";
        }

        private async void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            SelectedItemsChanged?.Invoke(this, EventArgs.Empty);
            var requestId = ++_previewRequestId;
            ResetPreview();
            // 미리보기를 숨겼으면(폴더 비교 창 기본) 파일을 읽지 않는다.
            if (PreviewArea.Visibility != Visibility.Visible)
                return;

            var selected = SelectedItems;
            if (selected.Count == 0)
            {
                PreviewSummaryText.Text = string.Empty;
                return;
            }

            if (selected.Count > 1)
            {
                PreviewEmptyText.Text = string.Format("{0}개 항목이 선택되었습니다.", selected.Count);
                PreviewSummaryText.Text = string.Format("{0}개 선택", selected.Count);
                MetadataName.Text = string.Format("{0}개 항목", selected.Count);
                MetadataSize.Text = string.Format("{0:0.00} MB", selected.Where(entry => !entry.IsDirectory).Sum(entry => entry.Size) / 1024d / 1024d);
                return;
            }

            var item = selected[0];
            PreviewSummaryText.Text = item.IsDirectory
                ? item.Name
                : string.Format("{0}  /  {1:0.00} MB", item.Name, item.Size / 1024d / 1024d);
            if (item.IsArchiveEntry)
            {
                await ShowArchiveEntryPreviewAsync(item, requestId);
                return;
            }

            try
            {
                var metadata = await Task.Run(() => FilePreviewService.ReadMetadata(item.FullPath));
                if (requestId != _previewRequestId)
                    return;

                ApplyMetadata(metadata);

                if (item.IsDirectory)
                {
                    PreviewEmptyText.Text = "폴더는 내용 미리보기를 지원하지 않습니다.";
                    return;
                }

                if (FilePreviewService.IsImage(item.FullPath))
                {
                    ShowImagePreview(item.FullPath);
                    return;
                }
                if (ZipArchivePath.IsBrowsableArchive(item.FullPath))
                {
                    await ShowZipSummaryPreviewAsync(item.FullPath, requestId);
                    return;
                }

                var text = await Task.Run(() =>
                {
                    bool truncated;
                    return FilePreviewService.ReadTextPreview(item.FullPath, out truncated);
                });
                if (requestId != _previewRequestId)
                    return;

                PreviewEmptyText.Visibility = Visibility.Collapsed;
                TextPreview.Text = text;
                TextPreviewScroll.Visibility = Visibility.Visible;
            }
            catch (UnauthorizedAccessException)
            {
                ShowPreviewMessage("이 파일을 읽을 권한이 없습니다.");
            }
            catch (IOException exception)
            {
                ShowPreviewMessage("파일을 읽을 수 없습니다.\n" + exception.Message);
            }
            catch (Exception exception)
            {
                ShowPreviewMessage("미리보기를 표시할 수 없습니다.\n" + exception.Message);
            }
        }

        private void ShowImagePreview(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.DecodePixelWidth = 1600;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();

                ImagePreview.Source = bitmap;
            }

            PreviewEmptyText.Visibility = Visibility.Collapsed;
            ImagePreviewContainer.Visibility = Visibility.Visible;
        }

        private void ApplyMetadata(FileMetadata metadata)
        {
            MetadataPath.Text = metadata.FullPath;
            MetadataName.Text = metadata.Name;
            MetadataType.Text = metadata.Type;
            MetadataSize.Text = metadata.SizeText;
            MetadataCreated.Text = metadata.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss");
            MetadataModified.Text = metadata.ModifiedAt.ToString("yyyy-MM-dd HH:mm:ss");
            MetadataPermissions.Text = metadata.Permissions;
            MetadataAttributes.Text = metadata.Attributes;

            var hasLinkTarget = !string.IsNullOrEmpty(metadata.LinkTarget);
            MetadataLinkTarget.Text = metadata.LinkTarget ?? string.Empty;
            MetadataLinkTargetLabel.Visibility = hasLinkTarget ? Visibility.Visible : Visibility.Collapsed;
            MetadataLinkTarget.Visibility = hasLinkTarget ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ResetPreview()
        {
            PreviewEmptyText.Text = "파일을 선택하면 내용을 미리 볼 수 있습니다.";
            PreviewEmptyText.Visibility = Visibility.Visible;
            TextPreviewScroll.Visibility = Visibility.Collapsed;
            TextPreview.Text = string.Empty;
            ImagePreviewContainer.Visibility = Visibility.Collapsed;
            ImagePreview.Source = null;
            MetadataPath.Text = string.Empty;
            MetadataName.Text = string.Empty;
            MetadataType.Text = string.Empty;
            MetadataSize.Text = string.Empty;
            MetadataCreated.Text = string.Empty;
            MetadataModified.Text = string.Empty;
            MetadataPermissions.Text = string.Empty;
            MetadataAttributes.Text = string.Empty;
            MetadataLinkTarget.Text = string.Empty;
            MetadataLinkTargetLabel.Visibility = Visibility.Collapsed;
            MetadataLinkTarget.Visibility = Visibility.Collapsed;
        }

        private void ShowPreviewMessage(string message)
        {
            PreviewEmptyText.Text = message;
            PreviewEmptyText.Visibility = Visibility.Visible;
            TextPreviewScroll.Visibility = Visibility.Collapsed;
            ImagePreviewContainer.Visibility = Visibility.Collapsed;
        }

        private void FileList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            Activate();

            var container = ElementTree.FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject);
            if (container == null)
            {
                FileList.SelectedItems.Clear();
                return;
            }

            if (!container.IsSelected)
            {
                FileList.SelectedItems.Clear();
                container.IsSelected = true;
            }

            container.Focus();
        }

        private void FileList_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_safeMode)
            {
                ContextMenuRequested?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
                return;
            }
            if (IsInArchive)
            {
                ShowArchiveContextMenu();
                e.Handled = true;
                return;
            }
            var selectedPaths = SelectedItems.Select(item => item.FullPath).ToList();

            if (selectedPaths.Count == 0)
            {
                if (string.IsNullOrWhiteSpace(CurrentPath))
                    return;
                selectedPaths.Add(CurrentPath);
            }

            var window = Window.GetWindow(this);
            if (window == null)
                return;

            var matchingEntries = OpenWithService.GetMatchingEntries(selectedPaths);
            var customItems = matchingEntries
                .Select(entry =>
                {
                    var captured = entry;
                    var capturedPaths = selectedPaths.ToList();
                    return new ShellContextMenuService.CustomMenuItem
                    {
                        Label = "Open with " + entry.Name,
                        Invoke = () => OpenWithService.Launch(captured, capturedPaths)
                    };
                })
                .ToList();

            var pair = GetSelectedFilePair();
            if (pair != null)
            {
                customItems.Insert(0, new ShellContextMenuService.CustomMenuItem
                {
                    Label = "선택한 두 파일 비교",
                    Invoke = () => CompareFilesRequested?.Invoke(this, pair)
                });
            }

            var folderPair = GetSelectedFolderPair();
            if (folderPair != null)
            {
                customItems.Insert(0, new ShellContextMenuService.CustomMenuItem
                {
                    Label = "선택한 두 폴더 비교",
                    Invoke = () => CompareFoldersRequested?.Invoke(this, folderPair)
                });
            }
            AddArchiveShellMenuItems(customItems);

            var viewerMenu = BuildViewerSettingsShellMenu(selectedPaths);
            if (viewerMenu.HasValue)
                customItems.Add(viewerMenu.Value);

            var pathCopyMenu = BuildPathCopyShellMenu(GetPathCopyTargets());
            if (pathCopyMenu.HasValue)
                customItems.Add(pathCopyMenu.Value);

            var lockInspectionMenu = BuildLockInspectionShellMenu(selectedPaths);
            if (lockInspectionMenu.HasValue)
                customItems.Add(lockInspectionMenu.Value);

            var screenPoint = PointToScreen(e.GetPosition(this));
            try
            {
                ShellContextMenuService.Show(
                    new WindowInteropHelper(window).Handle,
                    selectedPaths,
                    (int)screenPoint.X,
                    (int)screenPoint.Y,
                    customItems.Count > 0 ? customItems : null);
            }
            catch (Exception exception)
            {
                MessageBox.Show(exception.Message, "컨텍스트 메뉴를 열 수 없습니다", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                RefreshItems();
            }

            e.Handled = true;
        }

        private ShellContextMenuService.CustomMenuItem? BuildLockInspectionShellMenu(IReadOnlyList<string> paths)
        {
            if (IsInArchive || paths == null || paths.Count == 0)
                return null;

            var target = paths.FirstOrDefault(File.Exists) ?? paths.FirstOrDefault(Directory.Exists) ?? paths.FirstOrDefault();
            if (string.IsNullOrWhiteSpace(target))
                return null;

            return new ShellContextMenuService.CustomMenuItem
            {
                Label = "사용 중인 프로세스 확인…",
                Invoke = () => InspectLockingProcessesRequested?.Invoke(this, target)
            };
        }

        public void NavigateUp()
        {
            if (IsInArchive)
            {
                NavigateUpFromArchive();
                return;
            }
            var parent = Directory.GetParent(CurrentPath);
            if (parent != null)
                NavigateTo(parent.FullName);
        }

        public void NavigateBack()
        {
            if (_backHistory.Count == 0)
                return;
            _forwardHistory.Push(CurrentPath);
            TrimHistory(_forwardHistory);
            NavigateTo(_backHistory.Pop(), false);
        }

        public void NavigateForward()
        {
            if (_forwardHistory.Count == 0)
                return;
            PushHistory(_backHistory, CurrentPath);
            NavigateTo(_forwardHistory.Pop(), false);
        }

        public void SelectAndScrollTo(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return;

            var folder = Path.GetDirectoryName(filePath);
            var fileName = Path.GetFileName(filePath);

            if (!string.IsNullOrWhiteSpace(folder) &&
                !string.Equals(CurrentPath, folder, StringComparison.OrdinalIgnoreCase))
            {
                NavigateTo(folder);
            }

            Dispatcher.BeginInvoke(new Action(() =>
            {
                var item = _items.FirstOrDefault(i =>
                    string.Equals(i.Name, fileName, StringComparison.OrdinalIgnoreCase));
                if (item == null)
                    return;

                FileList.SelectedItem = item;
                FileList.ScrollIntoView(item);
                FileList.Focus();
            }), DispatcherPriority.Background);
        }

        public void FocusFileList()
        {
            FileList.Focus();
        }

        private void FocusFirstVisibleFileItem()
        {
            var view = CollectionViewSource.GetDefaultView(FileList.ItemsSource);
            var firstVisibleItem = view.Cast<object>().OfType<FileSystemItem>().FirstOrDefault();
            if (firstVisibleItem == null)
            {
                FileList.Focus();
                return;
            }

            FileList.SelectedItem = firstVisibleItem;
            FileList.ScrollIntoView(firstVisibleItem);
            Dispatcher.BeginInvoke(new Action(() =>
            {
                FileList.UpdateLayout();
                var container = FileList.ItemContainerGenerator.ContainerFromItem(firstVisibleItem) as ListViewItem;
                if (container != null)
                {
                    container.Focus();
                    return;
                }

                FileList.Focus();
            }), DispatcherPriority.Input);
        }

        private void Copy_CanExecute(object sender, CanExecuteRoutedEventArgs e)
        {
            e.CanExecute = SelectedItems.Count > 0 || GetFolderTreeCopyPath() != null;
            e.Handled = true;
        }

        private string GetFolderTreeCopyPath()
        {
            if (SelectedItems.Count > 0 || !FolderTree.IsKeyboardFocusWithin)
                return null;

            var item = FolderTree.SelectedItem as TreeViewItem;
            var path = item == null ? null : item.Tag as string;
            return string.IsNullOrWhiteSpace(path) ? null : path;
        }

        public void CopySelectedToClipboard()
        {
            var treePath = GetFolderTreeCopyPath();
            if (treePath != null)
            {
                CopyFolderTreeSelectionToClipboard(treePath);
                return;
            }
            if (IsInArchive)
            {
                CopyArchiveSelectionToClipboard();
                return;
            }

            var paths = SelectedItems
                .Select(item => item.FullPath)
                .Where(path => File.Exists(path) || Directory.Exists(path))
                .ToList();
            if (paths.Count == 0)
                return;

            var pathsCollection = new System.Collections.Specialized.StringCollection();
            foreach (var path in paths)
                pathsCollection.Add(path);

            // 파일 이름은 텍스트로, 실제 경로는 FileDrop 포맷으로 함께 담아 텍스트 붙여넣기와 실제 파일 복사를 모두 지원.
            var dataObject = new DataObject();
            dataObject.SetFileDropList(pathsCollection);
            dataObject.SetText(BuildNameListText(paths), TextDataFormat.UnicodeText);
            if (!ClipboardService.TrySetDataObject(dataObject))
                return;

            var window = Window.GetWindow(this) as Folderss.MainWindow;
            if (window != null)
                window.ClearCutStateFromClipboard();
        }

        private static string BuildNameListText(IEnumerable<string> paths)
        {
            return string.Join(Environment.NewLine, paths.Select(Path.GetFileName));
        }

        private void CopyFolderTreeSelectionToClipboard(string path)
        {
            if (!Directory.Exists(path))
                return;

            var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(name))
                name = path;

            var pathsCollection = new System.Collections.Specialized.StringCollection { path };

            // 폴더 이름은 텍스트로, 실제 경로는 FileDrop 포맷으로 함께 담아 텍스트 붙여넣기와 실제 파일 복사를 모두 지원.
            var dataObject = new DataObject();
            dataObject.SetFileDropList(pathsCollection);
            dataObject.SetText(name, TextDataFormat.UnicodeText);
            if (!ClipboardService.TrySetDataObject(dataObject))
                return;

            var window = Window.GetWindow(this) as Folderss.MainWindow;
            if (window != null)
                window.ClearCutStateFromClipboard();
        }

        private void Copy_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            CopySelectedToClipboard();
            e.Handled = true;
        }

        private void Cut_CanExecute(object sender, CanExecuteRoutedEventArgs e)
        {
            // 잘라낸 것을 다른 곳(탐색기 등)에 붙여넣으면 이력 밖에서 이동되므로 안전 모드에서는 막는다.
            e.CanExecute = !_safeMode && SelectedItems.Count > 0;
            e.Handled = true;
        }

        public void CutSelectedToClipboard()
        {
            if (IsInArchive)
            {
                Folderss.MainWindow.ShowArchiveReadOnlyMessage("잘라낼 수 없습니다");
                return;
            }
            var selected = SelectedItems
                .Where(item => File.Exists(item.FullPath) || Directory.Exists(item.FullPath))
                .ToList();
            if (selected.Count == 0)
                return;

            var pathsCollection = new System.Collections.Specialized.StringCollection();
            foreach (var item in selected)
                pathsCollection.Add(item.FullPath);

            var dataObject = new DataObject();
            dataObject.SetFileDropList(pathsCollection);
            dataObject.SetText(BuildNameListText(selected.Select(item => item.FullPath)), TextDataFormat.UnicodeText);
            if (!ClipboardService.TrySetDataObject(dataObject))
                return;

            var window = Window.GetWindow(this) as Folderss.MainWindow;
            if (window != null)
                window.SetCutStateFromClipboard(selected.Select(item => item.FullPath));
        }

        private void Cut_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            CutSelectedToClipboard();
            e.Handled = true;
        }

        private void Paste_CanExecute(object sender, CanExecuteRoutedEventArgs e)
        {
            e.CanExecute = ClipboardService.ContainsFileDropList();
            e.Handled = true;
        }

        private void Paste_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            if (_safeMode)
            {
                PasteRequested?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
                return;
            }
            var window = Window.GetWindow(this) as MainWindow;
            if (window != null && window.TryPasteFromClipboardInto(this))
                e.Handled = true;
        }

        private void Back_Click(object sender, RoutedEventArgs e)
        {
            if (_backHistory.Count == 0)
                return;

            _forwardHistory.Push(CurrentPath);
            TrimHistory(_forwardHistory);
            NavigateTo(_backHistory.Pop(), false);
        }

        private void Forward_Click(object sender, RoutedEventArgs e)
        {
            if (_forwardHistory.Count == 0)
                return;

            PushHistory(_backHistory, CurrentPath);
            NavigateTo(_forwardHistory.Pop(), false);
        }

        private void Up_Click(object sender, RoutedEventArgs e)
        {
            NavigateUp();
        }

        private void PathBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (!ClipboardService.TryGetFileDropList(out var files))
                {
                    e.Handled = true;
                    return;
                }

                if (files != null)
                {
                    if (files.Count > 0)
                    {
                        var path = files[0];
                        if (File.Exists(path))
                            path = Path.GetDirectoryName(path);
                        PathBox.Text = path;
                        PathBox.CaretIndex = PathBox.Text.Length;
                        e.Handled = true;
                    }
                }
                else
                {
                    if (!ClipboardService.TryGetText(out var text))
                    {
                        e.Handled = true;
                        return;
                    }
                    if (text == null)
                        return;

                    text = text.Trim();
                    PathBox.SelectedText = text;
                    PathBox.CaretIndex = PathBox.SelectionStart + text.Length;
                    PathBox.SelectionLength = 0;
                    e.Handled = true;
                }
            }
        }

        private void PathBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                NavigateTo(PathBox.Text);
                FileList.Focus();
            }
        }

        private void FolderBrowser_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            if (string.IsNullOrEmpty(e.Text))
                return;

            if (PathBox.IsKeyboardFocusWithin || SearchBox.IsKeyboardFocusWithin)
                return;

            if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0)
                return;

            if (!e.Text.Any(ch => !char.IsControl(ch)))
                return;

            SearchBox.Focus();
            SearchBox.CaretIndex = SearchBox.Text.Length;
            SearchBox.AppendText(e.Text);
            SearchBox.CaretIndex = SearchBox.Text.Length;
            e.Handled = true;
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (SearchHintText != null)
                SearchHintText.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (ClearSearchButton != null)
                ClearSearchButton.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Collapsed : Visibility.Visible;

            if (FileList != null && FileList.ItemsSource != null)
                ApplyFilter();
        }

        private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Down)
                return;

            FocusFirstVisibleFileItem();
            e.Handled = true;
        }

        private void ClearSearch_Click(object sender, RoutedEventArgs e)
        {
            SearchBox.Clear();
            SearchBox.Focus();
        }

        private void DriveComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingDriveCombo)
                return;
            var selected = DriveComboBox.SelectedItem as string;
            if (selected != null)
                NavigateTo(selected);
        }

        private void SyncDriveComboBox()
        {
            if (string.IsNullOrWhiteSpace(CurrentPath))
                return;
            var root = Path.GetPathRoot(CurrentPath);
            _updatingDriveCombo = true;
            DriveComboBox.SelectedItem = root;
            _updatingDriveCombo = false;
        }

        private void ToggleHidden_Changed(object sender, RoutedEventArgs e)
        {
            _showHidden = ShowHiddenButton.IsChecked == true;
            RefreshItems();
        }

        private void ToggleIgnoreRules_Changed(object sender, RoutedEventArgs e)
        {
            _applyIgnoreRules = IgnoreRulesButton.IsChecked == true;
            if (!_applyIgnoreRules)
                UpdateIgnoreRulesToolTip(null);
            RefreshItems();
        }

        private void ColumnHeader_Click(object sender, RoutedEventArgs e)
        {
            var header = e.OriginalSource as GridViewColumnHeader;
            if (header == null || header.Role == GridViewColumnHeaderRole.Padding || header.Tag == null)
                return;

            var property = header.Tag.ToString();
            if (_sortProperty == property)
                _sortAscending = !_sortAscending;
            else
            {
                _sortProperty = property;
                _sortAscending = true;
            }

            var view = CollectionViewSource.GetDefaultView(FileList.ItemsSource);
            view.SortDescriptions.Clear();
            view.SortDescriptions.Add(new SortDescription("IsDirectory", ListSortDirection.Descending));
            view.SortDescriptions.Add(new SortDescription(_sortProperty,
                _sortAscending ? ListSortDirection.Ascending : ListSortDirection.Descending));
            view.Refresh();
            UpdateSortHeaders();
        }

        private void UpdateSortHeaders()
        {
            var gridView = FileList.View as GridView;
            if (gridView == null) return;

            foreach (var column in gridView.Columns)
            {
                var colHeader = column.Header as GridViewColumnHeader;
                if (colHeader == null || colHeader.Tag == null) continue;

                var tag = colHeader.Tag.ToString();
                var label = GetBaseHeaderLabel(tag);
                colHeader.Content = tag == _sortProperty
                    ? label + (_sortAscending ? " ↑" : " ↓")
                    : label;
            }
        }

        private static string GetBaseHeaderLabel(string property)
        {
            switch (property)
            {
                case "Name": return "이름";
                case "ModifiedAt": return "수정한 날짜";
                case "Kind": return "유형";
                case "Size": return "크기";
                case "CompareText": return "비교";
                default: return property;
            }
        }

        private void Pane_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            Activate();
        }

        private void Pane_MouseDown(object sender, MouseButtonEventArgs e)
        {
            Activate();
        }

        private void FolderTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (_updatingTreeSelection)
                return;

            var selectedItem = e.NewValue as TreeViewItem;
            var selectedPath = selectedItem == null ? null : selectedItem.Tag as string;
            if (string.IsNullOrWhiteSpace(selectedPath) ||
                string.Equals(CurrentPath, selectedPath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // 다른 곳에서 지워진 폴더면 경고 대신 트리에서 뺀다. 선택 변경 처리 중에 항목을 떼면 TreeView가 꼬이므로 다음 틱에 처리한다.
            if (!Directory.Exists(selectedPath) && !File.Exists(selectedPath))
            {
                Dispatcher.BeginInvoke(new Action(() => RemoveMissingTreeItem(selectedItem)));
                return;
            }

            _treeNavigationInProgress = true;
            try
            {
                NavigateTo(selectedPath);
            }
            finally
            {
                _treeNavigationInProgress = false;
                UpdatePathBoxText();
            }
        }

        private void FolderTree_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            Activate();
            // 셸 메뉴는 이력에 남지 않는 작업(삭제·이름 바꾸기 등)을 할 수 있어 안전 모드에서는 띄우지 않는다.
            if (_safeMode)
                return;

            var container = ElementTree.FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
            var path = container == null ? _treeRootPath : container.Tag as string;
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
                return;

            var window = Window.GetWindow(this);
            if (window == null)
                return;

            var selectedPaths = new List<string> { path };
            var matchingEntries = OpenWithService.GetMatchingEntries(selectedPaths);
            var customItems = matchingEntries
                .Select(entry =>
                {
                    var captured = entry;
                    var capturedPaths = selectedPaths.ToList();
                    return new ShellContextMenuService.CustomMenuItem
                    {
                        Label = "Open with " + entry.Name,
                        Invoke = () => OpenWithService.Launch(captured, capturedPaths)
                    };
                })
                .ToList();

            var pathCopyMenu = BuildPathCopyShellMenu(selectedPaths);
            if (pathCopyMenu.HasValue)
                customItems.Add(pathCopyMenu.Value);

            var lockInspectionMenu = BuildLockInspectionShellMenu(selectedPaths);
            if (lockInspectionMenu.HasValue)
                customItems.Add(lockInspectionMenu.Value);

            var screenPoint = PointToScreen(e.GetPosition(this));
            try
            {
                ShellContextMenuService.Show(
                    new WindowInteropHelper(window).Handle,
                    selectedPaths,
                    (int)screenPoint.X,
                    (int)screenPoint.Y,
                    customItems.Count > 0 ? customItems : null);
            }
            catch (Exception exception)
            {
                MessageBox.Show(exception.Message, "컨텍스트 메뉴를 열 수 없습니다", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                RefreshItems();
                RefreshTreeAfterShellAction(container);
            }

            e.Handled = true;
        }

        /// <summary>
        /// 존재하지 않는 폴더 항목을 트리에서 뺀다. 상위 폴더도 함께 사라졌으면 남아 있는 가장 가까운 상위까지 올라가 뺀다.
        /// 루트까지 없으면 트리를 다시 만든다(루트가 없으면 빈 트리).
        /// </summary>
        private void RemoveMissingTreeItem(TreeViewItem item)
        {
            var target = item;
            while (target != null)
            {
                var parent = ItemsControl.ItemsControlFromItemContainer(target);
                if (parent == null)
                    return; // 이미 트리에서 떨어진 항목
                if (!(parent is TreeViewItem parentItem))
                {
                    RebuildFolderTree();
                    return;
                }

                var parentPath = parentItem.Tag as string;
                if (!string.IsNullOrWhiteSpace(parentPath) && Directory.Exists(parentPath))
                {
                    parentItem.Items.Remove(target);
                    _updatingTreeSelection = true;
                    try
                    {
                        parentItem.IsSelected = true;
                    }
                    finally
                    {
                        _updatingTreeSelection = false;
                    }
                    SelectTreePath(CurrentPath);
                    return;
                }

                target = parentItem;
            }
        }

        /// <summary>
        /// 트리에 포커스가 있을 때 트리에서 고른 폴더(Delete 키 대상). 트리가 안 보이거나 포커스가 없으면 null.
        /// </summary>
        public string GetFolderTreeSelectedPath()
        {
            if (!_treeViewVisible || !FolderTree.IsKeyboardFocusWithin)
                return null;
            var item = FolderTree.SelectedItem as TreeViewItem;
            var path = item == null ? null : item.Tag as string;
            return string.IsNullOrWhiteSpace(path) ? null : path;
        }

        public bool IsTreeRootPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(_treeRootPath))
                return false;
            return string.Equals(
                Path.TrimEndingDirectorySeparator(path),
                Path.TrimEndingDirectorySeparator(_treeRootPath),
                StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>파일 작업(삭제·이동 등)이 끝난 뒤 이미 읽어 둔 트리 항목 중 없어진 폴더를 뺀다.</summary>
        public void PruneMissingTreeItems()
        {
            if (!_treeViewVisible || FolderTree.Items.Count == 0)
                return;
            if (!string.IsNullOrWhiteSpace(_treeRootPath) && !Directory.Exists(_treeRootPath))
            {
                RebuildFolderTree();
                return;
            }

            var removed = false;
            foreach (var rootObject in FolderTree.Items)
            {
                if (rootObject is TreeViewItem rootItem)
                    removed |= PruneMissingChildren(rootItem);
            }
            if (removed)
                SelectTreePath(CurrentPath);
        }

        private static bool PruneMissingChildren(TreeViewItem owner)
        {
            var removed = false;
            foreach (var child in owner.Items.OfType<TreeViewItem>().ToList())
            {
                var path = child.Tag as string;
                if (string.IsNullOrWhiteSpace(path))
                    continue; // 아직 읽지 않은 자리표시 항목
                if (!Directory.Exists(path))
                {
                    owner.Items.Remove(child);
                    removed = true;
                    continue;
                }
                removed |= PruneMissingChildren(child);
            }
            return removed;
        }

        private static string FindExistingAncestor(string path)
        {
            try
            {
                var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));
                while (!string.IsNullOrEmpty(parent))
                {
                    if (Directory.Exists(parent))
                        return parent;
                    parent = Path.GetDirectoryName(parent);
                }
            }
            catch (ArgumentException)
            {
            }
            return null;
        }

        private void RemoveMissingTreePath(string path)
        {
            if (!_treeViewVisible || string.IsNullOrWhiteSpace(path))
                return;

            var item = FindLoadedTreeItem(FolderTree, path);
            if (item != null)
                RemoveMissingTreeItem(item);
        }

        private static TreeViewItem FindLoadedTreeItem(ItemsControl owner, string path)
        {
            foreach (var childObject in owner.Items)
            {
                var child = childObject as TreeViewItem;
                var childPath = child == null ? null : child.Tag as string;
                if (string.IsNullOrWhiteSpace(childPath))
                    continue;
                if (string.Equals(childPath, path, StringComparison.OrdinalIgnoreCase))
                    return child;
                if (path.StartsWith(childPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return FindLoadedTreeItem(child, path);
            }
            return null;
        }

        private void RefreshTreeAfterShellAction(TreeViewItem item)
        {
            // 우클릭(셸 메뉴) 후 새로고침해도 펼침 상태가 접히지 않도록 보존
            var expandedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CollectExpandedPaths(FolderTree, expandedPaths);

            var parent = item == null ? null : ItemsControl.ItemsControlFromItemContainer(item) as TreeViewItem;
            if (parent == null)
            {
                RebuildFolderTree();
                RestoreExpandedPaths(FolderTree, expandedPaths);
                return;
            }

            ReloadTreeChildren(parent);
            RestoreExpandedPaths(parent, expandedPaths);
            SelectTreePath(CurrentPath);
        }

        private static void CollectExpandedPaths(ItemsControl owner, HashSet<string> expandedPaths)
        {
            foreach (var childObject in owner.Items)
            {
                var child = childObject as TreeViewItem;
                var path = child == null ? null : child.Tag as string;
                if (path == null || !child.IsExpanded)
                    continue;

                expandedPaths.Add(path);
                CollectExpandedPaths(child, expandedPaths);
            }
        }

        private void RestoreExpandedPaths(ItemsControl owner, HashSet<string> expandedPaths)
        {
            foreach (var childObject in owner.Items.Cast<object>().ToList())
            {
                var child = childObject as TreeViewItem;
                var path = child == null ? null : child.Tag as string;
                if (path == null || !expandedPaths.Contains(path))
                    continue;

                EnsureTreeChildrenLoaded(child);
                child.IsExpanded = true;
                RestoreExpandedPaths(child, expandedPaths);
            }
        }

        private void CloseTreeView_Click(object sender, RoutedEventArgs e)
        {
            SetTreeViewVisible(false);
        }

        private void RefreshTreeView_Click(object sender, RoutedEventArgs e)
        {
            var selected = FolderTree.SelectedItem as TreeViewItem;
            var selectedPath = selected == null ? null : selected.Tag as string;
            if (string.IsNullOrWhiteSpace(selectedPath) || !Directory.Exists(selectedPath))
            {
                RebuildFolderTree();
                return;
            }

            ReloadTreeChildren(selected);
        }

        private static void PushHistory(Stack<string> history, string path)
        {
            history.Push(path);
            TrimHistory(history);
        }

        private static void TrimHistory(Stack<string> history)
        {
            if (history.Count <= HistoryLimit)
                return;

            var newestFirst = history.ToArray();
            history.Clear();
            for (var index = Math.Min(HistoryLimit, newestFirst.Length) - 1; index >= 0; index--)
                history.Push(newestFirst[index]);
        }

    }
}
