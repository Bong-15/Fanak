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
    internal sealed class BackgroundWindow : Window
    {
        private BitmapSource _image;
        private readonly Image _preview = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(12) };
        private readonly CheckBox _trim = new CheckBox { Content = "투명 여백 자동 자르기", IsChecked = true, Margin = new Thickness(8) };
        private readonly TextBlock _status = new TextBlock { Text = "AI 피사체 분석 중…", Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap };
        private readonly Button _save = new Button { Content = "PNG 저장", IsEnabled = false, MinWidth = 95, Margin = new Thickness(8) };
        private readonly CancellationTokenSource _cancel = new CancellationTokenSource();

        public BackgroundWindow(string source, Action<ConvertRequest> submit)
        {
            Title = "AI 배경 제거";
            Width = 640; Height = 560; MinWidth = 400; MinHeight = 320;
            Ui.Prepare(this);
            _save.Style = Ui.Find("PrimaryButton");
            _trim.VerticalAlignment = VerticalAlignment.Center;
            var root = new DockPanel { Margin = new Thickness(12) };
            var controls = new StackPanel { Orientation = Orientation.Horizontal };
            controls.Children.Add(_trim); controls.Children.Add(_save);
            DockPanel.SetDock(_status, Dock.Top); root.Children.Add(_status);
            DockPanel.SetDock(controls, Dock.Bottom); root.Children.Add(controls);
            root.Children.Add(new Border { Background = new SolidColorBrush(Color.FromRgb(218, 223, 228)), Child = _preview });
            Content = root;
            _trim.Checked += (s, e) => Refresh(); _trim.Unchecked += (s, e) => Refresh();
            _save.Click += (s, e) => { submit(new ConvertRequest { Files = new[] { source }, Format = "BACKGROUND", BackgroundBitmap = _preview.Source as BitmapSource }); Close(); };
            // Stopping the engine waits for taskkill, which must not freeze the closing window.
            Closed += (s, e) => Task.Run(() => _cancel.Cancel());
            Loaded += async (s, e) =>
            {
                string temp = Path.Combine(Path.GetTempPath(), "fanak-" + Guid.NewGuid().ToString("N") + ".png");
                try
                {
                    await Task.Run(() => AdvancedOperations.Run(source, "BACKGROUND", new ConvertRequest { Cancel = _cancel.Token }, temp));
                    if (_cancel.IsCancellationRequested) return;
                    var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad;
                    image.UriSource = new Uri(temp); image.EndInit(); image.Freeze();
                    _image = image; Refresh(); _save.IsEnabled = true;
                }
                catch (Exception ex) { if (!_cancel.IsCancellationRequested) _status.Text = ex.Message; }
                finally { Converter.TryDelete(temp); }
            };
        }

        private void Refresh()
        {
            if (_image == null) return;
            BitmapSource result = _image;
            if (_trim.IsChecked == true)
            {
                var pixels = new FormatConvertedBitmap(_image, PixelFormats.Bgra32, null, 0);
                int width = pixels.PixelWidth, height = pixels.PixelHeight, stride = checked(width * 4);
                var data = new byte[checked(stride * height)]; pixels.CopyPixels(data, stride, 0);
                int left = width, top = height, right = -1, bottom = -1;
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                        if (data[y * stride + x * 4 + 3] != 0)
                        { left = Math.Min(left, x); top = Math.Min(top, y); right = Math.Max(right, x); bottom = Math.Max(bottom, y); }
                if (right >= left && bottom >= top) result = new CroppedBitmap(_image, new Int32Rect(left, top, right - left + 1, bottom - top + 1));
            }
            result.Freeze(); _preview.Source = result;
            _status.Text = "투명 PNG · " + result.PixelWidth + " × " + result.PixelHeight + " px";
        }
    }
}
