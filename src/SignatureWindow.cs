using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fanak
{
    internal sealed class SignatureWindow : Window
    {
        private readonly string _file;
        private readonly BitmapSource _original;
        private readonly SignatureLibrary _library;
        private readonly BitmapSource _sample;
        private readonly Image _preview = new Image { Stretch = Stretch.Uniform };
        private readonly Slider _threshold = new Slider { Minimum = 100, Maximum = 255, Value = 220, TickFrequency = 1, IsSnapToTickEnabled = true, Margin = new Thickness(0, 4, 0, 4) };
        private readonly TextBlock _value = new TextBlock { FontWeight = FontWeights.SemiBold };
        private readonly CheckBox _trim = new CheckBox { Content = "투명 여백 자동 자르기", IsChecked = true, Margin = new Thickness(0, 12, 0, 0) };
        private readonly TextBlock _emptyHint = new TextBlock { Text = "서명 영역을 찾지 못했습니다. 흰색 기준을 높여 보세요.", Foreground = Ui.ErrorBrush, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
        private readonly Button _save;
        private readonly Button _register = new Button { Content = "보관함에 등록", Margin = new Thickness(8, 0, 0, 0) };
        private readonly TextBlock _feedback = Ui.Hint("");
        private readonly CancellationTokenSource _registerCancel = new CancellationTokenSource();
        private bool _registering, _closed;

        public SignatureWindow(string file, BitmapSource image, Action<ConvertRequest> submit)
            : this(file, image, submit, SignatureLibrary.Default) { }

        internal SignatureWindow(string file, BitmapSource image, Action<ConvertRequest> submit, SignatureLibrary library)
        {
            _file = file;
            _original = image;
            _library = library;
            Title = "서명 추출";
            Width = 750;
            Height = 570;
            MinWidth = 550;
            MinHeight = 460;
            Ui.Prepare(this);

            double scale = Math.Min(1, 650.0 / Math.Max(image.PixelWidth, image.PixelHeight));
            _sample = scale < 1 ? new TransformedBitmap(image, new ScaleTransform(scale, scale)) : image;
            if (_sample.CanFreeze) _sample.Freeze();

            var root = new DockPanel { Margin = new Thickness(20) };
            var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            heading.Children.Add(Ui.Heading(Path.GetFileName(file)));
            heading.Children.Add(Ui.Hint("종이 배경을 투명하게 만들어 서명만 PNG 파일로 저장합니다."));
            DockPanel.SetDock(heading, Dock.Top);
            root.Children.Add(heading);

            var bottom = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
            var label = new DockPanel();
            label.Children.Add(new TextBlock { Text = "흰색 기준" });
            DockPanel.SetDock(_value, Dock.Right);
            label.Children.Insert(0, _value);
            bottom.Children.Add(label);
            bottom.Children.Add(_threshold);
            bottom.Children.Add(Ui.Hint("값을 낮추면 종이의 회색 그림자가 더 많이 제거됩니다. 서명이 옅어지면 값을 높이세요."));
            bottom.Children.Add(_trim);
            bottom.Children.Add(_emptyHint);
            _feedback.Margin = new Thickness(0, 6, 0, 0);
            bottom.Children.Add(_feedback);
            var buttons = Ui.SaveCancelButtons(() =>
            {
                if (_preview.Source == null) return;
                submit(new ConvertRequest { Files = new[] { file }, Format = Converter.SignatureAction, SignatureThreshold = (int)_threshold.Value, TrimSignature = _trim.IsChecked == true });
                Close();
            }, Close);
            _save = (Button)buttons.Children[0];
            buttons.Children.Insert(1, _register);
            buttons.Margin = new Thickness(0, 14, 0, 0);
            bottom.Children.Add(buttons);
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(bottom);

            var comparison = new Grid();
            comparison.ColumnDefinitions.Add(new ColumnDefinition());
            comparison.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            comparison.ColumnDefinitions.Add(new ColumnDefinition());
            comparison.Children.Add(PreviewPanel("원본", new Image { Source = _sample, Stretch = Stretch.Uniform }, Brushes.White));
            var result = PreviewPanel("투명 배경 미리보기", _preview, Ui.Checkerboard());
            Grid.SetColumn(result, 2);
            comparison.Children.Add(result);
            root.Children.Add(comparison);
            Content = root;

            _threshold.ValueChanged += (s, e) => UpdatePreview();
            _trim.Checked += (s, e) => UpdatePreview();
            _trim.Unchecked += (s, e) => UpdatePreview();
            _register.Click += (s, e) => RegisterExtracted();
            Closed += (s, e) => { _closed = true; _registerCancel.Cancel(); if (!_registering) _registerCancel.Dispose(); };
            UpdatePreview();
        }

        private static UIElement PreviewPanel(string title, Image image, Brush background)
        {
            var panel = new DockPanel();
            var label = Ui.Heading(title);
            label.Margin = new Thickness(0, 0, 0, 6);
            DockPanel.SetDock(label, Dock.Top);
            panel.Children.Add(label);
            panel.Children.Add(new Border { BorderThickness = new Thickness(1), BorderBrush = Brushes.LightGray, Background = background, Padding = new Thickness(6), Child = image });
            return panel;
        }

        private void UpdatePreview()
        {
            _value.Text = ((int)_threshold.Value).ToString();
            _preview.Source = SignatureImage.RemoveBackground(_sample, (int)_threshold.Value, _trim.IsChecked == true, CancellationToken.None);
            _feedback.Text = "";
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            _save.IsEnabled = _register.IsEnabled = _preview.Source != null && !_registering;
            _threshold.IsEnabled = _trim.IsEnabled = !_registering;
            _emptyHint.Visibility = _preview.Source != null ? Visibility.Collapsed : Visibility.Visible;
        }

        private async void RegisterExtracted()
        {
            if (_registering || _preview.Source == null) return;
            _registering = true;
            UpdateButtons();
            int threshold = (int)_threshold.Value;
            bool trim = _trim.IsChecked == true;
            _feedback.Text = "서명 준비 중…";
            try
            {
                BitmapSource image = await Task.Run(() => SignatureImage.RemoveBackground(_original, threshold, trim, _registerCancel.Token));
                if (_closed) return;
                if (image == null) throw new InvalidOperationException("서명 영역을 찾지 못했습니다.");
                RegisteredSignature entry = SignatureNameDialog.Register(this, _library, Path.GetFileNameWithoutExtension(_file), image);
                _feedback.Text = entry == null ? "" : "‘" + entry.Name + "’ 서명을 등록했습니다.";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!_closed) _feedback.Text = ex.Message; }
            finally
            {
                _registering = false;
                if (_closed) _registerCancel.Dispose();
                else UpdateButtons();
            }
        }
    }
}
