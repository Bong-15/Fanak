using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fanak
{
    internal sealed class SignatureWindow : Window
    {
        private readonly BitmapSource _sample;
        private readonly Image _preview = new Image { Stretch = Stretch.Uniform };
        private readonly Slider _threshold = new Slider { Minimum = 100, Maximum = 255, Value = 220, TickFrequency = 1, IsSnapToTickEnabled = true, Margin = new Thickness(0, 4, 0, 4) };
        private readonly TextBlock _value = new TextBlock { FontWeight = FontWeights.SemiBold };
        private readonly CheckBox _trim = new CheckBox { Content = "투명 여백 자동 자르기", IsChecked = true, Margin = new Thickness(0, 12, 0, 0) };
        private readonly TextBlock _emptyHint = new TextBlock { Text = "서명 영역을 찾지 못했습니다. 흰색 기준을 높여 보세요.", Foreground = Ui.ErrorBrush, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
        private readonly Button _save;

        public SignatureWindow(string file, BitmapSource image, Action<ConvertRequest> submit)
        {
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
            var buttons = Ui.SaveCancelButtons(() =>
            {
                if (_preview.Source == null) return;
                submit(new ConvertRequest { Files = new[] { file }, Format = Converter.SignatureAction, SignatureThreshold = (int)_threshold.Value, TrimSignature = _trim.IsChecked == true });
                Close();
            }, Close);
            _save = (Button)buttons.Children[0];
            buttons.Margin = new Thickness(0, 14, 0, 0);
            bottom.Children.Add(buttons);
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(bottom);

            var comparison = new Grid();
            comparison.ColumnDefinitions.Add(new ColumnDefinition());
            comparison.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            comparison.ColumnDefinitions.Add(new ColumnDefinition());
            comparison.Children.Add(PreviewPanel("원본", new Image { Source = _sample, Stretch = Stretch.Uniform }, Brushes.White));
            var result = PreviewPanel("투명 배경 미리보기", _preview, Checkerboard());
            Grid.SetColumn(result, 2);
            comparison.Children.Add(result);
            root.Children.Add(comparison);
            Content = root;

            _threshold.ValueChanged += (s, e) => UpdatePreview();
            _trim.Checked += (s, e) => UpdatePreview();
            _trim.Unchecked += (s, e) => UpdatePreview();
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

        private static Brush Checkerboard()
        {
            var drawing = new DrawingGroup();
            drawing.Children.Add(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, 20, 20))));
            drawing.Children.Add(new GeometryDrawing(Brushes.LightGray, null, new RectangleGeometry(new Rect(0, 0, 10, 10))));
            drawing.Children.Add(new GeometryDrawing(Brushes.LightGray, null, new RectangleGeometry(new Rect(10, 10, 10, 10))));
            var brush = new DrawingBrush(drawing) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 20, 20) };
            brush.Freeze();
            return brush;
        }

        private void UpdatePreview()
        {
            _value.Text = ((int)_threshold.Value).ToString();
            _preview.Source = SignatureImage.RemoveBackground(_sample, (int)_threshold.Value, _trim.IsChecked == true, CancellationToken.None);
            _save.IsEnabled = _preview.Source != null;
            _emptyHint.Visibility = _save.IsEnabled ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
