using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Fanak
{
    internal sealed class SearchablePdfWindow : Window
    {
        private readonly ComboBox _languages = new ComboBox();
        private readonly TextBlock _status = Ui.Hint("인식 언어를 확인하는 중…");
        private readonly Button _save;

        public SearchablePdfWindow(string[] files, Action<ConvertRequest> submit)
        {
            Title = "검색 가능한 PDF";
            Width = 440;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            Ui.Prepare(this);

            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(new TextBlock { Text = files.Length == 1 ? Path.GetFileName(files[0]) : files.Length + "개의 PDF 파일", Style = Ui.Find("Heading"), TextTrimming = TextTrimming.CharacterEllipsis });
            TextBlock hint = Ui.Hint("스캔한 쪽의 글자를 읽어 보이지 않게 겹쳐 넣습니다. 보이는 모습은 그대로이고, 검색·선택·복사를 할 수 있게 됩니다. 이미 글자가 있는 쪽은 건드리지 않습니다.");
            hint.Margin = new Thickness(0, 4, 0, 14);
            panel.Children.Add(hint);
            panel.Children.Add(new TextBlock { Text = "문서의 언어", Style = Ui.Find("Hint"), Margin = new Thickness(0, 0, 0, 4) });
            panel.Children.Add(_languages);
            _status.Margin = new Thickness(0, 10, 0, 0);
            panel.Children.Add(_status);
            StackPanel buttons = Ui.SaveCancelButtons(() =>
            {
                var language = _languages.SelectedItem as OcrLanguageOption;
                if (language == null) return;
                submit(new ConvertRequest { Files = files, Format = Converter.SearchableAction, OcrLanguage = language.Tag });
                Close();
            }, Close);
            _save = (Button)buttons.Children[0];
            _save.IsEnabled = false;
            buttons.Margin = new Thickness(0, 18, 0, 0);
            panel.Children.Add(buttons);
            Content = panel;
            Loaded += LoadLanguages;
        }

        private async void LoadLanguages(object sender, RoutedEventArgs e)
        {
            Loaded -= LoadLanguages;
            try
            {
                OcrLanguageOption[] languages = await Task.Run(() => ImageOcr.Languages());
                _languages.ItemsSource = languages;
                if (languages.Length > 0) _languages.SelectedIndex = 0;
                _save.IsEnabled = languages.Length > 0;
                _status.Text = languages.Length == 0
                    ? "Windows에 글자 인식 언어가 없습니다. Windows 설정의 언어 항목에서 언어 팩을 설치해 주세요."
                    : "Windows에 설치된 언어만 나옵니다. 잘못 읽은 글자가 있을 수 있습니다.";
            }
            catch (Exception ex) { _status.Text = ex.Message; }
        }
    }
}
