using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Folderss
{
    public sealed class PromptWindow : Window
    {
        private readonly TextBox _input;
        private readonly StackPanel _buttons;
        private readonly Button _ok;

        /// <summary>확인 대신 <see cref="AddAlternateButton"/>로 더한 버튼을 눌러 닫았는지.</summary>
        public bool AlternateChosen { get; private set; }

        public string Value
        {
            get { return _input.Text; }
        }

        public PromptWindow(string title, string message, string initialValue = "")
        {
            Title = title;
            Width = 430;
            Height = 185;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;

            var root = new Grid { Margin = new Thickness(16) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var label = new TextBlock { Text = message, Margin = new Thickness(0, 0, 0, 10) };
            _input = new TextBox { Text = initialValue, MinWidth = 380 };
            _input.KeyDown += Input_KeyDown;

            var buttons = _buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };
            var ok = _ok = new Button { Content = "확인", IsDefault = true, MinWidth = 75 };
            ok.Click += (sender, args) => { DialogResult = true; };
            var cancel = new Button { Content = "취소", IsCancel = true, MinWidth = 75 };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);

            Grid.SetRow(label, 0);
            Grid.SetRow(_input, 1);
            Grid.SetRow(buttons, 2);
            root.Children.Add(label);
            root.Children.Add(_input);
            root.Children.Add(buttons);
            Content = root;

            Loaded += (sender, args) =>
            {
                _input.Focus();
                _input.SelectAll();
            };
        }

        /// <summary>확인 버튼 이름을 바꾼다.</summary>
        public void SetOkText(string text)
        {
            _ok.Content = text;
        }

        /// <summary>확인 앞에 다른 동작 버튼을 더한다. 누르면 <see cref="AlternateChosen"/> = true로 닫힌다(Enter는 확인).</summary>
        public void AddAlternateButton(string text, string toolTip = null)
        {
            var button = new Button { Content = text, MinWidth = 75, Margin = new Thickness(0, 0, 6, 0), ToolTip = toolTip };
            button.Click += (sender, args) =>
            {
                AlternateChosen = true;
                DialogResult = true;
            };
            _buttons.Children.Insert(0, button);
        }

        private void Input_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
                DialogResult = true;
        }
    }
}
