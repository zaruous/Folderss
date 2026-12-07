using Folderss.Services;
using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Folderss
{
    // 설정 > 명령 팔레트: 사용자 명령 등록·편집·삭제(#93). 저장은 SaveAll의 TrySave 목록("사용자 명령", user-commands.json).
    public partial class SettingsWindow
    {
        private ObservableCollection<UserCommand> _workingUserCommands;
        private string _editingUserCommandId;
        private bool _userCommandsChanged;
        private string _userCommandsLoadError;

        private void InitializeUserCommands()
        {
            _workingUserCommands = new ObservableCollection<UserCommand>(
                UserCommandStore.Load(UserCommandStore.DefaultPath, out _userCommandsLoadError));
            UserCommandList.ItemsSource = _workingUserCommands;
            if (_userCommandsLoadError != null)
            {
                UserCommandsErrorText.Text = UserCommandStore.FileName + "을(를) 읽지 못했습니다: " + _userCommandsLoadError +
                                             "\n목록을 고치지 않으면 파일을 덮어쓰지 않습니다.";
                UserCommandsErrorText.Visibility = Visibility.Visible;
            }
            ClearUserCommandForm();
        }

        /// <summary>목록을 바꿨을 때만 쓴다(읽지 못한 파일을 손대지 않은 채 빈 목록으로 덮어쓰지 않게). 실패는 예외 — TrySave가 모은다.</summary>
        private void SaveUserCommands()
        {
            if (!_userCommandsChanged)
                return;
            UserCommandStore.Save(_workingUserCommands, UserCommandStore.DefaultPath);
            _userCommandsChanged = false;
        }

        private string SelectedUserCommandKind
        {
            get
            {
                var item = UserCommandKindCombo.SelectedItem as ComboBoxItem;
                return item?.Tag as string ?? UserCommand.KindRun;
            }
        }

        private void UserCommandList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var command = UserCommandList.SelectedItem as UserCommand;
            if (command == null)
                return;
            _editingUserCommandId = command.Id;
            UserCommandNameBox.Text = command.Name;
            UserCommandKindCombo.SelectedIndex = command.Kind == UserCommand.KindOpen ? 1 : 0;
            UserCommandTargetBox.Text = command.Target;
            UserCommandArgsBox.Text = command.Arguments;
            UserCommandWorkDirBox.Text = command.WorkingDirectory;
        }

        private void UserCommandKindCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (UserCommandTargetLabel == null)
                return;
            var isRun = SelectedUserCommandKind == UserCommand.KindRun;
            UserCommandTargetLabel.Text = isRun ? "프로그램 (치환자·환경 변수 가능)" : "열 경로 (파일·폴더·http 주소, 치환자 가능)";
            UserCommandArgsBox.IsEnabled = isRun;
            UserCommandWorkDirBox.IsEnabled = isRun;
        }

        private void UserCommandNew_Click(object sender, RoutedEventArgs e)
        {
            UserCommandList.SelectedItem = null;
            ClearUserCommandForm();
            UserCommandNameBox.Focus();
        }

        private void UserCommandSaveEntry_Click(object sender, RoutedEventArgs e)
        {
            var isRun = SelectedUserCommandKind == UserCommand.KindRun;
            var edited = new UserCommand
            {
                Name = UserCommandNameBox.Text.Trim(),
                Kind = SelectedUserCommandKind,
                Target = UserCommandTargetBox.Text.Trim(),
                Arguments = isRun ? UserCommandArgsBox.Text : string.Empty,
                WorkingDirectory = isRun ? UserCommandWorkDirBox.Text.Trim() : string.Empty
            };
            var error = UserCommandStore.Validate(edited);
            if (error != null)
            {
                MessageBox.Show(this, error, "사용자 명령", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var existing = _editingUserCommandId == null
                ? null
                : _workingUserCommands.FirstOrDefault(c => c.Id == _editingUserCommandId);
            if (existing != null)
            {
                edited.Id = existing.Id;
                var index = _workingUserCommands.IndexOf(existing);
                _workingUserCommands[index] = edited;
            }
            else
            {
                _workingUserCommands.Add(edited);
            }
            _editingUserCommandId = edited.Id;
            UserCommandList.SelectedItem = edited;
            _userCommandsChanged = true;
        }

        private void UserCommandDelete_Click(object sender, RoutedEventArgs e)
        {
            var existing = _editingUserCommandId == null
                ? null
                : _workingUserCommands.FirstOrDefault(c => c.Id == _editingUserCommandId);
            if (existing == null)
                return;
            _workingUserCommands.Remove(existing);
            _userCommandsChanged = true;
            ClearUserCommandForm();
        }

        private void UserCommandMoveUp_Click(object sender, RoutedEventArgs e)
        {
            MoveSelectedUserCommand(-1);
        }

        private void UserCommandMoveDown_Click(object sender, RoutedEventArgs e)
        {
            MoveSelectedUserCommand(1);
        }

        private void MoveSelectedUserCommand(int delta)
        {
            var command = UserCommandList.SelectedItem as UserCommand;
            if (command == null)
                return;
            var index = _workingUserCommands.IndexOf(command);
            var next = index + delta;
            if (index < 0 || next < 0 || next >= _workingUserCommands.Count)
                return;
            _workingUserCommands.Move(index, next);
            UserCommandList.SelectedItem = command;
            _userCommandsChanged = true;
        }

        private void UserCommandBrowse_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedUserCommandKind == UserCommand.KindRun)
            {
                var dialog = new OpenFileDialog
                {
                    Title = "실행할 프로그램 선택",
                    Filter = "실행 파일 (*.exe;*.bat;*.cmd;*.ps1)|*.exe;*.bat;*.cmd;*.ps1|모든 파일 (*.*)|*.*",
                    CheckFileExists = true
                };
                if (dialog.ShowDialog(this) == true)
                    UserCommandTargetBox.Text = dialog.FileName;
                return;
            }

            var folder = new OpenFolderDialog { Title = "열 폴더 선택" };
            if (folder.ShowDialog(this) == true)
                UserCommandTargetBox.Text = folder.FolderName;
        }

        private void ClearUserCommandForm()
        {
            _editingUserCommandId = null;
            UserCommandNameBox.Text = string.Empty;
            UserCommandKindCombo.SelectedIndex = 0;
            UserCommandTargetBox.Text = string.Empty;
            UserCommandArgsBox.Text = string.Empty;
            UserCommandWorkDirBox.Text = string.Empty;
        }
    }
}
