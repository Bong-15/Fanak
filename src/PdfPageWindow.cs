using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fanak
{
    internal sealed class PdfPageWindow : Window
    {
        private sealed class PageRow
        {
            public readonly PdfPageEdit Edit;
            public readonly ListBoxItem Item;
            public readonly Image Thumbnail = new Image { Stretch = Stretch.Uniform, MaxWidth = 102, MaxHeight = 110 };
            public readonly TextBlock Label = new TextBlock { FontWeight = FontWeights.SemiBold };
            public bool ThumbnailReady;

            public PageRow(int number)
            {
                Edit = new PdfPageEdit { Number = number };
                var row = new DockPanel();
                var paper = new Border { Width = 110, Height = 118, Background = Brushes.White, BorderThickness = new Thickness(1), BorderBrush = Brushes.LightGray, Child = Thumbnail, Padding = new Thickness(3), Margin = new Thickness(0, 0, 12, 0) };
                DockPanel.SetDock(paper, Dock.Left);
                row.Children.Add(paper);
                Label.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(Label);
                Item = new ListBoxItem { Tag = this, Content = row, Padding = new Thickness(8, 5, 8, 5), Cursor = Cursors.Hand, HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = "원본 " + number + "쪽" };
            }

            public void UpdateLabel(int position)
            {
                Label.Text = position + "쪽  (원본 " + Edit.Number + "쪽)" + (Edit.Rotation == 0 ? "" : "\n" + Edit.Rotation + "° 회전");
                Thumbnail.LayoutTransform = new RotateTransform(Edit.Rotation);
            }
        }

        private readonly string _file;
        private readonly Action<ConvertRequest> _submit;
        private readonly ReorderListBox _pages = new ReorderListBox { SelectionMode = SelectionMode.Extended };
        private readonly List<PageRow> _original = new List<PageRow>();
        private readonly CancellationTokenSource _loadCancel = new CancellationTokenSource();
        private readonly Image _preview = new Image { Stretch = Stretch.Uniform };
        private readonly TextBlock _previewLabel = new TextBlock { TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
        private readonly TextBlock _summary = Ui.Hint("PDF를 불러오는 중입니다…");
        private readonly TextBlock _loadingStatus = Ui.Hint("");
        private readonly Button _up = new Button { Content = "↑ 위로" };
        private readonly Button _down = new Button { Content = "↓ 아래로" };
        private readonly Button _left = new Button { Content = "↶ 왼쪽 회전" };
        private readonly Button _right = new Button { Content = "↷ 오른쪽 회전" };
        private readonly Button _remove = new Button { Content = "페이지 삭제" };
        private readonly Button _extract = new Button { Content = "선택 페이지 추출" };
        private readonly Button _reset = new Button { Content = "초기화" };
        private readonly Button _save = new Button { Content = "편집본 저장", IsDefault = true };
        private readonly TextBox _range = new TextBox { MinWidth = 110, ToolTip = "원본 쪽 번호. 예: 1-5, 8" };
        private readonly Button _selectRange = new Button { Content = "선택", Margin = new Thickness(6, 0, 0, 0) };
        private bool _loading;
        private bool _closed;

        public PdfPageWindow(string file, Action<ConvertRequest> submit)
        {
            _file = file;
            _submit = submit;
            Title = "PDF 페이지 편집";
            Width = 800;
            Height = 660;
            MinWidth = 620;
            MinHeight = 490;
            Ui.Prepare(this);
            ScrollViewer.SetHorizontalScrollBarVisibility(_pages, ScrollBarVisibility.Disabled);
            _save.Style = Ui.Find("PrimaryButton");

            var root = new DockPanel { Margin = new Thickness(20) };
            var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            heading.Children.Add(Ui.Heading(Path.GetFileName(file)));
            heading.Children.Add(Ui.Hint("썸네일을 드래그해 순서를 바꾸세요. Ctrl 또는 Shift로 여러 페이지를 선택할 수 있습니다.\n단축키: Delete 삭제, Ctrl+←/→ 회전, Alt+↑/↓ 이동"));
            _summary.Margin = new Thickness(0, 4, 0, 0);
            heading.Children.Add(_summary);
            DockPanel.SetDock(heading, Dock.Top);
            root.Children.Add(heading);

            var footer = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var close = new Button { Content = "닫기", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
            _reset.Margin = new Thickness(0, 0, 8, 0);
            actions.Children.Add(_reset);
            actions.Children.Add(_save);
            actions.Children.Add(close);
            DockPanel.SetDock(actions, Dock.Right);
            footer.Children.Add(actions);
            footer.Children.Add(_loadingStatus);
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);

            var columns = new Grid();
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 240 });
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 240 });
            columns.Children.Add(_pages);

            var right = new DockPanel();
            var controls = new UniformGrid { Columns = 2, Margin = new Thickness(0, 0, 0, 10) };
            foreach (Button button in new[] { _up, _down, _left, _right, _remove, _extract })
            {
                button.Margin = new Thickness(3);
                controls.Children.Add(button);
            }
            var ranges = new DockPanel { Margin = new Thickness(3, 0, 3, 8) };
            var rangeLabel = new TextBlock { Text = "쪽 범위 ", VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(rangeLabel, Dock.Left);
            DockPanel.SetDock(_selectRange, Dock.Right);
            ranges.Children.Add(rangeLabel);
            ranges.Children.Add(_selectRange);
            ranges.Children.Add(_range);
            DockPanel.SetDock(ranges, Dock.Top);
            right.Children.Add(ranges);
            DockPanel.SetDock(controls, Dock.Top);
            right.Children.Add(controls);
            _previewLabel.Margin = new Thickness(0, 7, 0, 0);
            DockPanel.SetDock(_previewLabel, Dock.Bottom);
            right.Children.Add(_previewLabel);
            right.Children.Add(new Border { Background = (Brush)Application.Current.FindResource("Surface"), BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Padding = new Thickness(12), Child = _preview });
            Grid.SetColumn(right, 2);
            columns.Children.Add(right);
            root.Children.Add(columns);
            Content = root;

            _pages.SelectionChanged += (s, e) => UpdateControls();
            _pages.OrderChanged += UpdatePositions;
            _up.Click += (s, e) => _pages.MoveSelected(-1);
            _down.Click += (s, e) => _pages.MoveSelected(1);
            _left.Click += (s, e) => RotateSelected(270);
            _right.Click += (s, e) => RotateSelected(90);
            _remove.Click += (s, e) => RemoveSelected();
            _extract.Click += (s, e) => Save(true);
            _reset.Click += (s, e) => ResetPages();
            _save.Click += (s, e) => Save(false);
            close.Click += (s, e) => Close();
            _selectRange.Click += (s, e) => SelectRange();
            _range.PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true; // Enter would otherwise press the default save button.
                SelectRange();
            };
            _pages.PreviewKeyDown += OnPageKey;
            Loaded += LoadPages;
            Closed += (s, e) =>
            {
                _closed = true;
                _loadCancel.Cancel();
                if (!_loading) _loadCancel.Dispose();
            };
            UpdateControls();
        }

        private async void LoadPages(object sender, RoutedEventArgs e)
        {
            Loaded -= LoadPages;
            _loading = true;
            try
            {
                await Task.Run(() => Converter.ReadPdfThumbnails(_file,
                    count => Dispatcher.Invoke(() => { if (!_closed) SetPageCount(count); }),
                    (number, thumbnail) => Dispatcher.Invoke(() => { if (!_closed) SetThumbnail(number, thumbnail); }), _loadCancel.Token));
                if (!_closed) _loadingStatus.Text = "미리보기 준비 완료";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!_closed)
                {
                    _summary.Text = "PDF를 열 수 없습니다. 손상되었거나 암호가 걸려 있을 수 있습니다.";
                    _loadingStatus.Text = ex.Message;
                    Log.Write("PDF 페이지 편집 창 열기 실패: " + _file + " - " + ex.Message);
                }
            }
            finally
            {
                _loading = false;
                if (_closed) _loadCancel.Dispose();
            }
        }

        private void SetPageCount(int count)
        {
            for (int i = 1; i <= count; i++) _original.Add(new PageRow(i));
            ResetPages();
            _loadingStatus.Text = "미리보기 준비 중…";
        }

        private void SetThumbnail(int number, BitmapSource thumbnail)
        {
            PageRow row = _original[number - 1];
            row.ThumbnailReady = true;
            row.Thumbnail.Source = thumbnail;
            if (_pages.SelectedItem == row.Item) UpdatePreview();
            _loadingStatus.Text = "미리보기 " + number + " / " + _original.Count;
        }

        private IEnumerable<PageRow> Rows
        {
            get { return _pages.Items.Cast<ListBoxItem>().Select(item => (PageRow)item.Tag); }
        }

        private PageRow[] SelectedRows()
        {
            return Rows.Where(row => row.Item.IsSelected).ToArray();
        }

        private void ResetPages()
        {
            _pages.Items.Clear();
            foreach (PageRow row in _original)
            {
                row.Edit.Rotation = 0;
                _pages.Items.Add(row.Item);
            }
            if (_pages.Items.Count > 0) _pages.SelectedIndex = 0;
            UpdatePositions();
        }

        private void OnPageKey(object sender, KeyEventArgs e)
        {
            ModifierKeys modifiers = Keyboard.Modifiers;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Delete && modifiers == ModifierKeys.None) RemoveSelected();
            else if (key == Key.Left && modifiers == ModifierKeys.Control) RotateSelected(270);
            else if (key == Key.Right && modifiers == ModifierKeys.Control) RotateSelected(90);
            else if (key == Key.Up && modifiers == ModifierKeys.Alt) _pages.MoveSelected(-1);
            else if (key == Key.Down && modifiers == ModifierKeys.Alt) _pages.MoveSelected(1);
            else return;
            e.Handled = true;
        }

        // Uses the numbers of the source PDF, which stay put while pages are moved or removed.
        internal static HashSet<int> ParseRange(string text, int count)
        {
            var pages = new HashSet<int>();
            foreach (string part in System.Text.RegularExpressions.Regex.Replace(text, @"\s*[-~]\s*", "-").Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] ends = part.Split('-');
                int first, last;
                if (ends.Length > 2 || !int.TryParse(ends[0], out first) || !int.TryParse(ends[ends.Length - 1], out last) || first < 1 || last < first || last > count) return null;
                for (int page = first; page <= last; page++) pages.Add(page);
            }
            return pages.Count == 0 ? null : pages;
        }

        private void SelectRange()
        {
            HashSet<int> wanted = ParseRange(_range.Text, _original.Count);
            if (wanted == null)
            {
                _loadingStatus.Text = "쪽 범위를 1-5, 8처럼 입력하세요. (1~" + _original.Count + "쪽)";
                return;
            }
            _pages.UnselectAll();
            foreach (PageRow row in Rows.Where(row => wanted.Contains(row.Edit.Number)).ToArray()) _pages.SelectedItems.Add(row.Item);
            _loadingStatus.Text = _pages.SelectedItems.Count + "쪽을 선택했습니다.";
            if (_pages.SelectedItem != null) _pages.ScrollIntoView(_pages.SelectedItem);
        }

        private void RotateSelected(int angle)
        {
            foreach (PageRow row in SelectedRows()) row.Edit.Rotation = (row.Edit.Rotation + angle) % 360;
            UpdatePositions();
        }

        private void RemoveSelected()
        {
            PageRow[] selected = SelectedRows();
            if (selected.Length == 0 || selected.Length >= _pages.Items.Count) return;
            int first = _pages.Items.IndexOf(selected[0].Item);
            foreach (PageRow row in selected) _pages.Items.Remove(row.Item);
            _pages.SelectedIndex = Math.Min(first, _pages.Items.Count - 1);
            UpdatePositions();
        }

        private void UpdatePositions()
        {
            int position = 1;
            foreach (PageRow row in Rows) row.UpdateLabel(position++);
            UpdateControls();
        }

        private void UpdateControls()
        {
            int count = _pages.Items.Count;
            int selected = _pages.SelectedItems.Count;
            int index = _pages.SelectedIndex;
            _up.IsEnabled = selected == 1 && index > 0;
            _down.IsEnabled = selected == 1 && index >= 0 && index < count - 1;
            _left.IsEnabled = _right.IsEnabled = _extract.IsEnabled = selected > 0;
            _remove.IsEnabled = selected > 0 && selected < count;
            _reset.IsEnabled = _original.Count > 0;
            _save.IsEnabled = count > 0;
            if (_original.Count > 0) _summary.Text = "전체 " + _original.Count + "쪽 · 저장할 페이지 " + count + "쪽 · 선택 " + selected + "쪽";
            UpdatePreview();
        }

        private void UpdatePreview()
        {
            var item = _pages.SelectedItem as ListBoxItem;
            var row = item == null ? null : (PageRow)item.Tag;
            _preview.Source = row == null ? null : row.Thumbnail.Source;
            _preview.LayoutTransform = new RotateTransform(row == null ? 0 : row.Edit.Rotation);
            _previewLabel.Text = row == null ? "페이지를 선택하세요" : "원본 " + row.Edit.Number + "쪽" +
                (row.Thumbnail.Source == null ? (row.ThumbnailReady ? " · 미리보기 없음" : " · 미리보기 준비 중") : "");
        }

        private void Save(bool extract)
        {
            PdfPageEdit[] edits = (extract ? SelectedRows() : Rows.ToArray())
                .Select(row => new PdfPageEdit { Number = row.Edit.Number, Rotation = row.Edit.Rotation }).ToArray();
            if (edits.Length == 0) return;
            _submit(new ConvertRequest { Files = new[] { _file }, Format = Converter.PageEditAction, PdfPages = edits, ExtractPages = extract });
            if (!extract) Close();
        }
    }
}
