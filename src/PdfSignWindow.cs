using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using IOPath = System.IO.Path;

namespace Fanak
{
    internal sealed class PdfSignWindow : Window
    {
        private const double HandleSize = 32;
        private readonly string _file;
        private readonly Action<ConvertRequest> _submit;
        private readonly SignatureLibrary _library;
        private readonly CancellationTokenSource _cancel = new CancellationTokenSource();
        private readonly Dictionary<int, Rect> _placements = new Dictionary<int, Rect>();
        private readonly Dictionary<int, double> _pageAspects = new Dictionary<int, double>();
        private readonly Canvas _surface = new Canvas { Width = 1, Height = 1, Background = Brushes.White, ClipToBounds = true };
        private readonly Image _pageImage = new Image { Stretch = Stretch.Fill, IsHitTestVisible = false };
        private readonly Image _stamp = new Image { Stretch = Stretch.Fill, IsHitTestVisible = false };
        private readonly Rectangle _frame = new Rectangle { StrokeThickness = 3, IsHitTestVisible = false };
        private readonly Rectangle _handle = new Rectangle { Width = HandleSize, Height = HandleSize, Stroke = Brushes.White, StrokeThickness = 3, IsHitTestVisible = false };
        private readonly ComboBox _pagePicker = new ComboBox { Width = 94 };
        private readonly Button _previous = new Button { Content = "←", MinWidth = 42 };
        private readonly Button _next = new Button { Content = "→", MinWidth = 42 };
        private readonly Button _choose = new Button { Content = "서명 이미지 선택" };
        private readonly ComboBox _registered = new ComboBox { Width = 180, Padding = new Thickness(5, 3, 5, 3) };
        private readonly Button _register = new Button { Content = "현재 서명 등록" };
        private readonly Button _add = new Button { Content = "이 페이지에 추가" };
        private readonly Button _remove = new Button { Content = "이 페이지에서 제거" };
        private readonly Button _save = new Button { Content = "서명본 저장", IsDefault = true };
        private readonly Slider _size = new Slider { Minimum = 0.1, Maximum = 100, Value = 20, Width = 150 };
        private readonly TextBlock _sizeLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        private readonly TextBlock _signatureName = Ui.Hint("선택한 서명 이미지 없음");
        private readonly TextBlock _status = Ui.Hint("PDF를 불러오는 중입니다…");
        private readonly TextBlock _summary = Ui.Hint("");
        private PdfSignPreview _page;
        private BitmapSource _signature;
        private string _signatureFile;
        private int _pageNumber;
        private bool _pageLoading, _signatureLoading, _closed, _updating, _initialStamp;
        private bool _refreshingLibrary;
        private bool _dragging, _resizing;
        private Point _dragStart;
        private Rect _startRect;

        public PdfSignWindow(string file, string initialSignature, Action<ConvertRequest> submit)
            : this(file, initialSignature, submit, SignatureLibrary.Default) { }

        internal PdfSignWindow(string file, string initialSignature, Action<ConvertRequest> submit, SignatureLibrary library)
        {
            _file = file;
            _submit = submit;
            _library = library;
            Title = "PDF 서명 삽입";
            Width = 920;
            Height = 760;
            MinWidth = 650;
            MinHeight = 560;
            MaxHeight = SystemParameters.WorkArea.Height - 30;
            Ui.Prepare(this);
            _save.Style = Ui.Find("PrimaryButton");
            var accent = (Brush)Application.Current.FindResource("Accent");
            _frame.Stroke = accent;
            _handle.Fill = accent;
            _surface.Children.Add(_pageImage);
            _surface.Children.Add(_stamp);
            _surface.Children.Add(_frame);
            _surface.Children.Add(_handle);
            _surface.MouseLeftButtonDown += OnSurfaceDown;
            _surface.MouseMove += OnSurfaceMove;
            _surface.MouseLeftButtonUp += EndDrag;
            _surface.LostMouseCapture += (s, e) => _dragging = false;

            var root = new DockPanel { Margin = new Thickness(18) };
            var top = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            top.Children.Add(Ui.Heading(IOPath.GetFileName(file)));
            var chooser = new DockPanel { Margin = new Thickness(0, 8, 0, 6) };
            var registeredLabel = new TextBlock { Text = "등록 서명", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            _registered.Margin = new Thickness(0, 0, 8, 0);
            _register.Margin = new Thickness(0, 0, 10, 0);
            _choose.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(registeredLabel, Dock.Left);
            DockPanel.SetDock(_registered, Dock.Left);
            DockPanel.SetDock(_register, Dock.Left);
            DockPanel.SetDock(_choose, Dock.Left);
            chooser.Children.Add(registeredLabel);
            chooser.Children.Add(_registered);
            chooser.Children.Add(_choose);
            chooser.Children.Add(_register);
            _signatureName.VerticalAlignment = VerticalAlignment.Center;
            _signatureName.TextTrimming = TextTrimming.CharacterEllipsis;
            chooser.Children.Add(_signatureName);
            top.Children.Add(chooser);

            var toolbar = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            foreach (FrameworkElement control in new FrameworkElement[] { _previous, _pagePicker, _next, _add, _remove })
            {
                control.Margin = new Thickness(0, 0, 7, 5);
                toolbar.Children.Add(control);
            }
            top.Children.Add(toolbar);
            top.Children.Add(Ui.Hint("페이지를 클릭해 서명을 놓고, 서명을 드래그해 이동하세요. 오른쪽 아래 모서리를 끌면 크기가 조절됩니다."));
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            var footer = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            var sizeRow = new DockPanel();
            var label = new TextBlock { Text = "서명 크기", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            DockPanel.SetDock(label, Dock.Left);
            sizeRow.Children.Add(label);
            DockPanel.SetDock(_size, Dock.Left);
            sizeRow.Children.Add(_size);
            sizeRow.Children.Add(_sizeLabel);
            footer.Children.Add(sizeRow);
            var last = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var close = new Button { Content = "취소", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
            buttons.Children.Add(_save);
            buttons.Children.Add(close);
            DockPanel.SetDock(buttons, Dock.Right);
            last.Children.Add(buttons);
            var notes = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            notes.Children.Add(_summary);
            notes.Children.Add(_status);
            last.Children.Add(notes);
            footer.Children.Add(last);
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);

            var view = new Viewbox { Child = _surface, Stretch = Stretch.Uniform, Margin = new Thickness(12) };
            root.Children.Add(new Border { Background = (Brush)Application.Current.FindResource("Surface"), BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Child = view });
            Content = root;

            _choose.Click += (s, e) => ChooseSignature();
            _registered.SelectionChanged += (s, e) =>
            {
                var selected = _registered.SelectedItem as RegisteredSignature;
                if (!_refreshingLibrary && selected != null && !string.Equals(selected.FilePath, _signatureFile, StringComparison.OrdinalIgnoreCase))
                    LoadSignature(selected.FilePath);
            };
            _register.Click += (s, e) => RegisterCurrent();
            _previous.Click += (s, e) => LoadPage(_pageNumber - 1);
            _next.Click += (s, e) => LoadPage(_pageNumber + 1);
            _pagePicker.SelectionChanged += (s, e) => { if (!_updating && _pagePicker.SelectedIndex >= 0) LoadPage(_pagePicker.SelectedIndex + 1); };
            _add.Click += (s, e) => AddStamp(new Point(0.75, 0.83));
            _remove.Click += (s, e) => { _placements.Remove(_pageNumber); UpdateStamp(); };
            _size.ValueChanged += (s, e) => { if (!_updating) ResizeFromCenter(_size.Value / 100); };
            _save.Click += (s, e) => Save();
            close.Click += (s, e) => Close();
            Loaded += (s, e) =>
            {
                _library.Changed += RefreshLibrary;
                RefreshLibrary();
                LoadPage(1);
                if (!string.IsNullOrEmpty(initialSignature)) LoadSignature(initialSignature);
            };
            Closed += (s, e) => { _library.Changed -= RefreshLibrary; _closed = true; _cancel.Cancel(); DisposeIfClosed(); };
            RefreshLibrary();
            UpdateStamp();
        }

        private async void LoadPage(int number)
        {
            if (_closed || _pageLoading || number < 1 || (_page != null && number > _page.PageCount) || number == _pageNumber) return;
            _pageLoading = true;
            _status.Text = number + "쪽을 불러오는 중…";
            UpdateControls();
            try
            {
                PdfSignPreview preview = await Task.Run(() => Converter.ReadPdfSignPreview(_file, number, _cancel.Token));
                if (_closed) return;
                SetPage(number, preview);
                _status.Text = "";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!_closed) _status.Text = "PDF 페이지를 열 수 없습니다. " + ex.Message;
                Log.Write("PDF 서명 미리보기 실패: " + ex.Message);
            }
            finally
            {
                _pageLoading = false;
                if (!_closed) UpdateControls();
                DisposeIfClosed();
            }
        }

        private void SetPage(int number, PdfSignPreview preview)
        {
            _page = preview;
            _pageNumber = number;
            _pageAspects[number] = preview.Width / preview.Height;
            _pageImage.Source = preview.Image;
            double scale = 1600 / Math.Max(preview.Width, preview.Height);
            _surface.Width = _pageImage.Width = preview.Width * scale;
            _surface.Height = _pageImage.Height = preview.Height * scale;
            if (_pagePicker.Items.Count != preview.PageCount)
            {
                _updating = true;
                _pagePicker.Items.Clear();
                for (int i = 1; i <= preview.PageCount; i++) _pagePicker.Items.Add(i + " / " + preview.PageCount);
                _updating = false;
            }
            if (_initialStamp && _signature != null)
            {
                _initialStamp = false;
                AddStamp(new Point(0.75, 0.83));
            }
            else UpdateStamp();
        }

        private void ChooseSignature()
        {
            string file = SignatureNameDialog.ChooseImage(this, IOPath.GetDirectoryName(_file));
            if (file != null) LoadSignature(file);
        }

        private void RefreshLibrary()
        {
            _refreshingLibrary = true;
            try
            {
                RegisteredSignature[] entries = _library.List();
                _registered.Items.Clear();
                _registered.Items.Add(entries.Length == 0 ? "등록된 서명 없음" : "등록된 서명 선택");
                foreach (RegisteredSignature entry in entries) _registered.Items.Add(entry);
                RegisteredSignature current = entries.FirstOrDefault(entry => string.Equals(entry.FilePath, _signatureFile, StringComparison.OrdinalIgnoreCase));
                _registered.SelectedItem = current ?? _registered.Items[0];
            }
            catch (Exception ex)
            {
                _registered.Items.Clear();
                _registered.Items.Add("보관함 읽기 실패");
                _registered.SelectedIndex = 0;
                _status.Text = "서명 보관함을 읽을 수 없습니다. " + ex.Message;
            }
            finally { _refreshingLibrary = false; }
            UpdateControls();
        }

        private void RegisterCurrent()
        {
            if (_signature == null) return;
            RegisteredSignature entry = SignatureNameDialog.Register(this, _library, IOPath.GetFileNameWithoutExtension(_signatureFile), _signature);
            if (entry == null) return;
            _signatureFile = entry.FilePath;
            _signatureName.Text = entry.Name;
            _signatureName.ToolTip = entry.FilePath;
            RefreshLibrary();
            _status.Text = "‘" + entry.Name + "’ 서명을 등록했습니다.";
        }

        private async void LoadSignature(string file)
        {
            if (_signatureLoading || _closed) return;
            _signatureLoading = true;
            UpdateControls();
            try
            {
                BitmapSource image = await Task.Run(() => Converter.LoadUpright(file));
                if (_closed) return;
                SetSignature(file, image);
                _status.Text = "";
            }
            catch (Exception ex)
            {
                if (!_closed)
                {
                    RefreshLibrary();
                    _status.Text = "서명 이미지를 열 수 없습니다. " + ex.Message;
                }
            }
            finally
            {
                _signatureLoading = false;
                if (!_closed) UpdateControls();
                DisposeIfClosed();
            }
        }

        private void SetSignature(string file, BitmapSource image)
        {
            _signature = image;
            _signatureFile = file;
            _signatureName.Text = IOPath.GetFileName(file);
            _signatureName.ToolTip = file;
            _stamp.Source = image;
            RefreshLibrary();
            foreach (int page in _placements.Keys.ToArray())
            {
                Rect old = _placements[page];
                _placements[page] = FitAt(page, new Point(old.X + old.Width / 2, old.Y + old.Height / 2), old.Width);
            }
            if (_page == null) _initialStamp = true;
            else if (!_placements.ContainsKey(_pageNumber)) AddStamp(new Point(0.75, 0.83));
            UpdateStamp();
        }

        private double HeightPerWidth(int page) { return _pageAspects[page] * _signature.PixelHeight / _signature.PixelWidth; }
        private double MaxStampWidth(int page) { return Math.Min(1, 1 / HeightPerWidth(page)); }

        private Rect FitAt(int page, Point center, double width)
        {
            double maximum = MaxStampWidth(page);
            width = Clamp(width, Math.Min(0.01, maximum), maximum);
            double height = width * HeightPerWidth(page);
            return new Rect(Clamp(center.X - width / 2, 0, 1 - width), Clamp(center.Y - height / 2, 0, 1 - height), width, height);
        }

        private void AddStamp(Point center)
        {
            if (_signature == null || _page == null) return;
            _placements[_pageNumber] = FitAt(_pageNumber, center, 0.20);
            UpdateStamp();
        }

        private void ResizeFromCenter(double width)
        {
            Rect rect;
            if (!_placements.TryGetValue(_pageNumber, out rect) || _signature == null || _pageLoading) return;
            _placements[_pageNumber] = FitAt(_pageNumber, new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2), width);
            UpdateStamp();
        }

        private static double Clamp(double value, double min, double max) { return Math.Max(min, Math.Min(Math.Max(min, max), value)); }

        private Rect DisplayRect(Rect rect) { return new Rect(rect.X * _surface.Width, rect.Y * _surface.Height, rect.Width * _surface.Width, rect.Height * _surface.Height); }

        private void UpdateStamp()
        {
            Rect rect;
            bool visible = _signature != null && _placements.TryGetValue(_pageNumber, out rect);
            _stamp.Visibility = _frame.Visibility = _handle.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (visible)
            {
                rect = DisplayRect(_placements[_pageNumber]);
                Position(_stamp, rect);
                Position(_frame, rect);
                Canvas.SetLeft(_handle, Clamp(rect.Right - HandleSize / 2, 0, _surface.Width - HandleSize));
                Canvas.SetTop(_handle, Clamp(rect.Bottom - HandleSize / 2, 0, _surface.Height - HandleSize));
            }
            UpdateControls();
        }

        private static void Position(FrameworkElement element, Rect rect)
        {
            Canvas.SetLeft(element, rect.X); Canvas.SetTop(element, rect.Y);
            element.Width = rect.Width; element.Height = rect.Height;
        }

        private void UpdateControls()
        {
            bool ready = _page != null && !_pageLoading;
            bool hasStamp = _placements.ContainsKey(_pageNumber);
            _choose.IsEnabled = !_signatureLoading;
            _registered.IsEnabled = !_signatureLoading && _registered.Items.Count > 1;
            _register.IsEnabled = !_signatureLoading && _signature != null && !_registered.Items.OfType<RegisteredSignature>()
                .Any(entry => string.Equals(entry.FilePath, _signatureFile, StringComparison.OrdinalIgnoreCase));
            _pagePicker.IsEnabled = ready;
            _previous.IsEnabled = ready && _pageNumber > 1;
            _next.IsEnabled = ready && _pageNumber < _page.PageCount;
            _add.IsEnabled = ready && _signature != null && !hasStamp && !_signatureLoading;
            _remove.IsEnabled = ready && hasStamp;
            _size.IsEnabled = ready && hasStamp && !_signatureLoading;
            _save.IsEnabled = ready && _signature != null && _placements.Count > 0 && !_signatureLoading;
            _updating = true;
            if (ready)
            {
                _pagePicker.SelectedIndex = _pageNumber - 1;
                if (hasStamp)
                {
                    Rect rect = _placements[_pageNumber];
                    _size.Maximum = MaxStampWidth(_pageNumber) * 100;
                    _size.Minimum = Math.Min(1, _size.Maximum);
                    _size.Value = rect.Width * 100;
                    _sizeLabel.Text = "너비 " + (rect.Width * _page.Width * 25.4 / 96).ToString("0.#") + " mm";
                }
                else _sizeLabel.Text = "";
            }
            _updating = false;
            _summary.Text = _placements.Count + "쪽에 서명 배치됨";
        }

        private bool IsHandle(Point point)
        {
            return new Rect(Canvas.GetLeft(_handle), Canvas.GetTop(_handle), HandleSize, HandleSize).Contains(point);
        }

        private void OnSurfaceDown(object sender, MouseButtonEventArgs e)
        {
            if (_signature == null || _page == null || _pageLoading || _signatureLoading) return;
            Point point = e.GetPosition(_surface);
            Rect rect;
            bool hasStamp = _placements.TryGetValue(_pageNumber, out rect);
            _resizing = hasStamp && IsHandle(point);
            if (!hasStamp || (!_resizing && !DisplayRect(rect).Contains(point)))
            {
                Point center = new Point(point.X / _surface.Width, point.Y / _surface.Height);
                _placements[_pageNumber] = FitAt(_pageNumber, center, hasStamp ? rect.Width : 0.20);
                UpdateStamp();
            }
            _startRect = _placements[_pageNumber];
            _dragStart = point;
            _dragging = true;
            _surface.CaptureMouse();
            e.Handled = true;
        }

        private void OnSurfaceMove(object sender, MouseEventArgs e)
        {
            Point point = e.GetPosition(_surface);
            if (!_dragging)
            {
                Rect rect;
                _surface.Cursor = _placements.TryGetValue(_pageNumber, out rect) ? IsHandle(point) ? Cursors.SizeNWSE : DisplayRect(rect).Contains(point) ? Cursors.SizeAll : Cursors.Cross : Cursors.Cross;
                return;
            }
            if (e.LeftButton != MouseButtonState.Pressed) { EndDrag(sender, null); return; }
            MoveStamp(point);
        }

        private void MoveStamp(Point point)
        {
            double dx = point.X - _dragStart.X, dy = point.Y - _dragStart.Y;
            if (_resizing)
            {
                Rect shown = DisplayRect(_startRect);
                double scale = 1 + (dx * shown.Width + dy * shown.Height) / (shown.Width * shown.Width + shown.Height * shown.Height);
                double ratio = HeightPerWidth(_pageNumber);
                double max = Math.Min(1 - _startRect.X, (1 - _startRect.Y) / ratio);
                double width = Clamp(_startRect.Width * scale, Math.Min(0.01, max), max);
                _placements[_pageNumber] = new Rect(_startRect.X, _startRect.Y, width, width * ratio);
            }
            else
            {
                _placements[_pageNumber] = new Rect(Clamp(_startRect.X + dx / _surface.Width, 0, 1 - _startRect.Width),
                    Clamp(_startRect.Y + dy / _surface.Height, 0, 1 - _startRect.Height), _startRect.Width, _startRect.Height);
            }
            UpdateStamp();
        }

        private void EndDrag(object sender, MouseButtonEventArgs e)
        {
            if (!_dragging) return;
            if (e != null) MoveStamp(e.GetPosition(_surface));
            _dragging = false;
            _surface.ReleaseMouseCapture();
        }

        private void Save()
        {
            if (!_save.IsEnabled) return;
            var placements = _placements.OrderBy(pair => pair.Key).Select(pair => new PdfSignaturePlacement
            {
                Page = pair.Key, X = pair.Value.X, Y = pair.Value.Y, Width = pair.Value.Width, Height = pair.Value.Height
            }).ToArray();
            _submit(new ConvertRequest { Files = new[] { _file }, Format = Converter.PdfSignAction, SignatureFile = _signatureFile, SignatureBitmap = _signature, SignaturePlacements = placements });
            Close();
        }

        private void DisposeIfClosed() { if (_closed && !_pageLoading && !_signatureLoading) _cancel.Dispose(); }
    }
}
