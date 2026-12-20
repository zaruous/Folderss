using Folderss.Plugins;
using System.Windows;
using System.Windows.Controls;

namespace HelloPlugin
{
    /// <summary>팝업에 폴더 패널을 띄우고, 시작 폴더를 설정 탭에서 바꾸는 예제.</summary>
    public sealed class HelloPlugin : IFolderssPlugin
    {
        private const string StartPathKey = "startPath";
        private IPluginManager _manager;

        public void Initialize(IPluginManager manager)
        {
            _manager = manager;
            manager.AddSettingsPage(new SettingsPage(manager));
        }

        public FrameworkElement CreateView()
        {
            var panel = _manager.CreateFolderPanel(_manager.GetSetting(StartPathKey));
            var header = new TextBlock { Margin = new Thickness(8), Text = panel.CurrentPath };
            panel.PathChanged += (sender, args) => header.Text = panel.CurrentPath;

            // 본체 설정(읽기 전용) 예. 글꼴·크기는 화면에서는 리소스(AppFontFamily·AppBaseFontSize)에 연결하는 것이 원칙이고,
            // 값이 필요한 곳(HTML·엑셀 내보내기 등)만 GetAppSettings로 읽는다. 키가 없으면 구버전 본체(계약 1.0)다.
            var info = new TextBlock { Margin = new Thickness(8, 0, 8, 8) };
            info.Text = DescribeHost();
            WatchAppSettings(info, () => info.Text = DescribeHost());

            // 종료 감지 확인용: 누르면 본체가 끝나고 plugin-log.txt에 기록된다 (다음 시작 때 알림).
            var tests = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 8, 8) };
            var shutdown = new Button { Content = "테스트: Application.Shutdown", Margin = new Thickness(0, 0, 6, 0) };
            shutdown.Click += (sender, args) => Application.Current.Shutdown();
            var exit = new Button { Content = "테스트: Environment.Exit" };
            exit.Click += (sender, args) => System.Environment.Exit(3);
            tests.Children.Add(shutdown);
            tests.Children.Add(exit);

            var root = new DockPanel();
            DockPanel.SetDock(header, Dock.Top);
            DockPanel.SetDock(info, Dock.Top);
            DockPanel.SetDock(tests, Dock.Top);
            root.Children.Add(header);
            root.Children.Add(info);
            root.Children.Add(tests);
            root.Children.Add(panel.View);
            return root;
        }

        private string DescribeHost()
        {
            var values = _manager.GetAppSettings();
            string theme, family, size, contract;
            values.TryGetValue("theme", out theme);
            if (!values.TryGetValue("host.contractVersion", out contract))
                return "본체 테마: " + theme + " (계약 1.0 본체 — 글꼴 정보 없음)";
            values.TryGetValue("font.family", out family);
            values.TryGetValue("font.size", out size);
            return string.Format("본체 테마: {0} · 글꼴: {1} {2} · 계약 {3}", theme, family, size, contract);
        }

        /// <summary>
        /// 본체 설정이 바뀌면 다시 그린다(계약 1.1 IHostSettingsEvents). 화면이 붙어 있는 동안만 구독한다 —
        /// 본체(호스트)는 끝날 때까지 남으므로 해제하지 않으면 닫은 화면이 메모리에 남는다.
        /// 구버전 본체에는 이 형식이 없어 그 형식을 쓰는 메서드를 JIT할 때 TypeLoadException이 나므로 따로 떼어 두고 여기서 잡는다.
        /// </summary>
        private void WatchAppSettings(FrameworkElement owner, System.Action refresh)
        {
            System.EventHandler handler = (sender, args) => refresh();
            owner.Loaded += (sender, args) => TrySubscribe(handler, true);
            owner.Unloaded += (sender, args) => TrySubscribe(handler, false);
        }

        private void TrySubscribe(System.EventHandler handler, bool subscribe)
        {
            try
            {
                Subscribe(handler, subscribe);
            }
            catch (System.TypeLoadException)
            {
                // 구버전 본체: 알림 없이 동작
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private void Subscribe(System.EventHandler handler, bool subscribe)
        {
            var events = _manager as IHostSettingsEvents;
            if (events == null)
                return;
            events.AppSettingsChanged -= handler;   // Loaded가 여러 번 와도 한 번만 붙게
            if (subscribe)
                events.AppSettingsChanged += handler;
        }

        private sealed class SettingsPage : IPluginSettingsPage
        {
            private readonly IPluginManager _manager;
            private TextBox _startPath;

            public SettingsPage(IPluginManager manager)
            {
                _manager = manager;
            }

            public string Title { get { return "Hello 플러그인"; } }

            public FrameworkElement CreateView()
            {
                _startPath = new TextBox { Text = _manager.GetSetting(StartPathKey) ?? string.Empty };
                var root = new StackPanel();
                root.Children.Add(new TextBlock { Text = "시작 폴더 (비우면 사용자 폴더)", Margin = new Thickness(0, 0, 0, 4) });
                root.Children.Add(_startPath);
                return root;
            }

            public void Save()
            {
                var value = _startPath.Text.Trim();
                _manager.SetSetting(StartPathKey, value.Length == 0 ? null : value);
            }
        }
    }
}
