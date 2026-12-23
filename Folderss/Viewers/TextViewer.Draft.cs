using Folderss.Services;
using System;
using System.IO;
using System.Text;
using System.Windows.Threading;

namespace Folderss.Viewers
{
    /// <summary>
    /// 저장하지 않은 새 문서(docs/items/new-file-drafts.md). 보관본 파일을 열어 두고 고칠 때마다 자동으로 다시 쓰지만,
    /// 사용자에게는 저장하지 않은 문서로 보인다. 저장하면 고른 경로의 일반 파일로 바뀐다(실행 취소 기록 유지).
    /// </summary>
    public partial class TextViewer
    {
        private bool _isDraft;
        private bool _draftDirty;
        private string _draftTitle;
        private DispatcherTimer _draftTimer;

        /// <summary>새 문서를 저장할 경로를 고른다. 취소면 null.</summary>
        public Func<string> PickDraftSavePath { get; set; }

        /// <summary>새 문서를 일반 파일로 저장했다. 인수는 저장한 경로.</summary>
        public event EventHandler<string> DraftSaved;

        private string DisplayName => _isDraft ? _draftTitle : _filePath != null ? Path.GetFileName(_filePath) : "텍스트 편집기";

        private void InitializeDraft()
        {
            _draftTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _draftTimer.Tick += (s, e) => FlushDraft();
            Editor.TextChanged += (s, e) =>
            {
                if (!_isDraft || _loading || _tooLarge || _loadedEncoding == null)   // 읽지 못한 보관본을 빈 내용으로 덮지 않는다
                    return;
                _draftDirty = true;
                RaiseModifiedChanged();
                // 계속 입력해도 1초마다 보관되게, 이미 도는 타이머는 다시 시작하지 않는다.
                if (!_draftTimer.IsEnabled)
                    _draftTimer.Start();
            };
        }

        /// <summary>아직 보관하지 않은 내용을 쓴다. 보관본이 최신이면 true.</summary>
        public bool FlushDraft()
        {
            _draftTimer.Stop();
            if (!_isDraft || !_draftDirty || _disposed)
                return true;
            try
            {
                SettingsFile.WriteAllText(_filePath, Editor.Document.Text, new UTF8Encoding(false));
                _draftDirty = false;
                _externalNote = null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _externalNote = "자동 보관 실패: " + ex.Message;
                _draftTimer.Start();   // 다시 시도한다
            }
            UpdateStatus();
            return !_draftDirty;
        }

        private void CompleteDraftSave(string path)
        {
            _draftTimer.Stop();
            _draftDirty = false;
            _isDraft = false;
            _filePath = path;
            Editor.Document.FileName = path;
            ApplyHighlighting();
            StartFileWatcher(path);
        }
    }
}
