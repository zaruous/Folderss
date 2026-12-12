using Folderss.Services;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Folderss
{
    // 폴더 패널 범위 밖의 파일·폴더를 바로 여는 경로: `+ 새 패널` ▾/우클릭 메뉴, Ctrl+O, 문서 탭 줄에 끌어다 놓기.
    // 파일은 뷰어 탭(OpenViewerTab), 폴더는 새 폴더 패널(AddFolderPanel)로 연다.
    public partial class MainWindow
    {
        private const string AddPanelMenuArrowName = "PART_AddPanelMenuArrow";

        private void OpenExternalFile_Click(object sender, RoutedEventArgs e)
        {
            OpenExternalFileWithDialog();
        }

        private void OpenExternalPath_Click(object sender, RoutedEventArgs e)
        {
            OpenExternalPathWithPrompt();
        }

        /// <summary>`+ 새 패널` 탭의 ▾ 또는 우클릭으로 띄우는 메뉴.</summary>
        private void ShowAddPanelMenu(UIElement placementTarget, bool atMouse)
        {
            var kb = _keyBindingService;
            var menu = new ContextMenu();

            var home = new MenuItem { Header = "새 폴더 패널 (홈 폴더)" };
            home.Click += (s, e) => AddFolderPanel(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            menu.Items.Add(home);

            var folder = new MenuItem { Header = "폴더 열기…", InputGestureText = GestureText(kb, "AddPanel") };
            folder.Click += (s, e) => AddFolderPanel_Click(s, e);
            menu.Items.Add(folder);

            menu.Items.Add(new Separator());

            var file = new MenuItem { Header = "파일 열기…", InputGestureText = GestureText(kb, "OpenFile") };
            file.Click += (s, e) => OpenExternalFileWithDialog();
            menu.Items.Add(file);

            var path = new MenuItem
            {
                Header = "경로 열기…",
                ToolTip = "파일 또는 폴더 경로를 붙여 넣어 엽니다. 파일은 뷰어 탭, 폴더는 새 폴더 패널로 열립니다(대화상자에서 탐색기로 열기도 고를 수 있음)."
            };
            path.Click += (s, e) => OpenExternalPathWithPrompt();
            menu.Items.Add(path);

            var explorerPath = new MenuItem
            {
                Header = "탐색기로 열기…",
                ToolTip = "경로를 Windows 탐색기로 엽니다. 활성 패널의 선택 항목(없으면 현재 폴더)을 미리 채웁니다. 폴더는 그 폴더로 이동하고, 파일은 들어 있는 폴더에서 선택합니다."
            };
            explorerPath.Click += (s, e) => OpenExternalPathInExplorerWithPrompt();
            menu.Items.Add(explorerPath);

            menu.PlacementTarget = placementTarget;
            menu.Placement = atMouse
                ? System.Windows.Controls.Primitives.PlacementMode.MousePoint
                : System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private static string GestureText(KeyBindingService kb, string commandId)
        {
            var binding = kb.GetBinding(commandId);
            return binding == null || binding.Key == Key.None ? string.Empty : binding.KeyDisplayText;
        }

        /// <summary>클릭 지점이 `+ 새 패널` 탭 안의 ▾ 영역인지.</summary>
        private static bool IsAddPanelMenuArrow(DependencyObject source)
        {
            for (var current = source; current != null; current = Controls.ElementTree.GetParent(current))
            {
                var element = current as FrameworkElement;
                if (element != null && element.Name == AddPanelMenuArrowName)
                    return true;
                if (current is AvalonDock.Controls.LayoutDocumentTabItem)
                    return false;
            }
            return false;
        }

        private void OpenExternalFileWithDialog()
        {
            var dialog = new OpenFileDialog
            {
                Title = "파일 열기",
                Filter = "모든 파일 (*.*)|*.*",
                Multiselect = true,
                CheckFileExists = true
            };
            var start = ActivePane?.FileSystemPath;
            if (!string.IsNullOrEmpty(start) && Directory.Exists(start))
                dialog.InitialDirectory = start;

            if (dialog.ShowDialog(this) != true)
                return;

            OpenExternalPaths(dialog.FileNames);
        }

        private void OpenExternalPathWithPrompt()
        {
            OpenExternalPathWithPrompt(inExplorer: false);
        }

        /// <summary>
        /// `탐색기로 열기…`: 경로를 입력받아 Windows 탐색기로 연다(폴더는 그 폴더로 이동, 파일은 상위 폴더에서 선택).
        /// 입력란은 활성 패널의 선택 항목(없으면 현재 폴더)으로 채우고, 퍼스펙티브 중이거나 패널 경로가 없으면 클립보드 경로로 채운다.
        /// </summary>
        private void OpenExternalPathInExplorerWithPrompt()
        {
            OpenExternalPathWithPrompt(inExplorer: true);
        }

        /// <summary>
        /// 경로 입력 대화상자. 확인(Enter)은 기본 동작 — inExplorer가 false면 이 프로그램(파일은 뷰어 탭, 폴더는 새 폴더 패널),
        /// true면 탐색기 — 이고, 다른 쪽은 대화상자의 두 번째 버튼으로 고른다.
        /// </summary>
        private void OpenExternalPathWithPrompt(bool inExplorer)
        {
            // 탐색기로 열기는 활성 패널 경로를 먼저, 없으면(퍼스펙티브 중 등) 경로 열기처럼 클립보드 경로를 채운다.
            var suggestion = inExplorer ? GetActivePaneExplorerTarget() : null;
            if (suggestion == null)
            {
                try
                {
                    if (Clipboard.ContainsFileDropList())
                        suggestion = Clipboard.GetFileDropList().Cast<string>().FirstOrDefault();
                    else if (Clipboard.ContainsText())
                        suggestion = ExternalPathInput.SuggestFromText(Clipboard.GetText());
                }
                catch (System.Runtime.InteropServices.ExternalException)
                {
                    // 다른 프로그램이 클립보드를 잡고 있으면 빈 입력란으로 시작한다.
                }
            }

            const string InAppText = "이 프로그램에서 열기";
            const string InAppTip = "파일은 뷰어 탭, 폴더는 새 폴더 패널로 엽니다.";
            const string ExplorerText = "탐색기로 이동";
            const string ExplorerTip = "Windows 탐색기 창을 열어 그 폴더로 이동합니다. 파일이면 들어 있는 폴더에서 선택합니다.";

            var prompt = inExplorer
                ? new PromptWindow("탐색기로 열기", "탐색기로 이동할 폴더(또는 파일) 경로를 입력하세요.", suggestion ?? string.Empty)
                : new PromptWindow("경로 열기", "열 파일 또는 폴더의 경로를 입력하세요.", suggestion ?? string.Empty);
            prompt.Owner = this;
            prompt.Width = 520;
            prompt.SetOkText(inExplorer ? "이동" : InAppText);
            prompt.AddAlternateButton(inExplorer ? InAppText : ExplorerText, inExplorer ? InAppTip : ExplorerTip);
            if (prompt.ShowDialog() != true)
                return;
            var useExplorer = inExplorer != prompt.AlternateChosen;

            var path = ExternalPathInput.Normalize(prompt.Value);
            if (path == null || ExternalPathInput.Classify(path) == ExternalPathInput.Kind.None)
            {
                MessageBox.Show(this, "파일이나 폴더를 찾을 수 없습니다.\n" + prompt.Value.Trim(), "경로 열기",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (useExplorer)
                OpenExternalPathInExplorer(path);
            else
                OpenExternalPaths(new[] { path });
        }

        /// <summary>활성 폴더 패널의 선택 항목(없으면 현재 폴더) 실제 경로. zip 안이면 zip 파일. 퍼스펙티브 중·없는 경로면 null.</summary>
        private string GetActivePaneExplorerTarget()
        {
            if (IsPluginPerspectiveActive)
                return null;
            var pane = ActivePane;
            if (pane == null)
                return null;
            string path;
            if (pane.IsInArchive)
                path = pane.ArchivePath;
            else
                path = pane.SelectedItem != null ? pane.SelectedItem.FullPath : pane.CurrentPath;
            path = ExternalPathInput.Normalize(path);
            return ExternalPathInput.Classify(path) == ExternalPathInput.Kind.None ? null : path;
        }

        /// <summary>탐색기로 연다: 폴더는 그 폴더 안으로 이동한 창, 파일은 들어 있는 폴더에서 그 파일을 선택한 창.</summary>
        private void OpenExternalPathInExplorer(string path)
        {
            var kind = ExternalPathInput.Classify(path);
            if (kind == ExternalPathInput.Kind.None)
                return;
            var arguments = kind == ExternalPathInput.Kind.Folder
                ? "\"" + path + "\""
                : "/select,\"" + path + "\"";
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", arguments) { UseShellExecute = true });
            }
            catch (Exception exception)
            {
                MessageBox.Show(this, exception.Message, "탐색기를 열 수 없습니다", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>파일은 뷰어 탭, 폴더는 새 폴더 패널로 연다. 이미 열린 탭이 있으면 그 탭을 보인다.</summary>
        private void OpenExternalPaths(IEnumerable<string> paths)
        {
            foreach (var path in ExternalPathInput.CleanDropped(paths))
            {
                if (ExternalPathInput.Classify(path) == ExternalPathInput.Kind.Folder)
                {
                    ShowFilePerspective();
                    AddFolderPanel(path);
                }
                else
                {
                    OpenViewerTab(path);
                }
            }
        }

        // ── 문서 영역에 끌어다 놓기 ───────────────────────────────────────
        // 탭 머리, 탭 줄 빈 곳, 문서 영역의 빈(흰) 곳에 놓으면 연다. 자기 놓기 처리가 있는 곳(블록 편집기 등)은
        // 그쪽이 Handled로 끝내므로 여기까지 오지 않는다. 폴더 패널 안쪽은 놓기가 곧 복사·이동이므로(경로창·트리처럼
        // 처리하지 않는 곳 포함) 열지 않고, 즐겨찾기·검색 같은 도구 패널(앵커러블)도 제외한다.

        private static bool IsOpenDropTarget(DragEventArgs e)
        {
            var source = e.OriginalSource as DependencyObject;
            if (source == null)
                return false;
            if (Controls.ElementTree.FindAncestor<Controls.FolderBrowser>(source) != null)
                return false;
            if (Controls.ElementTree.FindAncestor<AvalonDock.Controls.LayoutAnchorableControl>(source) != null ||
                Controls.ElementTree.FindAncestor<AvalonDock.Controls.LayoutAnchorableTabItem>(source) != null)
                return false;
            return true;
        }

        private static string[] GetDroppedFileList(IDataObject data)
        {
            if (data == null || !data.GetDataPresent(DataFormats.FileDrop))
                return null;
            return data.GetData(DataFormats.FileDrop) as string[];
        }

        private void DockManager_DragOver(object sender, DragEventArgs e)
        {
            if (e.Handled || IsPluginPerspectiveActive)
                return;
            if (!IsOpenDropTarget(e) || GetDroppedFileList(e.Data) == null)
                return;

            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }

        private void DockManager_Drop(object sender, DragEventArgs e)
        {
            if (e.Handled || IsPluginPerspectiveActive || !IsOpenDropTarget(e))
                return;
            var files = GetDroppedFileList(e.Data);
            if (files == null)
                return;

            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
            // 놓기 처리 중에 대화상자·탭 활성화가 끌기 원본(탐색기)을 붙잡지 않게 끌기가 끝난 뒤 연다.
            Dispatcher.BeginInvoke(new Action(() => OpenExternalPaths(files)),
                System.Windows.Threading.DispatcherPriority.Background);
        }
    }
}
