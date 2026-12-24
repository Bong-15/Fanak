using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using File = System.IO.File;

namespace Fanak
{
    // A click-free drop target. It stays almost fully transparent until a file drag actually enters it,
    // so a hotkey drag that is not a file drag (such as a selection box) shows nothing.
    internal sealed class RadialWindow : Window
    {
        private const double MenuSize = 440;
        private const double CenterRadius = 78;
        private const double InnerRadius = 88;
        private const double OuterRadius = 190;
        private const double SelectedRadius = 204;
        // A drop a little outside the ring still counts.
        private const double ReachRadius = 218;
        private const double CornerRadius = 7;
        // The empty space on each side between the formats and the tools.
        private const double GroupGapDegrees = 10;
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;

        private static readonly Brush PieceBrush = Brushes.White;
        private static readonly Brush HoverBrush = Frozen(Color.FromRgb(0x1F, 0x4E, 0x79));
        private static readonly Brush DividerBrush = Frozen(Color.FromRgb(0xDC, 0xE3, 0xEC));
        private static readonly Brush TextBrush = Frozen(Color.FromRgb(0x1B, 0x26, 0x36));
        private static readonly Brush IconBrush = Frozen(Color.FromRgb(0x41, 0x64, 0x8A));
        private static readonly Brush HintBrush = Frozen(Color.FromRgb(0x59, 0x68, 0x7A));
        private static readonly FontFamily MenuFont = new FontFamily("Segoe UI, Malgun Gothic");

        private readonly Canvas _menu;
        private readonly List<Label> _labels = new List<Label>();
        private readonly List<Divider> _dividers = new List<Divider>();
        private readonly Path _highlight = new Path { Fill = HoverBrush, Stroke = HoverBrush, StrokeThickness = CornerRadius * 2, StrokeLineJoin = PenLineJoin.Round, Visibility = Visibility.Collapsed };
        private readonly TextBlock _centerText;
        private readonly Image _fox = new Image { Source = Theme.LargeIcon, Stretch = Stretch.Uniform };
        private string[] _files;
        private List<string> _formats = new List<string>();
        private string _message;
        private int _skipped;
        private int _selected = -1;

        // Formats come first in _formats, then the tools; each group is drawn as one piece.
        private int _formatCount;
        private double _step, _start, _groupGap;

        private sealed class Label
        {
            public StackPanel Panel;
            public TextBlock Icon, Text;
            public TranslateTransform Shift;
            public double Angle;
        }

        private sealed class Divider
        {
            public Line Line;
            public int Before, After;
        }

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
                Width = CenterRadius * 2 - 24,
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
            _skipped = 0;
            _selected = -1;
        }

        private void OnDragEnter(object sender, DragEventArgs e)
        {
            e.Handled = true;
            int skipped;
            string[] files = ReadFiles(e.Data, out skipped);
            if (files == null)
            {
                e.Effects = DragDropEffects.None;
                return;
            }

            if (_files == null)
            {
                _files = files;
                _skipped = skipped;
                MenuPlan plan = files.Length == 0 ? new MenuPlan { Message = "폴더 대신\n파일을 끌어 주세요" } : Converter.Plan(files);
                _formats = plan.Sectors;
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

        // Empty when only folders came along, and null when this is not a file drag at all.
        private static string[] ReadFiles(IDataObject data, out int skipped)
        {
            skipped = 0;
            if (!data.GetDataPresent(DataFormats.FileDrop)) return null;
            var paths = data.GetData(DataFormats.FileDrop) as string[];
            if (paths == null) return null;
            string[] files = paths.Where(File.Exists).ToArray();
            skipped = paths.Length - files.Length;
            return paths.Length > 0 ? files : null;
        }

        // Reports a copy, never a move: Explorer would delete the original after a move, and it must stay put.
        private void UpdateSelection(DragEventArgs e)
        {
            Select(SectorAt(e.GetPosition(this)));
            if (_selected < 0) e.Effects = DragDropEffects.None;
            else if ((e.AllowedEffects & DragDropEffects.Copy) != 0) e.Effects = DragDropEffects.Copy;
            else if ((e.AllowedEffects & DragDropEffects.Link) != 0) e.Effects = DragDropEffects.Link;
            else e.Effects = DragDropEffects.None;
        }

        private void Select(int selected)
        {
            if (selected == _selected) return;
            _selected = selected;
            ShowSelection();
        }

        private void ShowSelection()
        {
            var center = new Point(MenuSize / 2, MenuSize / 2);
            _highlight.Visibility = _selected >= 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_selected >= 0) _highlight.Data = Piece(center, SelectedRadius, From(_selected), From(_selected) + _step);
            for (int i = 0; i < _labels.Count; i++)
            {
                Label label = _labels[i];
                bool on = i == _selected;
                label.Text.Foreground = on ? Brushes.White : TextBrush;
                if (label.Icon != null) label.Icon.Foreground = on ? Brushes.White : IconBrush;
                label.Shift.X = on ? 5 * Math.Cos(label.Angle * Math.PI / 180) : 0;
                label.Shift.Y = on ? 5 * Math.Sin(label.Angle * Math.PI / 180) : 0;
            }
            foreach (Divider divider in _dividers)
                divider.Line.Visibility = divider.Before == _selected || divider.After == _selected ? Visibility.Collapsed : Visibility.Visible;
            UpdateCenter();
        }

        // The nearest item in that direction, so the gap between the groups belongs to its neighbours too.
        private int SectorAt(Point position)
        {
            if (_formats.Count == 0) return -1;
            double dx = position.X - MenuSize / 2;
            double dy = position.Y - MenuSize / 2;
            double radius = Math.Sqrt(dx * dx + dy * dy);
            if (radius < CenterRadius || radius > ReachRadius) return -1;

            double angle = Math.Atan2(dy, dx) * 180 / Math.PI;
            return Enumerable.Range(0, _formats.Count).OrderBy(i => Math.Abs(Math.IEEERemainder(angle - From(i) - _step / 2, 360))).First();
        }

        private double From(int index)
        {
            return _start + index * _step + (index >= _formatCount ? _groupGap : 0);
        }

        // Every item is equally wide, and the first group sits centred at the top.
        private void Arrange()
        {
            int count = _formats.Count;
            _formatCount = _formats.Count(f => ActionInfo.GroupOf(f) == ActionGroup.Format);
            bool two = _formatCount > 0 && _formatCount < count;
            if (!two) _formatCount = count;
            _groupGap = two ? GroupGapDegrees : 0;
            _step = (360 - _groupGap * 2) / Math.Max(1, count);
            _start = -90 - _formatCount * _step / 2;
        }

        private void BuildMenu()
        {
            _menu.Children.Clear();
            _labels.Clear();
            _dividers.Clear();
            Arrange();
            var center = new Point(MenuSize / 2, MenuSize / 2);
            int count = _formats.Count;
            bool two = _formatCount < count;

            // Only this layer has a shadow. It never changes while the menu is open, so moving the pointer stays cheap.
            var pieces = new Canvas { Width = MenuSize, Height = MenuSize, Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Direction = 270, Opacity = .28, Color = Color.FromRgb(0x1B, 0x26, 0x36) } };
            if (two)
            {
                pieces.Children.Add(PiecePath(Piece(center, OuterRadius, From(0), From(_formatCount - 1) + _step)));
                pieces.Children.Add(PiecePath(Piece(center, OuterRadius, From(_formatCount), From(count - 1) + _step)));
            }
            else pieces.Children.Add(new Path { Data = Ring(center, InnerRadius, OuterRadius), Fill = PieceBrush });
            pieces.Children.Add(new Path { Data = new EllipseGeometry(center, CenterRadius, CenterRadius), Fill = PieceBrush });
            _menu.Children.Add(pieces);

            for (int i = 0; i < count && count > 1; i++)
            {
                if (two && (i == 0 || i == _formatCount)) continue;
                Point inner = Polar(center, InnerRadius + 9, From(i)), outer = Polar(center, OuterRadius - 9, From(i));
                var line = new Line { X1 = inner.X, Y1 = inner.Y, X2 = outer.X, Y2 = outer.Y, Stroke = DividerBrush, StrokeThickness = 1.4 };
                _dividers.Add(new Divider { Line = line, Before = (i + count - 1) % count, After = i });
                _menu.Children.Add(line);
            }
            _menu.Children.Add(_highlight);

            for (int i = 0; i < count; i++)
            {
                double angle = From(i) + _step / 2;
                string name = ActionInfo.SectorLabel(_formats[i]), icon = ActionInfo.Icon(_formats[i]);
                var label = new Label { Angle = angle, Shift = new TranslateTransform() };
                label.Panel = new StackPanel { RenderTransform = label.Shift };
                if (icon != null)
                {
                    label.Icon = new TextBlock { Text = icon, FontFamily = Ui.IconFont, FontSize = 21, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 6) };
                    label.Panel.Children.Add(label.Icon);
                }
                label.Text = new TextBlock { Text = name, FontFamily = MenuFont, FontSize = icon != null ? 13 : name.Length <= 5 ? 17 : 14, FontWeight = icon != null ? FontWeights.SemiBold : FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center };
                label.Panel.Children.Add(label.Text);
                label.Panel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Point spot = Polar(center, (InnerRadius + OuterRadius) / 2 + 2, angle);
                Canvas.SetLeft(label.Panel, spot.X - label.Panel.DesiredSize.Width / 2);
                Canvas.SetTop(label.Panel, spot.Y - label.Panel.DesiredSize.Height / 2);
                _menu.Children.Add(label.Panel);
                _labels.Add(label);
            }
            _menu.Children.Add(_fox);
            _menu.Children.Add(_centerText);
            ShowSelection();
        }

        private static Path PiecePath(Geometry data)
        {
            return new Path { Data = data, Fill = PieceBrush, Stroke = PieceBrush, StrokeThickness = CornerRadius * 2, StrokeLineJoin = PenLineJoin.Round };
        }

        private void UpdateCenter()
        {
            _centerText.Inlines.Clear();
            if (_message != null) AddCenterLine(_message, 13, TextBrush, true);
            else if (_selected >= 0)
            {
                string title = ActionInfo.Title(_formats[_selected]);
                AddCenterLine(title, title.Length > 8 ? 13 : 15, TextBrush, true);
                AddCenterLine(ActionInfo.Description(_formats[_selected], _files != null && _files.All(f => Converter.KindOf(f) == FileKind.Pdf)), 11.5, HintBrush, false);
            }
            else
            {
                if (_files != null && _files.Length > 1) AddCenterLine(_files.Length + "개 파일", 14, TextBrush, true);
                if (_skipped > 0) AddCenterLine("폴더 등 " + _skipped + "개 제외", 11.5, HintBrush, false);
            }

            bool words = _centerText.Inlines.Count > 0;
            _centerText.Visibility = words ? Visibility.Visible : Visibility.Collapsed;
            _centerText.Measure(new Size(_centerText.Width, double.PositiveInfinity));
            double text = words ? _centerText.DesiredSize.Height : 0, fox = words ? 58 : 88, gap = words ? 3 : 0;
            double top = (MenuSize - fox - gap - text) / 2;
            _fox.Width = _fox.Height = fox;
            Canvas.SetLeft(_fox, (MenuSize - fox) / 2);
            Canvas.SetTop(_fox, top);
            Canvas.SetLeft(_centerText, (MenuSize - _centerText.Width) / 2);
            Canvas.SetTop(_centerText, top + fox + gap);
        }

        private void AddCenterLine(string text, double size, Brush brush, bool strong)
        {
            if (_centerText.Inlines.Count > 0) _centerText.Inlines.Add(new System.Windows.Documents.LineBreak());
            _centerText.Inlines.Add(new System.Windows.Documents.Run(text) { FontSize = size, Foreground = brush, FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal });
        }

        private static Point Polar(Point center, double radius, double degrees)
        {
            double radians = degrees * Math.PI / 180;
            return new Point(center.X + radius * Math.Cos(radians), center.Y + radius * Math.Sin(radians));
        }

        private static Geometry Ring(Point center, double inner, double outer)
        {
            return new CombinedGeometry(GeometryCombineMode.Exclude, new EllipseGeometry(center, outer, outer), new EllipseGeometry(center, inner, inner));
        }

        // Drawn smaller by the corner radius; the round-joined outline of that width then gives the piece its rounded corners.
        private static Geometry Piece(Point center, double outerEdge, double from, double to)
        {
            double inner = InnerRadius + CornerRadius, outer = outerEdge - CornerRadius;
            if (to - from >= 359.9) return Ring(center, inner, outer);
            double innerInset = Math.Asin(CornerRadius / inner) * 180 / Math.PI, outerInset = Math.Asin(CornerRadius / outer) * 180 / Math.PI;
            var figure = new PathFigure { StartPoint = Polar(center, inner, from + innerInset), IsClosed = true };
            figure.Segments.Add(new LineSegment(Polar(center, outer, from + outerInset), true));
            figure.Segments.Add(new ArcSegment(Polar(center, outer, to - outerInset), new Size(outer, outer), 0, to - from - outerInset * 2 > 180, SweepDirection.Clockwise, true));
            figure.Segments.Add(new LineSegment(Polar(center, inner, to - innerInset), true));
            figure.Segments.Add(new ArcSegment(Polar(center, inner, from + innerInset), new Size(inner, inner), 0, to - from - innerInset * 2 > 180, SweepDirection.Counterclockwise, true));
            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            return geometry;
        }
    }
}
