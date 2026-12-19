using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fanak
{
    internal sealed class ImageMergeWindow : Window
    {
        private readonly string[] _files;
        private readonly Action<ConvertRequest> _submit;
        private readonly ReorderListBox _list = new ReorderListBox();
        private readonly ComboBox _layout = new ComboBox { Width = 100 };
        private readonly TextBox _columns = new TextBox { Width = 60, Text = "2", Padding = new Thickness(5) };
        private readonly TextBox _gap = new TextBox { Width = 85, Text = "20", Padding = new Thickness(5) };
        private readonly ComboBox _dpi;
        private readonly ComboBox _format;
        private readonly CheckBox _labels = new CheckBox { Content = "A, B, C… 패널 표시", Margin = new Thickness(0, 0, 18, 0) };
        private readonly CheckBox _transparent = new CheckBox { Content = "투명 배경" };
        private readonly Button _up = new Button { Content = "↑ 위로" };
        private readonly Button _down = new Button { Content = "↓ 아래로", Margin = new Thickness(6, 0, 0, 0) };
        private readonly Button _save = new Button { Content = "병합 저장", IsDefault = true };
        private readonly Image _preview = new Image { Stretch = Stretch.Uniform };
        private readonly TextBlock _status = Ui.Hint("이미지를 불러오는 중…");
        private readonly CancellationTokenSource _cancel = new CancellationTokenSource();
        private bool _loading, _closed;

        public ImageMergeWindow(string[] files, int defaultDpi, Action<ConvertRequest> submit)
        {
            _files = files.OrderBy(file => Path.GetFileName(file), StringComparer.CurrentCultureIgnoreCase).ToArray();
            _submit = submit;
            Title = "이미지 병합";
            Width = 820;
            Height = 650;
            MinWidth = 680;
            MinHeight = 500;
            Ui.Prepare(this);
            _save.Style = Ui.Find("PrimaryButton");
            _layout.Items.Add("가로"); _layout.Items.Add("세로"); _layout.Items.Add("격자"); _layout.SelectedIndex = 2;
            _dpi = Ui.DpiBox(defaultDpi.ToString(CultureInfo.InvariantCulture), false);
            _format = Ui.FormatBox(false);

            var panel = new DockPanel { Margin = new Thickness(20) };
            var top = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            top.Children.Add(Ui.Heading(files.Length + "개의 이미지"));
            top.Children.Add(Ui.Hint("드래그로 이미지 순서를 변경하세요. 각 이미지의 원본 픽셀 크기를 유지하여 배치합니다."));
            var settings = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            settings.Children.Add(Ui.Labeled("배치", _layout));
            settings.Children.Add(Ui.Labeled("격자 열", _columns));
            settings.Children.Add(Ui.Labeled("간격 (px)", _gap));
            settings.Children.Add(Ui.Labeled("출력 DPI", _dpi));
            settings.Children.Add(Ui.Labeled("저장 형식", _format));
            top.Children.Add(settings);
            var extra = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            extra.Children.Add(_labels); extra.Children.Add(_transparent); top.Children.Add(extra);
            DockPanel.SetDock(top, Dock.Top);
            panel.Children.Add(top);

            var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var close = new Button { Content = "취소", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
            buttons.Children.Add(_save); buttons.Children.Add(close);
            DockPanel.SetDock(buttons, Dock.Right); footer.Children.Add(buttons); footer.Children.Add(_status);
            DockPanel.SetDock(footer, Dock.Bottom); panel.Children.Add(footer);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var order = new DockPanel();
            var move = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            move.Children.Add(_up); move.Children.Add(_down);
            DockPanel.SetDock(move, Dock.Bottom); order.Children.Add(move); order.Children.Add(_list);
            grid.Children.Add(order);
            var border = new Border { Background = Ui.Checkerboard(), BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Padding = new Thickness(8), Child = _preview };
            Grid.SetColumn(border, 2); grid.Children.Add(border); panel.Children.Add(grid);
            Content = panel;

            _up.Click += (s, e) => _list.MoveSelected(-1);
            _down.Click += (s, e) => _list.MoveSelected(1);
            _list.OrderChanged += UpdatePreview;
            _list.SelectionChanged += (s, e) => UpdateMove();
            _layout.SelectionChanged += (s, e) => UpdatePreview();
            _columns.TextChanged += (s, e) => UpdatePreview();
            _gap.TextChanged += (s, e) => UpdatePreview();
            _dpi.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((s, e) => UpdatePreview()));
            _format.SelectionChanged += (s, e) => UpdatePreview();
            _labels.Checked += (s, e) => UpdatePreview(); _labels.Unchecked += (s, e) => UpdatePreview();
            _transparent.Checked += (s, e) => UpdatePreview(); _transparent.Unchecked += (s, e) => UpdatePreview();
            _save.Click += (s, e) => Save(); close.Click += (s, e) => Close();
            Loaded += LoadImages;
            Closed += (s, e) => { _closed = true; _cancel.Cancel(); if (!_loading) _cancel.Dispose(); };
            UpdatePreview();
        }

        private async void LoadImages(object sender, RoutedEventArgs e)
        {
            Loaded -= LoadImages;
            _loading = true;
            try
            {
                List<ImageMergeItem> items = await Task.Run(() =>
                {
                    var result = new List<ImageMergeItem>();
                    foreach (string file in _files)
                    {
                        _cancel.Token.ThrowIfCancellationRequested();
                        result.Add(ImageProcessing.ReadMergeItem(file));
                    }
                    return result;
                });
                if (_closed) return;
                SetItems(items);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!_closed) _status.Text = "이미지를 불러올 수 없습니다. " + ex.Message; }
            finally
            {
                _loading = false;
                if (_closed) _cancel.Dispose(); else if (_list.Items.Count > 0) UpdatePreview();
            }
        }

        private void SetItems(IEnumerable<ImageMergeItem> items)
        {
            foreach (ImageMergeItem item in items)
            {
                var row = new DockPanel();
                var thumb = new Image { Source = item.Thumbnail, Width = 54, Height = 42, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 8, 0) };
                DockPanel.SetDock(thumb, Dock.Left); row.Children.Add(thumb);
                row.Children.Add(new TextBlock { Text = Path.GetFileName(item.File), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
                _list.Items.Add(new ListBoxItem { Tag = item, Content = row, Padding = new Thickness(5, 6, 5, 6), ToolTip = item.File, Cursor = Cursors.Hand, HorizontalContentAlignment = HorizontalAlignment.Stretch });
            }
            if (_list.Items.Count > 0) _list.SelectedIndex = 0;
            UpdatePreview();
        }

        private ImageMergeItem[] Items() { return _list.Items.Cast<ListBoxItem>().Select(item => (ImageMergeItem)item.Tag).ToArray(); }

        private bool TryOptions(out ImageMergeOptions options)
        {
            options = null;
            int columns = 2, gap;
            int? dpi;
            if (_layout.SelectedIndex == 2 && (!int.TryParse(_columns.Text, out columns) || columns < 1)) return false;
            if (!int.TryParse(_gap.Text, out gap) || gap < 0 || !Ui.TryReadDpi(_dpi, out dpi) || !dpi.HasValue) return false;
            options = new ImageMergeOptions { Layout = (ImageLayout)_layout.SelectedIndex, Columns = columns, Gap = gap, Dpi = dpi.Value,
                Labels = _labels.IsChecked == true, Transparent = _transparent.IsChecked == true && Ui.SelectedFormat(_format) != "JPG", Format = Ui.SelectedFormat(_format) };
            return true;
        }

        private void UpdateMove()
        {
            _up.IsEnabled = _list.SelectedIndex > 0;
            _down.IsEnabled = _list.SelectedIndex >= 0 && _list.SelectedIndex < _list.Items.Count - 1;
        }

        private void UpdatePreview()
        {
            _columns.IsEnabled = _layout.SelectedIndex == 2;
            _transparent.IsEnabled = Ui.SelectedFormat(_format) != "JPG";
            _save.IsEnabled = false;
            UpdateMove();
            if (_loading || _list.Items.Count < 2) return;
            ImageMergeOptions options;
            if (!TryOptions(out options)) { _status.Text = "열 수, 간격 및 DPI를 확인해 주세요."; _preview.Source = null; return; }
            try
            {
                ImageMergeItem[] items = Items();
                ImageMergePlan plan = ImageProcessing.PlanMerge(items, options);
                double scale = Math.Min(1, 700.0 / Math.Max(plan.Width, plan.Height));
                _preview.Source = ImageProcessing.RenderMerge(plan, items.Select(item => item.Thumbnail).ToArray(), options, scale);
                _status.Text = "결과 " + plan.Width + " × " + plan.Height + " px · " + options.Dpi + " DPI";
                _save.IsEnabled = true;
            }
            catch (Exception ex) { _status.Text = ex.Message; _preview.Source = null; }
        }

        private void Save()
        {
            ImageMergeOptions options;
            if (!_save.IsEnabled || !TryOptions(out options)) return;
            _submit(new ConvertRequest { Files = Items().Select(item => item.File).ToArray(), Format = Converter.ImageMergeAction, ImageMerge = options });
            Close();
        }
    }
}
