using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace Fanak
{
    internal sealed class ImageToolsWindow : Window
    {
        public ImageToolsWindow(string[] files, Action<string> choose)
        {
            Title = "이미지 도구";
            Width = 410;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            Ui.Prepare(this);
            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(Ui.Heading(files.Length == 1 ? Path.GetFileName(files[0]) : files.Length + "개의 이미지"));
            AddTool(panel, "이미지 크기 조절", "가로·세로 픽셀과 비율 지정", Converter.ResizeAction, choose);
            AddTool(panel, "이미지 압축", "JPEG 품질 또는 목표 용량 지정", Converter.ImageCompressAction, choose);
            AddTool(panel, "텍스트 인식 (OCR)", "이미지의 글자를 추출해 TXT로 저장", Converter.OcrAction, choose);
            if (files.Length > 1) AddTool(panel, "이미지 병합", "가로·세로·격자 배치 및 패널 표시", Converter.ImageMergeAction, choose);
            var cancel = new Button { Content = "취소", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            cancel.Click += (s, e) => Close();
            panel.Children.Add(cancel);
            Content = panel;
        }

        private void AddTool(StackPanel panel, string label, string description, string action, Action<string> choose)
        {
            var button = new Button { Content = label, HorizontalContentAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
            button.Click += (s, e) => { Close(); choose(action); };
            panel.Children.Add(button);
            panel.Children.Add(Ui.Hint(description));
        }
    }

    internal sealed class ImageResizeWindow : Window
    {
        private readonly string[] _files;
        private readonly BitmapSource _image;
        private readonly TextBox _width = new TextBox { Width = 105, Padding = new Thickness(6) };
        private readonly TextBox _height = new TextBox { Width = 105, Padding = new Thickness(6) };
        private readonly CheckBox _ratio = new CheckBox { Content = "가로·세로 비율 유지", IsChecked = true, Margin = new Thickness(0, 12, 0, 0) };
        private readonly ComboBox _format;
        private readonly TextBlock _hint = Ui.Hint("");
        private readonly Button _save;
        private bool _updating;

        public ImageResizeWindow(string[] files, BitmapSource image, Action<ConvertRequest> submit)
        {
            _files = files;
            _image = image;
            Title = "이미지 크기 조절";
            Width = 460;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            Ui.Prepare(this);
            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(Ui.Heading(files.Length == 1 ? Path.GetFileName(files[0]) : files.Length + "개의 이미지"));
            panel.Children.Add(Ui.Hint((files.Length == 1 ? "원본 " : "첫 이미지 ") + image.PixelWidth + " × " + image.PixelHeight + " px"));
            _width.Text = image.PixelWidth.ToString(CultureInfo.InvariantCulture);
            _height.Text = image.PixelHeight.ToString(CultureInfo.InvariantCulture);
            _format = Ui.FormatBox(true);
            _format.Items.Add("BMP"); _format.Items.Add("GIF");
            var row = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
            row.Children.Add(Ui.Labeled("가로 (px)", _width));
            row.Children.Add(Ui.Labeled("세로 (px)", _height));
            row.Children.Add(Ui.Labeled("저장 형식", _format));
            panel.Children.Add(row);
            panel.Children.Add(_ratio);
            _hint.Margin = new Thickness(0, 8, 0, 0);
            panel.Children.Add(_hint);
            var buttons = Ui.SaveCancelButtons(() =>
            {
                ImageResizeOptions options;
                if (!TryOptions(out options)) return;
                submit(new ConvertRequest { Files = files, Format = Converter.ResizeAction, ImageResize = options });
                Close();
            }, Close);
            _save = (Button)buttons.Children[0];
            buttons.Margin = new Thickness(0, 14, 0, 0);
            panel.Children.Add(buttons);
            Content = panel;
            _width.TextChanged += (s, e) => UpdateSize(true);
            _height.TextChanged += (s, e) => UpdateSize(false);
            _ratio.Checked += (s, e) => UpdateSize(true);
            _ratio.Unchecked += (s, e) => UpdateSize(true);
            UpdateSize(true);
        }

        private void UpdateSize(bool fromWidth)
        {
            if (_updating) return;
            if (_files.Length == 1 && _ratio.IsChecked == true)
            {
                int dimension;
                if (int.TryParse(fromWidth ? _width.Text : _height.Text, out dimension) && dimension > 0)
                {
                    double other = fromWidth ? dimension * (double)_image.PixelHeight / _image.PixelWidth : dimension * (double)_image.PixelWidth / _image.PixelHeight;
                    if (other <= int.MaxValue)
                    {
                        _updating = true;
                        (fromWidth ? _height : _width).Text = Math.Max(1, (int)Math.Round(other)).ToString(CultureInfo.InvariantCulture);
                        _updating = false;
                    }
                }
            }
            ImageResizeOptions options;
            _save.IsEnabled = TryOptions(out options);
            if (_save.IsEnabled)
            {
                var size = ImageProcessing.Fit(_image.PixelWidth, _image.PixelHeight, options.Width, options.Height, options.KeepAspect);
                _hint.Text = (_files.Length == 1 ? "결과 " : "첫 이미지 결과 ") + size.Width + " × " + size.Height + " px. " +
                    (_files.Length > 1 && options.KeepAspect ? "각 이미지가 지정한 범위 안에 맞춰집니다." : "원본 DPI를 유지합니다(지원 형식). ");
            }
            else _hint.Text = "유효한 가로·세로 픽셀 수를 입력해 주세요(총 1억 픽셀 이하).";
        }

        private bool TryOptions(out ImageResizeOptions options)
        {
            options = null;
            int width, height;
            if (!int.TryParse(_width.Text, out width) || !int.TryParse(_height.Text, out height) || width < 1 || height < 1) return false;
            try { ImageProcessing.Fit(_image.PixelWidth, _image.PixelHeight, width, height, _ratio.IsChecked == true); }
            catch (ArgumentException) { return false; }
            options = new ImageResizeOptions { Width = width, Height = height, KeepAspect = _ratio.IsChecked == true, Format = Ui.SelectedFormat(_format) };
            return true;
        }
    }

    internal sealed class ImageCompressWindow : Window
    {
        private readonly ComboBox _format = new ComboBox { Width = 200, Margin = new Thickness(0, 5, 0, 12) };
        private readonly RadioButton _qualityMode = new RadioButton { Content = "품질 지정 / 무손실", IsChecked = true, Margin = new Thickness(0, 0, 0, 5) };
        private readonly RadioButton _targetMode = new RadioButton { Content = "목표 파일 용량", Margin = new Thickness(0, 5, 0, 5) };
        private readonly Slider _quality = new Slider { Minimum = 1, Maximum = 100, Value = 85, TickFrequency = 1, IsSnapToTickEnabled = true, Width = 200 };
        private readonly TextBox _target = new TextBox { Text = "500", Width = 105, Padding = new Thickness(6) };
        private readonly TextBlock _qualityText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        private readonly TextBlock _hint = Ui.Hint("");
        private readonly Button _save;

        public ImageCompressWindow(string[] files, Action<ConvertRequest> submit)
        {
            Title = "이미지 압축";
            Width = 460;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            Ui.Prepare(this);
            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(Ui.Heading(files.Length == 1 ? Path.GetFileName(files[0]) : files.Length + "개의 이미지"));
            panel.Children.Add(Ui.Hint("원본 크기: " + PdfCompressWindow.FormatSize(files.Where(File.Exists).Sum(f => new FileInfo(f).Length))));
            panel.Children.Add(Ui.Hint("저장 형식"));
            _format.Items.Add("JPEG (용량 우선)");
            _format.Items.Add("PNG (투명도 유지)");
            _format.SelectedIndex = 0;
            panel.Children.Add(_format);
            panel.Children.Add(_qualityMode);
            panel.Children.Add(_targetMode);
            var qualityRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            qualityRow.Children.Add(_quality);
            qualityRow.Children.Add(_qualityText);
            panel.Children.Add(qualityRow);
            var targetRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            targetRow.Children.Add(_target);
            targetRow.Children.Add(new TextBlock { Text = "KB (파일마다)", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
            panel.Children.Add(targetRow);
            _hint.Margin = new Thickness(0, 10, 0, 0);
            panel.Children.Add(_hint);
            var buttons = Ui.SaveCancelButtons(() =>
            {
                ImageCompressOptions options;
                if (!TryOptions(out options)) return;
                submit(new ConvertRequest { Files = files, Format = Converter.ImageCompressAction, ImageCompress = options });
                Close();
            }, Close);
            _save = (Button)buttons.Children[0];
            _save.Content = "압축";
            buttons.Margin = new Thickness(0, 14, 0, 0);
            panel.Children.Add(buttons);
            Content = panel;
            _format.SelectionChanged += (s, e) => UpdateControls();
            _qualityMode.Checked += (s, e) => UpdateControls();
            _targetMode.Checked += (s, e) => UpdateControls();
            _quality.ValueChanged += (s, e) => UpdateControls();
            _target.TextChanged += (s, e) => UpdateControls();
            UpdateControls();
        }

        private void UpdateControls()
        {
            bool jpeg = _format.SelectedIndex == 0;
            bool target = _targetMode.IsChecked == true;
            _quality.IsEnabled = jpeg;
            _target.IsEnabled = target;
            _qualityText.Text = jpeg ? (target ? "최대 품질 " : "품질 ") + (int)_quality.Value : "PNG 무손실";
            ImageCompressOptions options;
            _save.IsEnabled = TryOptions(out options);
            _hint.Text = (jpeg ? "JPEG는 투명 배경을 흰색으로 저장합니다. " : "PNG는 이미지 투명도를 유지합니다. ") +
                (target ? "목표 용량이 작으면 필요한 만큼 해상도를 줄입니다." : "이미지의 픽셀 크기를 유지합니다.");
            if (!_save.IsEnabled) _hint.Text += " 목표 용량을 1 KB 이상으로 입력해 주세요.";
        }

        private bool TryOptions(out ImageCompressOptions options)
        {
            options = new ImageCompressOptions { Format = _format.SelectedIndex == 0 ? "JPG" : "PNG", Quality = (int)_quality.Value };
            if (_targetMode.IsChecked != true) return true;
            long target;
            if (!long.TryParse(_target.Text, out target) || target < 1 || target > long.MaxValue / 1024) return false;
            options.TargetKb = target;
            return true;
        }
    }

    internal sealed class ImageOcrWindow : Window
    {
        private readonly string[] _files;
        private readonly Action<ConvertRequest> _submit;
        private readonly ComboBox _languages = new ComboBox { MinWidth = 240, Margin = new Thickness(0, 5, 0, 10) };
        private readonly TextBox _text = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 240, Margin = new Thickness(0, 0, 0, 10) };
        private readonly TextBlock _status = Ui.Hint("OCR 언어를 확인하는 중…");
        private readonly Button _recognize = new Button { Content = "텍스트 인식" };
        private readonly Button _copy = new Button { Content = "복사", Margin = new Thickness(6, 0, 0, 0) };
        private readonly Button _save = new Button { Content = "TXT 저장", Margin = new Thickness(6, 0, 0, 0) };
        private readonly CancellationTokenSource _cancel = new CancellationTokenSource();
        private bool _busy, _closed;

        public ImageOcrWindow(string[] files, Action<ConvertRequest> submit)
        {
            _files = files;
            _submit = submit;
            Title = "텍스트 인식 (OCR)";
            Width = 550;
            SizeToContent = SizeToContent.Height;
            MinHeight = 300;
            Ui.Prepare(this);
            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(Ui.Heading(files.Length == 1 ? Path.GetFileName(files[0]) : files.Length + "개의 이미지"));
            panel.Children.Add(Ui.Hint("인식 언어 (Windows에 설치된 언어)"));
            panel.Children.Add(_languages);
            if (files.Length == 1) panel.Children.Add(_text);
            else panel.Children.Add(Ui.Hint("선택한 이미지를 각각 TXT 파일로 저장합니다."));
            panel.Children.Add(_status);
            var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            _recognize.Style = Ui.Find("PrimaryButton");
            buttons.Children.Add(_recognize);
            if (files.Length == 1) { buttons.Children.Add(_copy); buttons.Children.Add(_save); }
            else _recognize.Content = "TXT 추출";
            var cancel = new Button { Content = "닫기", IsCancel = true, Margin = new Thickness(6, 0, 0, 0) };
            cancel.Click += (s, e) => Close();
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            Content = panel;
            _recognize.Click += (s, e) => Recognize();
            _copy.Click += (s, e) => { try { Clipboard.SetText(_text.Text); _status.Text = "텍스트를 복사했습니다."; } catch (Exception ex) { _status.Text = ex.Message; } };
            _save.Click += (s, e) => { _submit(new ConvertRequest { Files = _files, Format = Converter.OcrAction, OcrText = _text.Text }); Close(); };
            _text.TextChanged += (s, e) => UpdateControls();
            _languages.SelectionChanged += (s, e) => UpdateControls();
            Loaded += LoadLanguages;
            Closed += (s, e) => { _closed = true; _cancel.Cancel(); if (!_busy) _cancel.Dispose(); };
            UpdateControls();
        }

        private async void LoadLanguages(object sender, RoutedEventArgs e)
        {
            Loaded -= LoadLanguages;
            _busy = true;
            UpdateControls();
            try
            {
                OcrLanguageOption[] languages = await Task.Run(() => ImageOcr.Languages());
                if (_closed) return;
                _languages.ItemsSource = languages;
                if (languages.Length > 0) _languages.SelectedIndex = 0;
                _status.Text = languages.Length == 0 ? "Windows OCR 언어가 설치되어 있지 않습니다." : "인식할 언어를 선택하세요.";
            }
            catch (Exception ex) { if (!_closed) _status.Text = ex.Message; }
            finally { FinishBusy(); }
        }

        private async void Recognize()
        {
            var language = _languages.SelectedItem as OcrLanguageOption;
            if (language == null || _busy) return;
            if (_files.Length > 1)
            {
                _submit(new ConvertRequest { Files = _files, Format = Converter.OcrAction, OcrLanguage = language.Tag });
                Close();
                return;
            }
            _busy = true;
            _status.Text = "글자를 인식하는 중…";
            _text.Clear();
            UpdateControls();
            try
            {
                string result = await Task.Run(() => ImageOcr.Recognize(_files[0], language.Tag, _cancel.Token));
                if (_closed) return;
                _text.Text = result;
                _status.Text = string.IsNullOrWhiteSpace(result) ? "인식된 텍스트가 없습니다." : "텍스트를 확인하고 수정한 뒤 복사 또는 저장하세요.";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!_closed) _status.Text = "OCR 실패: " + ex.Message; }
            finally { FinishBusy(); }
        }

        private void FinishBusy()
        {
            _busy = false;
            if (_closed) _cancel.Dispose();
            else UpdateControls();
        }

        private void UpdateControls()
        {
            _languages.IsEnabled = !_busy;
            _recognize.IsEnabled = !_busy && _languages.SelectedItem != null;
            _copy.IsEnabled = _save.IsEnabled = !_busy && !string.IsNullOrWhiteSpace(_text.Text);
        }
    }
}
