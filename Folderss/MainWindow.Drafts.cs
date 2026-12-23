using AvalonDock.Layout;
using Folderss.Controls;
using Folderss.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Xml.Linq;

namespace Folderss
{
    /// <summary>
    /// 새 파일(Ctrl+N): 저장하지 않은 문서로 열고, 저장할 때 파일을 만든다. 열려 있던 문서의 이력(⋯ > 열기 > 최근 조회 이력).
    /// 보관·이력 규칙은 <see cref="RecentDocuments"/>, 자동 보관은 TextViewer.Draft.cs(docs/items/new-file-drafts.md).
    /// </summary>
    public partial class MainWindow
    {
        private const int VisibleRecentDocuments = 15;

        /// <summary>시작 레이아웃을 복원하는 동안만: 다시 열 새 문서. 그 밖에는 null.</summary>
        private List<string> _draftsToRestore;

        private void NewFile_Click(object sender, RoutedEventArgs e)
        {
            // zip 안이면 zip이 있는 폴더를 저장 위치로 제안한다.
            if (TryDocumentStore("새 문서를 만들 수 없습니다", () => RecentDocuments.Shared.CreateDraft(ActivePane.FileSystemPath), out var path))
                OpenViewerTab(path);
        }

        private static string GetViewerDisplayName(string filePath)
        {
            return RecentDocuments.Shared.IsDraft(filePath) ? RecentDocuments.Shared.GetTitle(filePath) : Path.GetFileName(filePath);
        }

        // ── 저장·닫기 ─────────────────────────────────────────────────────

        private string PickDraftSavePath(ViewerHost host)
        {
            TryDocumentStore(null, () => RecentDocuments.Shared.Find(host.CurrentFilePath), out var draft);
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "새 문서 저장",
                FileName = (draft?.Title ?? "새 파일") + ".txt",
                Filter = "모든 파일 (*.*)|*.*",
                AddExtension = false,   // .gitignore·foo.xyz처럼 입력한 이름 그대로 만든다
                InitialDirectory = Directory.Exists(draft?.Folder) ? draft.Folder : ActivePane.FileSystemPath,
            };
            if (dialog.ShowDialog(this) != true)
                return null;

            if (IsDestinationPinLocked(Path.GetDirectoryName(dialog.FileName)))
            {
                ShowPinLockedMessage();
                return null;
            }

            // 같은 파일의 탭은 하나만 둔다(OpenViewerTab과 같은 규칙). 저장은 탭의 ContentId를 바꾸므로 여기서 직접 막는다.
            // 패널 최대화 중에는 나머지 탭이 _savedLayoutXml에 숨어 있어 그쪽도 본다.
            var target = NormalizeFilePath(dialog.FileName);
            var openIds = GetAllLayoutDocuments().Select(d => d.ContentId);
            if (_isPanelMaximized)
                openIds = openIds.Concat(XDocument.Parse(_savedLayoutXml).Descendants().Select(e => (string)e.Attribute("ContentId")));
            if (openIds.Any(id => string.Equals(
                NormalizeFilePath(GetViewerPathFromContentId(id)), target, StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show(this, "이 파일은 다른 탭에 열려 있습니다. 다른 이름으로 저장하거나 그 탭을 먼저 닫으세요.",
                    "새 문서 저장", MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }
            return dialog.FileName;
        }

        private void ViewerHost_DraftSaved(object sender, string draftPath)
        {
            var host = (ViewerHost)sender;
            var document = GetAllLayoutDocuments().FirstOrDefault(d => ReferenceEquals(d.Content, host));
            if (document != null)
            {
                var oldContentId = document.ContentId;
                document.ContentId = string.Format("viewer|{0}", Uri.EscapeDataString(host.CurrentFilePath));
                if (_isPanelMaximized)
                {
                    // 최대화를 풀 때 쓸 배치에도 새 경로를 반영한다. 안 하면 지워진 보관본을 가리켜 탭이 사라진다.
                    _savedLayoutXml = _savedLayoutXml.Replace(oldContentId, document.ContentId);
                    if (_maximizedContentId == oldContentId)
                        _maximizedContentId = document.ContentId;
                }
                SetDocumentTitle(document, Path.GetFileName(host.CurrentFilePath));
                ApplyPanelLockState(document);
            }
            RemoveDraft(draftPath);

            var folder = NormalizeDirectoryPath(Path.GetDirectoryName(host.CurrentFilePath));
            foreach (var pane in GetFolderBrowsers().Where(p =>
                string.Equals(NormalizeDirectoryPath(p.CurrentPath), folder, StringComparison.OrdinalIgnoreCase)))
                pane.RefreshItems();
        }

        private bool ConfirmDiscardDraft(ViewerHost host)
        {
            // 보관본을 읽지 못한 탭은 편집기가 비어 보이므로 파일 크기도 본다.
            var file = new FileInfo(host.CurrentFilePath);
            if (!host.IsModified && (!file.Exists || file.Length == 0))
                return true;
            return MessageBox.Show(this,
                string.Format("'{0}'은(는) 저장하지 않은 문서입니다.\n닫으면 보관된 내용도 지워져 되살릴 수 없습니다. 그래도 닫을까요?\n\n" +
                    "저장하려면 '아니요'를 누른 뒤 Ctrl+S를 누르세요.", GetViewerDisplayName(host.CurrentFilePath)),
                "저장하지 않은 문서", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        }

        private static void RemoveDraft(string path)
        {
            TryDocumentStore("보관본을 지우지 못했습니다", () => { RecentDocuments.Shared.RemoveDraft(path); return true; }, out _);
        }

        private void FlushDrafts()
        {
            foreach (var host in GetAllLayoutDocuments().Select(d => d.Content).OfType<ViewerHost>().Where(h => h.IsDraft))
                host.FlushDraft();
        }

        // ── 시작 복원·종료 기록 ───────────────────────────────────────────

        private void BeginDraftRestore()
        {
            TryDocumentStore("저장하지 않은 문서를 불러오지 못했습니다",
                () => RecentDocuments.Shared.BeginRestore(GeneralSettingsService.Current.RestoredDrafts), out _draftsToRestore);
            _draftsToRestore = _draftsToRestore ?? new List<string>();
        }

        private bool SkipDraftOnRestore(string filePath)
        {
            return _draftsToRestore != null && RecentDocuments.Shared.IsDraft(filePath) &&
                !_draftsToRestore.Contains(filePath, StringComparer.OrdinalIgnoreCase);
        }

        private void FinishDraftRestore()
        {
            var drafts = _draftsToRestore;
            _draftsToRestore = null;
            OpenMissingViewerTabs(drafts);
        }

        /// <summary>되돌린 배치에 없는 뷰어 탭(비정상 종료 뒤의 새 문서, 최대화 중에 열거나 저장한 파일)을 다시 연다.</summary>
        private void OpenMissingViewerTabs(List<string> paths)
        {
            var open = OpenViewerPaths();
            foreach (var path in paths.Where(p => !open.Contains(p) && File.Exists(p)))
                OpenViewerTab(path);
        }

        private HashSet<string> OpenViewerPaths()
        {
            return new HashSet<string>(GetAllLayoutDocuments()
                .Select(d => GetViewerPathFromContentId(d.ContentId))
                .Where(p => p != null), StringComparer.OrdinalIgnoreCase);
        }

        private void RecordOpenDocuments()
        {
            TryDocumentStore(null, () => { RecentDocuments.Shared.RecordOpen(OpenViewerPaths()); return true; }, out _);
        }

        // ── 최근 조회 이력 메뉴 ───────────────────────────────────────────

        private void RecentDocumentsMenu_SubmenuOpened(object sender, RoutedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, RecentDocumentsMenuItem))
                return;

            var open = OpenViewerPaths();
            TryDocumentStore(null, RecentDocuments.Shared.History, out var history);
            var entries = (history ?? new List<RecentDocument>()).Where(d => !open.Contains(d.Path)).ToList();

            RecentDocumentsMenuItem.Items.Clear();
            foreach (var entry in entries)
                RecentDocumentsMenuItem.Items.Add(CreateRecentDocumentItem(entry));
            if (entries.Count == 0)
                RecentDocumentsMenuItem.Items.Add(new MenuItem { Header = "(이력 없음)", IsEnabled = false });

            // 15개까지만 보이고 나머지는 ▲▼로 넘긴다. 항목 높이는 배치가 끝나야 알 수 있다.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var first = RecentDocumentsMenuItem.Items[0] as MenuItem;
                var scroll = ElementTree.FindAncestor<ScrollViewer>(first);
                if (scroll == null || first.ActualHeight <= 0)
                    return;
                scroll.Style = (Style)FindResource("MenuArrowScrollViewerStyle");
                scroll.MaxHeight = entries.Count > VisibleRecentDocuments
                    ? first.ActualHeight * VisibleRecentDocuments + 16   // ▼ 버튼 자리
                    : double.PositiveInfinity;
            }), DispatcherPriority.Loaded);
        }

        private MenuItem CreateRecentDocumentItem(RecentDocument entry)
        {
            var text = Path.GetFileName(entry.Path);
            if (entry.Draft)
            {
                var preview = RecentDocuments.ReadPreview(entry.Path, 30);
                text = "[저장 안 됨] " + entry.Title + (preview.Length > 0 ? " — " + preview : string.Empty);
            }
            var item = new MenuItem
            {
                Header = new TextBlock { Text = text },   // 문자열이면 이름의 '_'가 단축 글자로 사라진다
                ToolTip = (entry.Draft ? "저장하지 않은 문서" : entry.Path) + "\n" + entry.LastOpened.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
            };
            item.Click += (s, e) => OpenRecentDocument(entry);
            return item;
        }

        private void OpenRecentDocument(RecentDocument entry)
        {
            if (!File.Exists(entry.Path))
            {
                MessageBox.Show(this, "파일이 없습니다. 옮겼거나 지워졌을 수 있습니다.\n\n" + entry.Path,
                    "최근 조회 이력", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (entry.Draft)
            {
                if (!TryDocumentStore("문서를 열 수 없습니다", () => RecentDocuments.Shared.TryOpenDraft(entry.Path), out var acquired))
                    return;
                if (!acquired)
                {
                    MessageBox.Show(this, "다른 Folderss 창에서 열고 있는 문서입니다.", "최근 조회 이력", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
            }
            OpenViewerTab(entry.Path);
        }

        /// <summary>보관 폴더·이력 파일 작업. 실패하면 <paramref name="errorTitle"/>이 있을 때만 알리고 false.</summary>
        private static bool TryDocumentStore<T>(string errorTitle, Func<T> action, out T result)
        {
            try
            {
                result = action();
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Trace.WriteLine("recent-documents: " + ex);
                if (errorTitle != null)
                    MessageBox.Show(ex.Message, errorTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
                result = default;
                return false;
            }
        }
    }
}
