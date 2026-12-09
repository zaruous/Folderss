using Folderss.Models;
using Folderss.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Folderss
{
    /// <summary>
    /// 명령 팔레트(Ctrl+Shift+P) 창. 검색 입력 + 거른 명령 목록, ↑/↓·PageUp/PageDown 이동, Enter 실행, Esc 닫기.
    /// 창 밖을 누르면(비활성화) 닫힌다. 고른 명령은 창이 닫힌 뒤 <see cref="CommandChosen"/>으로 넘긴다 —
    /// 대화상자를 여는 명령이 팔레트 위에 겹치지 않고 메인 창이 다시 활성화된 다음 실행되게.
    /// </summary>
    public partial class CommandPaletteWindow : Window
    {
        /// <summary>목록 한 줄(명령 + 화면 표시용 값).</summary>
        public sealed class Row
        {
            public PaletteCommand Command { get; set; }
            public bool IsRecent { get; set; }
            public string CategoryPrefix
            {
                get { return string.IsNullOrEmpty(Command.Category) ? string.Empty : Command.Category + ": "; }
            }
            public string Detail
            {
                get
                {
                    if (!Command.IsEnabled && !string.IsNullOrEmpty(Command.DisabledReason))
                        return Command.DisabledReason;
                    return Command.Description ?? string.Empty;
                }
            }
            public Visibility RecentVisibility
            {
                get { return IsRecent ? Visibility.Visible : Visibility.Collapsed; }
            }
        }

        private readonly IReadOnlyList<PaletteCommand> _commands;
        private readonly IReadOnlyList<string> _recentIds;
        private readonly Func<KeyEventArgs, bool> _isToggleKey;
        private readonly HashSet<string> _recentSet;
        private PaletteCommand _chosen;
        private bool _closing;

        // '@' 파일 이름 찾기: 입력이 멈춘 뒤 찾기 시작하고, 새 입력·창 닫기·결과 상한에서 취소한다.
        private const int MaxFileResults = 200;
        private readonly string _fileSearchRoot;
        private readonly string _fileSearchUnavailableReason;
        private readonly Action<string> _openFile;
        private readonly DispatcherTimer _fileSearchTimer;
        private CancellationTokenSource _fileSearchCts;
        private string _pendingFileQuery;

        /// <summary>창이 닫힌 뒤 고른 명령(취소면 호출하지 않음).</summary>
        public event Action<PaletteCommand> CommandChosen;

        /// <param name="isToggleKey">팔레트를 연 단축키인지 — 열린 상태에서 다시 누르면 닫는다.</param>
        /// <param name="fileSearchRoot">'@' 파일 찾기를 시작할 실제 폴더. null이면 '@'에서 <paramref name="fileSearchUnavailableReason"/>을 보인다.</param>
        /// <param name="openFile">'@' 결과를 골랐을 때 부를 동작(창이 닫힌 뒤 실행).</param>
        public CommandPaletteWindow(IReadOnlyList<PaletteCommand> commands, IReadOnlyList<string> recentIds, Func<KeyEventArgs, bool> isToggleKey,
            string fileSearchRoot = null, string fileSearchUnavailableReason = null, Action<string> openFile = null)
        {
            _fileSearchRoot = fileSearchRoot;
            _fileSearchUnavailableReason = fileSearchUnavailableReason;
            _openFile = openFile;
            _fileSearchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _fileSearchTimer.Tick += (s, e) =>
            {
                _fileSearchTimer.Stop();
                RunFileSearch(_pendingFileQuery);
            };
            _commands = commands ?? Array.Empty<PaletteCommand>();
            _recentIds = recentIds ?? Array.Empty<string>();
            _recentSet = new HashSet<string>(_recentIds, StringComparer.Ordinal);
            _isToggleKey = isToggleKey;
            InitializeComponent();
            Loaded += (s, e) =>
            {
                PlaceOverOwner();
                QueryBox.Focus();
            };
            Closed += (s, e) =>
            {
                CancelFileSearch();
                if (_chosen != null)
                    CommandChosen?.Invoke(_chosen);
            };
            RefreshList();
        }

        /// <summary>소유 창 위쪽 가운데(VS Code처럼 제목 표시줄 아래).</summary>
        private void PlaceOverOwner()
        {
            var owner = Owner;
            if (owner == null || !owner.IsVisible)
            {
                Left = (SystemParameters.WorkArea.Width - ActualWidth) / 2;
                Top = SystemParameters.WorkArea.Top + 80;
                return;
            }
            var source = PresentationSource.FromVisual(owner);
            var topLeft = owner.PointToScreen(new Point(0, 0));
            if (source != null && source.CompositionTarget != null)
                topLeft = source.CompositionTarget.TransformFromDevice.Transform(topLeft);
            Left = topLeft.X + Math.Max(0, (owner.ActualWidth - ActualWidth) / 2);
            Top = topLeft.Y + 44;
        }

        private void RefreshList()
        {
            QueryHint.Visibility = string.IsNullOrEmpty(QueryBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            string rest;
            if (CommandPaletteFilter.ParseMode(QueryBox.Text, out rest) == PaletteMode.Files)
            {
                ScheduleFileSearch(rest.Trim());
                return;
            }
            CancelFileSearch();

            var filtered = CommandPaletteFilter.Filter(_commands, QueryBox.Text, _recentIds);
            CommandList.ItemsSource = filtered
                .Select(c => new Row { Command = c, IsRecent = c.Id != null && _recentSet.Contains(c.Id) })
                .ToList();
            if (filtered.Count > 0)
            {
                CommandList.SelectedIndex = 0;
                CommandList.ScrollIntoView(CommandList.SelectedItem);
            }
            StatusText.Text = filtered.Count == 0
                ? "일치하는 명령이 없습니다."
                : string.Format("명령 {0}개 · ↑↓ 이동 · Enter 실행 · Esc 닫기", filtered.Count);
        }

        private void CancelFileSearch()
        {
            _fileSearchTimer.Stop();
            if (_fileSearchCts != null)
            {
                _fileSearchCts.Cancel();
                _fileSearchCts = null;
            }
        }

        private void ScheduleFileSearch(string query)
        {
            CancelFileSearch();
            CommandList.ItemsSource = null;
            if (_fileSearchRoot == null || _openFile == null)
            {
                StatusText.Text = _fileSearchUnavailableReason ?? "지금은 파일을 찾을 수 없습니다.";
                return;
            }
            if (query.Length == 0)
            {
                StatusText.Text = "@ 뒤에 파일 이름을 입력하세요 (" + _fileSearchRoot + " 아래, * ? 사용 가능)";
                return;
            }
            _pendingFileQuery = query;
            StatusText.Text = "찾는 중…";
            _fileSearchTimer.Start();
        }

        private async void RunFileSearch(string query)
        {
            var cts = new CancellationTokenSource();
            _fileSearchCts = cts;
            var rows = new ObservableCollection<Row>();
            CommandList.ItemsSource = rows;
            var capped = false;
            var progress = new Progress<SearchResult>(result =>
            {
                if (cts.IsCancellationRequested)
                    return;
                var path = result.FilePath;
                rows.Add(new Row
                {
                    Command = new PaletteCommand
                    {
                        Category = "파일",
                        Title = result.FileName,
                        Description = result.FolderPath,
                        Execute = () => _openFile(path)
                    }
                });
                if (rows.Count == 1)
                    CommandList.SelectedIndex = 0;
                StatusText.Text = string.Format("찾는 중… {0}개", rows.Count);
                if (rows.Count >= MaxFileResults)
                {
                    capped = true;
                    cts.Cancel();
                }
            });

            string error = null;
            try
            {
                await SearchService.SearchAsync(_fileSearchRoot, query, true, false, false, SearchTarget.FileName, progress, cts.Token);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            // Progress가 아직 보내지 않은 결과가 먼저 처리되도록 낮은 우선순위로 마무리한다.
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
            if (_fileSearchCts != cts)
                return; // 새 입력으로 바뀌었거나 창이 닫힘
            if (error != null)
                StatusText.Text = "파일 찾기 실패: " + error;
            else if (capped)
                StatusText.Text = string.Format("파일 {0}개까지만 표시 — 이름을 더 입력하세요 · Enter 선택", MaxFileResults);
            else if (rows.Count == 0)
                StatusText.Text = "일치하는 파일이 없습니다 (" + _fileSearchRoot + " 아래)";
            else
                StatusText.Text = string.Format("파일 {0}개 · ↑↓ 이동 · Enter 패널에서 선택 · Esc 닫기", rows.Count);
        }

        private void QueryBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (CommandList != null)
                RefreshList();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_isToggleKey != null && _isToggleKey(e))
            {
                e.Handled = true;
                CloseWithoutCommand();
                return;
            }
            switch (e.Key)
            {
                case Key.Escape:
                    e.Handled = true;
                    CloseWithoutCommand();
                    return;
                case Key.Enter:
                    e.Handled = true;
                    ExecuteSelected();
                    return;
                case Key.Down:
                    e.Handled = true;
                    MoveSelection(1);
                    return;
                case Key.Up:
                    e.Handled = true;
                    MoveSelection(-1);
                    return;
                case Key.PageDown:
                    e.Handled = true;
                    MoveSelection(PageSize());
                    return;
                case Key.PageUp:
                    e.Handled = true;
                    MoveSelection(-PageSize());
                    return;
            }
        }

        private int PageSize()
        {
            var container = CommandList.ItemContainerGenerator.ContainerFromIndex(Math.Max(0, CommandList.SelectedIndex)) as FrameworkElement;
            var rowHeight = container != null && container.ActualHeight > 0 ? container.ActualHeight : 28;
            return Math.Max(1, (int)(CommandList.ActualHeight / rowHeight) - 1);
        }

        private void MoveSelection(int delta)
        {
            var count = CommandList.Items.Count;
            if (count == 0)
                return;
            var index = CommandList.SelectedIndex;
            if (index < 0)
                index = delta > 0 ? -1 : count;
            // 한 칸 이동은 끝에서 반대쪽으로 돌고, 페이지 이동은 끝에서 멈춘다.
            var next = index + delta;
            if (Math.Abs(delta) == 1)
                next = (next + count) % count;
            else
                next = Math.Max(0, Math.Min(count - 1, next));
            CommandList.SelectedIndex = next;
            CommandList.ScrollIntoView(CommandList.SelectedItem);
        }

        private void CommandList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            var item = Controls.ElementTree.FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            if (item == null)
                return;
            CommandList.SelectedItem = item.DataContext;
            e.Handled = true;
            ExecuteSelected();
        }

        private void ExecuteSelected()
        {
            var row = CommandList.SelectedItem as Row;
            if (row == null)
                return;
            if (!row.Command.IsEnabled || row.Command.Execute == null)
            {
                StatusText.Text = string.IsNullOrEmpty(row.Command.DisabledReason)
                    ? "지금은 실행할 수 없는 명령입니다."
                    : row.Command.DisabledReason;
                return;
            }
            _chosen = row.Command;
            CloseOnce();
        }

        private void CloseWithoutCommand()
        {
            _chosen = null;
            CloseOnce();
        }

        private void Window_Deactivated(object sender, EventArgs e)
        {
            // 다른 곳을 누르면 취소로 닫는다(VS Code와 같음).
            CloseOnce();
        }

        private void CloseOnce()
        {
            if (_closing)
                return;
            _closing = true;
            Close();
        }
    }
}
