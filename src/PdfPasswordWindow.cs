using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Fanak
{
    internal sealed class PdfPasswordWindow : Window
    {
        private readonly RadioButton _remove = new RadioButton { Content = "암호 해제", IsChecked = true, GroupName = "mode" };
        private readonly RadioButton _set = new RadioButton { Content = "암호 설정", GroupName = "mode", Margin = new Thickness(18, 0, 0, 0) };
        private readonly PasswordBox _password = new PasswordBox();
        private readonly PasswordBox _again = new PasswordBox();
        private readonly StackPanel _againRow = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        private readonly TextBlock _hint = Ui.Hint("");
        private readonly Button _save;

        public PdfPasswordWindow(string[] files, Action<ConvertRequest> submit)
        {
            Title = "PDF 암호";
            Width = 420;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            Ui.Prepare(this);

            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(new TextBlock { Text = files.Length == 1 ? Path.GetFileName(files[0]) : files.Length + "개의 PDF 파일", Style = Ui.Find("Heading"), TextTrimming = TextTrimming.CharacterEllipsis });
            var mode = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 14) };
            mode.Children.Add(_remove);
            mode.Children.Add(_set);
            panel.Children.Add(mode);
            panel.Children.Add(Field("암호", _password));
            _againRow.Children.Add(Field("암호 확인", _again));
            panel.Children.Add(_againRow);
            _hint.Margin = new Thickness(0, 10, 0, 0);
            panel.Children.Add(_hint);

            StackPanel buttons = Ui.SaveCancelButtons(() =>
            {
                if (!Ready) return;
                submit(new ConvertRequest { Files = files, Format = Converter.PasswordAction, Password = _password.Password, SetPassword = _set.IsChecked == true });
                Close();
            }, Close);
            _save = (Button)buttons.Children[0];
            buttons.Margin = new Thickness(0, 18, 0, 0);
            panel.Children.Add(buttons);
            Content = panel;

            _remove.Checked += (s, e) => Refresh();
            _set.Checked += (s, e) => Refresh();
            _password.PasswordChanged += (s, e) => Refresh();
            _again.PasswordChanged += (s, e) => Refresh();
            Loaded += async (s, e) =>
            {
                // Offers what this file needs; the choice stays open in case the check is wrong.
                bool encrypted = await Task.Run(() => files.Any(PdfOperations.IsEncrypted));
                if (_password.Password.Length > 0) return;
                (encrypted ? _remove : _set).IsChecked = true;
                _password.Focus();
            };
            Refresh();
        }

        private bool Ready
        {
            get { return _password.Password.Length > 0 && (_set.IsChecked != true || _password.Password == _again.Password); }
        }

        private static UIElement Field(string label, PasswordBox box)
        {
            var field = new StackPanel();
            field.Children.Add(new TextBlock { Text = label, Style = Ui.Find("Hint"), Margin = new Thickness(0, 0, 0, 4) });
            field.Children.Add(box);
            return field;
        }

        private void Refresh()
        {
            bool set = _set.IsChecked == true;
            _againRow.Visibility = set ? Visibility.Visible : Visibility.Collapsed;
            _save.IsEnabled = Ready;
            bool mismatch = set && _again.Password.Length > 0 && _again.Password != _password.Password;
            _hint.Text = mismatch ? "두 암호가 다릅니다."
                : set ? "암호를 넣어야 열리는 사본을 만듭니다(AES-256). 암호를 잊으면 되살릴 수 없으며, 원본은 암호 없이 그대로 남습니다."
                : "이 PDF의 암호를 알고 있을 때 암호 없는 사본을 만듭니다. 원본은 그대로 둡니다.";
            if (mismatch) _hint.Foreground = Ui.ErrorBrush;
            else _hint.ClearValue(TextBlock.ForegroundProperty);
        }
    }
}
