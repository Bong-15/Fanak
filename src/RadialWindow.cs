using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using File = System.IO.File;

namespace Fanak
{
    // A click-free drop target. It stays almost fully transparent until a file drag actually enters it,
    // so a hotkey drag that is not a file drag (such as a selection box) shows nothing.
    internal sealed class RadialWindow : Window
    {
        private const double MenuSize = 392;
        private const double InnerRadius = 67;
        private const double OuterRadius = 176;
        private const double GapDegrees = .55;
        private const double GroupGapDegrees = .85;
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;

        private static readonly Brush ImageBrush = Frozen(Color.FromRgb(39, 49, 62));
        private static readonly Brush DocumentBrush = Frozen(Color.FromRgb(43, 55, 69));
        private static readonly Brush ToolBrush = Frozen(Color.FromRgb(48, 60, 73));
        private static readonly Brush HoverBrush = Frozen(Color.FromRgb(248, 166, 82));
        private static readonly Brush DisabledBrush = Frozen(Color.FromRgb(39, 49, 62));
        private static readonly Brush CenterBrush = Frozen(Color.FromRgb(20, 28, 38));
        private static readonly Brush TextBrush = Frozen(Color.FromRgb(245, 247, 250));
        private static readonly Brush SelectedTextBrush = Frozen(Color.FromRgb(23, 30, 40));
        private static readonly Brush RimBrush = Frozen(Color.FromRgb(73, 88, 103));
        private static readonly FontFamily MenuFont = new FontFamily("Segoe UI, Malgun Gothic");

        private readonly Canvas _menu;
        private readonly List<Path> _sectors = new List<Path>();
        private readonly List<TextBlock> _labels = new List<TextBlock>();
        private readonly TextBlock _centerText;
        private readonly Image _thumbnail = new Image { Width = 47, Height = 43, Stretch = Stretch.Uniform };
        private string[] _files;
        private List<string> _formats = new List<string>();
        private string _message;
        private int _selected = -1;

        public event Action<string[], string> FormatChosen;

        public RadialWindow()
        {
            Title = "Fanak 변환기";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Width = MenuSize;
            Height = MenuSize;
            AllowDrop = true;

            _menu = new Canvas { Width = MenuSize, Height = MenuSize, Opacity = 0, IsHitTestVisible = false };
            _centerText = new TextBlock
            {
                Width = InnerRadius * 2 - 20,
                Foreground = TextBrush,
                FontFamily = MenuFont,
                FontSize = 13,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };

            // Alpha 1 keeps the layered window hit-testable, which OLE needs to find a drop target.
            var root = new Grid { Background = Frozen(Color.FromArgb(1, 0, 0, 0)) };
            root.Children.Add(_menu);
            Content = root;

            DragEnter += OnDragEnter;
            DragOver += OnDragOver;
            Drop += OnDrop;
            SourceInitialized += (s, e) => ApplyWindowStyle();
        }

        private static Brush Frozen(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private void ApplyWindowStyle()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            int style = Native.GetWindowLong(hwnd, GWL_EXSTYLE);
            Native.SetWindowLong(hwnd, GWL_EXSTYLE, style | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        }

        public void ShowAtCursor()
        {
            IntPtr hwnd = new WindowInteropHelper(this).EnsureHandle();
            Native.POINT cursor;
            if (!Native.GetCursorPos(out cursor)) return;

            Point center = HwndSource.FromHwnd(hwnd).CompositionTarget.TransformFromDevice.Transform(new Point(cursor.X, cursor.Y));
            double maxLeft = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - MenuSize;
            double maxTop = SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - MenuSize;
            Left = Math.Max(SystemParameters.VirtualScreenLeft, Math.Min(center.X - MenuSize / 2, maxLeft));
            Top = Math.Max(SystemParameters.VirtualScreenTop, Math.Min(center.Y - MenuSize / 2, maxTop));
            Show();
        }

        public void Dismiss()
        {
            Hide();
            _menu.BeginAnimation(OpacityProperty, null);
            _menu.Opacity = 0;
            _files = null;
            _formats = new List<string>();
            _message = null;
            _selected = -1;
            _thumbnail.Source = null;
        }

        private void OnDragEnter(object sender, DragEventArgs e)
        {
            e.Handled = true;
            string[] files = ReadFiles(e.Data);
            if (files == null)
            {
                e.Effects = DragDropEffects.None;
                return;
            }

            if (_files == null)
            {
                _files = files;
                MenuPlan plan = Converter.Plan(files);
                _formats = plan.Formats;
                _message = plan.Message;
                BuildMenu();
                _menu.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(90)));
            }
            UpdateSelection(e);
        }

        private void OnDragOver(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (_files == null)
            {
                e.Effects = DragDropEffects.None;
                return;
            }
            UpdateSelection(e);
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (_files == null)
            {
                e.Effects = DragDropEffects.None;
                return;
            }
            UpdateSelection(e);

            string[] files = _files;
            string format = _selected >= 0 ? _formats[_selected] : null;
            Dismiss();

            var handler = FormatChosen;
            if (format != null && handler != null) handler(files, format);
        }

        private static string[] ReadFiles(IDataObject data)
        {
            if (!data.GetDataPresent(DataFormats.FileDrop)) return null;
            var paths = data.GetData(DataFormats.FileDrop) as string[];
            if (paths == null) return null;
            string[] files = paths.Where(File.Exists).ToArray();
            return files.Length > 0 ? files : null;
        }

        // Reports a copy, never a move: Explorer would delete the original after a move, and it must stay put.
        private void UpdateSelection(DragEventArgs e)
        {
            int selected = SectorAt(e.GetPosition(this));
            if (selected != _selected)
            {
                _selected = selected;
                for (int i = 0; i < _sectors.Count; i++)
                {
                    _sectors[i].Fill = i == _selected ? HoverBrush : RestBrush(_formats[i]);
                    _labels[i].Foreground = i == _selected ? SelectedTextBrush : TextBrush;
                }
                UpdateCenterText();
            }

            if (_selected < 0) e.Effects = DragDropEffects.None;
            else if ((e.AllowedEffects & DragDropEffects.Copy) != 0) e.Effects = DragDropEffects.Copy;
            else if ((e.AllowedEffects & DragDropEffects.Link) != 0) e.Effects = DragDropEffects.Link;
            else e.Effects = DragDropEffects.None;
        }

        private int SectorAt(Point position)
        {
            if (_formats.Count == 0) return -1;
            double dx = position.X - MenuSize / 2;
            double dy = position.Y - MenuSize / 2;
            double radius = Math.Sqrt(dx * dx + dy * dy);
            if (radius < InnerRadius || radius > OuterRadius + 15) return -1;

            double step = 360.0 / _formats.Count;
            double angle = (Math.Atan2(dy, dx) * 180 / Math.PI + 90 + 360) % 360;
            return (int)Math.Round(angle / step) % _formats.Count;
        }

        private enum MenuGroup { Image, Document, Tool }

        // Crop and DPI open a window instead of converting right away, so they form a group of their own.
        private static MenuGroup GroupOf(string format)
        {
            if (format == Converter.CropAction || format == Converter.DpiAction || format == Converter.SignatureAction || format == Converter.ImageToolsAction) return MenuGroup.Tool;
            return format == "PDF" || format == "MD" || format == "DOCX" || format == "HWP" || format == "XLSX" ||
                format == Converter.MergeAction || format == Converter.PageEditAction || format == Converter.CompressAction || format == Converter.PdfSignAction ? MenuGroup.Document : MenuGroup.Image;
        }

        private static Brush RestBrush(string format)
        {
            switch (GroupOf(format))
            {
                case MenuGroup.Tool: return ToolBrush;
                case MenuGroup.Document: return DocumentBrush;
                default: return ImageBrush;
            }
        }

        // The wider gap only falls where one group meets the next.
        private double GapBetween(int first, int second)
        {
            return GroupOf(_formats[first]) == GroupOf(_formats[second]) ? GapDegrees : GroupGapDegrees;
        }

        private void BuildMenu()
        {
            _menu.Children.Clear();
            _sectors.Clear();
            _labels.Clear();
            var center = new Point(MenuSize / 2, MenuSize / 2);
            var backing = new Ellipse { Width = (OuterRadius + 1) * 2, Height = (OuterRadius + 1) * 2, Fill = CenterBrush, Stroke = RimBrush, StrokeThickness = 1 };
            Canvas.SetLeft(backing, center.X - OuterRadius - 1);
            Canvas.SetTop(backing, center.Y - OuterRadius - 1);
            _menu.Children.Add(backing);

            if (_formats.Count == 0)
            {
                var ring = new Path
                {
                    Data = new CombinedGeometry(GeometryCombineMode.Exclude,
                        new EllipseGeometry(center, OuterRadius, OuterRadius),
                        new EllipseGeometry(center, InnerRadius, InnerRadius)),
                    Fill = DisabledBrush
                };
                _menu.Children.Add(ring);
            }

            double step = 360.0 / Math.Max(1, _formats.Count);
            for (int i = 0; i < _formats.Count; i++)
            {
                double middle = -90 + i * step;
                int previous = (i + _formats.Count - 1) % _formats.Count;
                int next = (i + 1) % _formats.Count;
                var sector = new Path
                {
                    Data = Sector(center, InnerRadius, OuterRadius, middle - step / 2 + GapBetween(previous, i), middle + step / 2 - GapBetween(i, next)),
                    Fill = RestBrush(_formats[i])
                };
                _sectors.Add(sector);
                _menu.Children.Add(sector);
            }

            for (int i = 0; i < _formats.Count; i++)
            {
                var label = new TextBlock
                {
                    Text = MenuLabel(_formats[i]),
                    Foreground = TextBrush,
                    FontFamily = MenuFont,
                    FontSize = _formats.Count > 12 ? 11.5 : _formats.Count > 9 ? 13 : 15,
                    FontWeight = FontWeights.SemiBold,
                    Width = Math.Min(85, 2 * ((InnerRadius + OuterRadius) / 2) * Math.Sin(Math.PI / _formats.Count) - 7),
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap
                };
                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Point spot = Polar(center, (InnerRadius + OuterRadius) / 2, -90 + i * step);
                Canvas.SetLeft(label, spot.X - label.DesiredSize.Width / 2);
                Canvas.SetTop(label, spot.Y - label.DesiredSize.Height / 2);
                _menu.Children.Add(label);
                _labels.Add(label);
            }

            _menu.Children.Add(new Ellipse
            {
                Width = (InnerRadius - 2) * 2,
                Height = (InnerRadius - 2) * 2,
                Fill = CenterBrush,
                Stroke = RimBrush, StrokeThickness = 1,
                Margin = new Thickness(center.X - InnerRadius + 2, center.Y - InnerRadius + 2, 0, 0)
            });
            _thumbnail.Source = null;
            if (_files != null && _files.Length == 1 && Converter.KindOf(_files[0]) == FileKind.Image)
            {
                try
                {
                    var bitmap = new BitmapImage(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.DecodePixelWidth = 100; bitmap.UriSource = new Uri(_files[0]); bitmap.EndInit(); bitmap.Freeze();
                    _thumbnail.Source = bitmap;
                }
                catch (Exception) { }
            }
            else if (_files != null && _files.Length == 1 && Converter.KindOf(_files[0]) == FileKind.Pdf)
            {
                string[] files = _files;
                Task.Run(() =>
                {
                    try
                    {
                        BitmapSource image = Converter.ReadPdfSignPreview(files[0], 1, CancellationToken.None).Image;
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (ReferenceEquals(_files, files)) { _thumbnail.Source = image; UpdateCenterText(); }
                        }));
                    }
                    catch (Exception) { }
                });
            }
            Canvas.SetLeft(_thumbnail, center.X - _thumbnail.Width / 2);
            Canvas.SetTop(_thumbnail, center.Y - 49);
            _menu.Children.Add(_thumbnail);
            _menu.Children.Add(_centerText);
            UpdateCenterText();
        }

        private void UpdateCenterText()
        {
            if (_message != null) _centerText.Text = _message;
            else if (_selected >= 0 && _formats[_selected] == Converter.CropAction) _centerText.Text = "이미지 자르기";
            else if (_selected >= 0 && _formats[_selected] == Converter.DpiAction) _centerText.Text = "DPI 설정";
            else if (_selected >= 0 && _formats[_selected] == Converter.MergeAction) _centerText.Text = "PDF 병합\n순서 지정";
            else if (_selected >= 0 && _formats[_selected] == Converter.PageEditAction) _centerText.Text = "PDF\n페이지 편집";
            else if (_selected >= 0 && _formats[_selected] == Converter.CompressAction) _centerText.Text = "PDF 압축";
            else if (_selected >= 0 && _formats[_selected] == Converter.SignatureAction) _centerText.Text = "서명 추출\n배경 제거";
            else if (_selected >= 0 && _formats[_selected] == Converter.PdfSignAction) _centerText.Text = "PDF 서명\n위치 · 크기";
            else if (_selected >= 0 && _formats[_selected] == Converter.ImageToolsAction) _centerText.Text = "이미지 도구\n크기 · OCR 등";
            else if (_selected >= 0) _centerText.Text = Converter.Description(_formats[_selected]);
            else if (_files != null && _files.Length > 1) _centerText.Text = _files.Length + "개 파일\n놓으면 취소";
            else if (_files != null) _centerText.Text = Shorten(System.IO.Path.GetFileName(_files[0])) + "\n놓으면 취소";

            _centerText.Measure(new Size(_centerText.Width, double.PositiveInfinity));
            Canvas.SetLeft(_centerText, (MenuSize - _centerText.Width) / 2);
            bool preview = _selected < 0 && _thumbnail.Source != null && _message == null;
            _thumbnail.Visibility = preview ? Visibility.Visible : Visibility.Collapsed;
            Canvas.SetTop(_centerText, (MenuSize - _centerText.DesiredSize.Height) / 2 + (preview ? 24 : 0));
        }

        private static string Shorten(string name)
        {
            return name.Length <= 16 ? name : name.Substring(0, 15) + "…";
        }

        private static string MenuLabel(string action)
        {
            switch (action)
            {
                case Converter.PageEditAction: return "페이지\n편집";
                case "PDFSPLIT": return "페이지\n분할";
                case "BACKGROUND": return "AI\n배경 제거";
                case Converter.ImageToolsAction: return "이미지\n도구";
                default: return Converter.Label(action);
            }
        }

        private static Point Polar(Point center, double radius, double degrees)
        {
            double radians = degrees * Math.PI / 180;
            return new Point(center.X + radius * Math.Cos(radians), center.Y + radius * Math.Sin(radians));
        }

        private static Geometry Sector(Point center, double inner, double outer, double from, double to)
        {
            bool large = to - from > 180;
            var figure = new PathFigure { StartPoint = Polar(center, inner, from), IsClosed = true };
            figure.Segments.Add(new LineSegment(Polar(center, outer, from), true));
            figure.Segments.Add(new ArcSegment(Polar(center, outer, to), new Size(outer, outer), 0, large, SweepDirection.Clockwise, true));
            figure.Segments.Add(new LineSegment(Polar(center, inner, to), true));
            figure.Segments.Add(new ArcSegment(Polar(center, inner, from), new Size(inner, inner), 0, large, SweepDirection.Counterclockwise, true));
            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            return geometry;
        }
    }
}
