using Folderss.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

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
        // '@' 항목은 '@'를 처음 칠 때 만든다(평소 팔레트 열기에서 패널 목록을 훑지 않게).
        private readonly Func<IReadOnlyList<PaletteCommand>> _folderItemsProvider;
        private IReadOnlyList<PaletteCommand> _folderItems;
        private readonly IReadOnlyList<string> _recentIds;
        private readonly Func<KeyEventArgs, bool> _isToggleKey;
        private readonly HashSet<string> _recentSet;
        private PaletteCommand _chosen;
        private bool _closing;

        /// <summary>창이 닫힌 뒤 고른 명령(취소면 호출하지 않음).</summary>
        public event Action<PaletteCommand> CommandChosen;

        /// <param name="isToggleKey">팔레트를 연 단축키인지 — 열린 상태에서 다시 누르면 닫는다.</param>
        /// <param name="folderItemsProvider">'@' 항목(활성 폴더의 파일·폴더)을 만드는 함수. '@'를 처음 칠 때 한 번 부른다.</param>
        public CommandPaletteWindow(IReadOnlyList<PaletteCommand> commands, IReadOnlyList<string> recentIds, Func<KeyEventArgs, bool> isToggleKey,
            Func<IReadOnlyList<PaletteCommand>> folderItemsProvider = null)
        {
            _commands = commands ?? Array.Empty<PaletteCommand>();
            _folderItemsProvider = folderItemsProvider;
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
            string rest;
            var source = _commands;
            if (CommandPaletteFilter.ParseMode(QueryBox.Text, out rest) == PaletteMode.Files)
            {
                if (_folderItems == null)
                    _folderItems = (_folderItemsProvider == null ? null : _folderItemsProvider()) ?? Array.Empty<PaletteCommand>();
                source = _folderItems;
            }
            var filtered = CommandPaletteFilter.Filter(source, QueryBox.Text, _recentIds);
            CommandList.ItemsSource = filtered
                .Select(c => new Row { Command = c, IsRecent = c.Id != null && _recentSet.Contains(c.Id) })
                .ToList();
            QueryHint.Visibility = string.IsNullOrEmpty(QueryBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (filtered.Count > 0)
            {
                CommandList.SelectedIndex = 0;
                CommandList.ScrollIntoView(CommandList.SelectedItem);
            }
            StatusText.Text = filtered.Count == 0
                ? "일치하는 명령이 없습니다."
                : string.Format("명령 {0}개 · ↑↓ 이동 · Enter 실행 · Esc 닫기", filtered.Count);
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
