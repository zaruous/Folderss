using Folderss.Services;
using Folderss.Viewers;
using Microsoft.Web.WebView2.Wpf;
using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Folderss.Controls
{
    public partial class ViewerHost : UserControl, IDisposable
    {
        private readonly ViewerConfigService _viewerConfig;
        private IFileViewer _currentViewer;
        private string _currentViewerKey;
        private bool _switchingView;
        private string _currentFilePath;
        private bool _isActive = true;
        private bool _isModified;

        public string CurrentFilePath => _currentFilePath;

        /// <summary>현재 뷰어에 저장하지 않은 변경이 있는지. 뷰어의 ModifiedChanged를 따라가며, 탭 제목 표시와 닫기 확인에 쓴다.</summary>
        public bool IsModified => _isModified;

        /// <summary>저장하지 않은 새 문서인지(docs/items/new-file-drafts.md).</summary>
        public bool IsDraft => RecentDocuments.Shared.IsDraft(_currentFilePath);

        /// <summary>새 문서를 저장할 경로를 고른다. 취소면 null.</summary>
        public Func<ViewerHost, string> PickDraftSavePath { get; set; }

        /// <summary>새 문서를 일반 파일로 저장했다. 인수는 지울 보관본 경로이고, <see cref="CurrentFilePath"/>는 이미 새 경로다.</summary>
        public event EventHandler<string> DraftSaved;

        /// <summary>새 문서의 최신 내용을 보관본에 쓴다. 보관본이 최신이면 true.</summary>
        public bool FlushDraft() => (_currentViewer as TextViewer)?.FlushDraft() ?? true;

        public event EventHandler<string> TitleChanged;
        public event EventHandler<bool> ModifiedChanged;
        public event EventHandler<string> FileOpenRequested;

        public ViewerHost(ViewerConfigService viewerConfig)
        {
            InitializeComponent();
            _viewerConfig = viewerConfig;
            AddHandler(KeyDownEvent, new KeyEventHandler(SuppressDocumentTabNavigation));
        }

        /// <summary>
        /// WebView2가 WPF로 재발생시킨 Home/End KeyDown이 AvalonDock 문서 탭
        /// (LayoutDocumentPaneControl = TabControl 파생)까지 버블링되면 첫/마지막 탭으로
        /// 전환되므로 탭 영역에 닿기 전에 차단한다. Handled=true가 라우팅 종료까지 유지되면
        /// WebView2 래퍼가 브라우저의 기본 동작(캐럿 이동)까지 막아버리므로,
        /// MainWindow가 라우팅 마지막 단계에서 Handled를 되돌린다.
        /// </summary>
        private void SuppressDocumentTabNavigation(object sender, KeyEventArgs e)
        {
            if ((e.Key == Key.Home || e.Key == Key.End) && e.OriginalSource is WebView2)
                e.Handled = true;
        }

        public bool CanOpen(string filePath)
        {
            if (RecentDocuments.Shared.IsDraft(filePath))
                return true;
            var ext = Path.GetExtension(filePath);
            return _viewerConfig.Resolve(ext) != null;
        }

        public void OpenFile(string filePath)
        {
            DetachCurrentViewer();

            // 새 문서는 확장자 매핑과 관계없이 일반 텍스트 편집기로 연다.
            if (RecentDocuments.Shared.IsDraft(filePath))
            {
                AttachViewer(filePath, new TextViewer(), ViewerConfigService.BuiltInTextKey);
                return;
            }

            // .md·.markdown은 파일별로 기억한 보기 → 설정의 처음 열 때 기본 보기 → 확장자 매핑 순서로 고른다(#81).
            var ext = Path.GetExtension(filePath);
            var settings = MarkdownViewSettings.Shared;
            // 블록 편집기가 열 수 없는 큰 파일은 블록 편집을 골랐어도 미리보기로 연다(기본 보기가 블록 편집이라도 빈 안내 화면이 뜨지 않게).
            var viewerKey = MarkdownViewSwitch.ChooseViewerKey(ext, _viewerConfig.GetMappingKey(ext),
                settings.GetRemembered(filePath), settings.DefaultView, IsTooLargeForBlocks(filePath));
            var viewer = ViewerConfigService.CreateViewer(viewerKey);
            if (viewer == null)
                return;

            AttachViewer(filePath, viewer, viewerKey);
        }

        private static bool IsTooLargeForBlocks(string filePath)
        {
            try
            {
                return new FileInfo(filePath).Length > BlockEditorViewer.MaxFileBytes;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                return false;   // 크기를 모르면 고른 대로 연다(뷰어가 읽기 오류를 알린다)
            }
        }

        private void AttachViewer(string filePath, IFileViewer viewer, string viewerKey)
        {
            _currentFilePath = filePath;
            _currentViewer = viewer;
            _currentViewerKey = viewerKey;
            viewer.TitleChanged += Viewer_TitleChanged;
            viewer.ModifiedChanged += Viewer_ModifiedChanged;
            var fileOpenRequester = viewer as IFileOpenRequester;
            if (fileOpenRequester != null)
                fileOpenRequester.FileOpenRequested += Viewer_FileOpenRequested;
            if (viewer is TextViewer textViewer)
            {
                textViewer.PickDraftSavePath = () => PickDraftSavePath?.Invoke(this);
                textViewer.DraftSaved += TextViewer_DraftSaved;
            }
            viewer.Load(filePath);
            viewer.ApplyTheme(ThemeManager.CurrentTheme);
            var activationAware = viewer as IViewerActivationAware;
            if (activationAware != null)
                activationAware.SetActive(_isActive);
            HostContent.Content = viewer.View;
            var toolbarProvider = viewer as IViewerToolbarProvider;
            ViewerToolbarSlot.Content = toolbarProvider != null ? toolbarProvider.ToolbarContent : null;
            UpdateFilePath();
            UpdateViewSwitchButtons();
        }

        private void UpdateFilePath()
        {
            FilePathText.Text = IsDraft ? "저장하지 않은 새 문서 — Ctrl+S로 저장" : _currentFilePath;
            RefreshButton.IsEnabled = !IsDraft;
        }

        private void TextViewer_DraftSaved(object sender, string path)
        {
            var draftPath = _currentFilePath;
            _currentFilePath = path;
            UpdateFilePath();
            UpdateViewSwitchButtons();   // .md로 저장하면 보기 전환 단추가 나온다
            DraftSaved?.Invoke(this, draftPath);
        }

        public void SetActive(bool isActive)
        {
            _isActive = isActive;
            var activationAware = _currentViewer as IViewerActivationAware;
            if (activationAware != null)
                activationAware.SetActive(isActive);
        }

        public void ApplyTheme(ThemeInfo theme)
        {
            _currentViewer?.ApplyTheme(theme);
        }

        public bool HandleShortcut(KeyEventArgs e, KeyBindingService kb)
        {
            var shortcutHandler = _currentViewer as IViewerShortcutHandler;
            return shortcutHandler != null && shortcutHandler.HandleShortcut(e, kb);
        }

        private void Refresh_Click(object sender, RoutedEventArgs e)
        {
            if (_currentViewer == null || string.IsNullOrWhiteSpace(_currentFilePath))
                return;

            if (!File.Exists(_currentFilePath))
            {
                MessageBox.Show("파일이 존재하지 않습니다.", "Folderss", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _currentViewer.Load(_currentFilePath);
        }

        private void DetachCurrentViewer()
        {
            if (_currentViewer == null)
                return;

            _currentViewer.TitleChanged -= Viewer_TitleChanged;
            _currentViewer.ModifiedChanged -= Viewer_ModifiedChanged;
            var fileOpenRequester = _currentViewer as IFileOpenRequester;
            if (fileOpenRequester != null)
                fileOpenRequester.FileOpenRequested -= Viewer_FileOpenRequested;
            if (_currentViewer is TextViewer textViewer)
                textViewer.DraftSaved -= TextViewer_DraftSaved;
            var disposable = _currentViewer as IDisposable;
            if (disposable != null)
                disposable.Dispose();
            HostContent.Content = null;
            ViewerToolbarSlot.Content = null;
            _currentViewer = null;
            _currentViewerKey = null;
            _isModified = false;
        }

        public void Dispose()
        {
            DetachCurrentViewer();
        }

        private void Viewer_TitleChanged(object sender, string title)
        {
            var handler = TitleChanged;
            if (handler != null)
                handler(this, title);
        }

        private void Viewer_ModifiedChanged(object sender, bool modified)
        {
            _isModified = modified;
            var handler = ModifiedChanged;
            if (handler != null)
                handler(this, modified);
        }

        private void Viewer_FileOpenRequested(object sender, string filePath)
        {
            var handler = FileOpenRequested;
            if (handler != null)
                handler(this, filePath);
        }
    }
}
