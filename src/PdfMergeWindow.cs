using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Fanak
{
    internal sealed class PdfMergeWindow : Window
    {
        private const string DragFormat = "Fanak.PdfMergeOrder";
        private readonly ListBox _files = new ListBox { MinHeight = 200, MaxHeight = 340, AllowDrop = true };
        private readonly Button _up = new Button { Content = "↑ 위로", Margin = new Thickness(0, 0, 0, 8) };
        private readonly Button _down = new Button { Content = "↓ 아래로" };
        private readonly TextBlock _output;
        private ListBoxItem _dragItem;
        private ListBoxItem _activeDragItem;
        private Point _dragStart;
        private ListBoxItem _markedItem;
        private int _markedInsertion = -1;

        public PdfMergeWindow(string[] files, Action<ConvertRequest> submit)
        {
            Title = "PDF 병합";
            Width = 500;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            Ui.Prepare(this);

            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(Ui.Heading(files.Length + "개의 PDF 파일"));
            TextBlock hint = Ui.Hint("위에서부터 순서대로 병합합니다. 파일을 드래그하거나 위·아래 버튼으로 순서를 변경하세요.");
            hint.Margin = new Thickness(0, 4, 0, 12);
            panel.Children.Add(hint);

            foreach (string file in files.OrderBy(f => Path.GetFileName(f), StringComparer.CurrentCultureIgnoreCase))
                _files.Items.Add(new ListBoxItem { Content = Path.GetFileName(file), Tag = file, ToolTip = file, Padding = new Thickness(8, 6, 8, 6), Cursor = Cursors.Hand });
            var order = new DockPanel();
            var direction = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
            direction.Children.Add(_up);
            direction.Children.Add(_down);
            DockPanel.SetDock(direction, Dock.Right);
            order.Children.Add(direction);
            order.Children.Add(_files);
            panel.Children.Add(order);

            _output = Ui.Hint("");
            _output.Margin = new Thickness(0, 12, 0, 0);
            panel.Children.Add(_output);

            var merge = new Button { Content = "병합", Style = Ui.Find("PrimaryButton"), IsDefault = true };
            var cancel = new Button { Content = "취소", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            buttons.Children.Add(merge);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            Content = panel;

            _up.Click += (s, e) => MoveSelected(-1);
            _down.Click += (s, e) => MoveSelected(1);
            _files.SelectionChanged += (s, e) => UpdateControls();
            _files.PreviewMouseLeftButtonDown += RememberDrag;
            _files.PreviewMouseLeftButtonUp += (s, e) => _dragItem = null;
            _files.PreviewMouseMove += StartDrag;
            _files.DragOver += OnDragOver;
            _files.DragLeave += (s, e) => ClearMarker();
            _files.Drop += OnDrop;
            _files.SelectedIndex = 0;
            merge.Click += (s, e) =>
            {
                submit(new ConvertRequest { Files = _files.Items.Cast<ListBoxItem>().Select(item => (string)item.Tag).ToArray(), Format = Converter.MergeAction });
                Close();
            };
            cancel.Click += (s, e) => Close();
        }

        private void MoveSelected(int offset)
        {
            int index = _files.SelectedIndex;
            MoveItem(index, index + offset);
        }

        private void MoveItem(int index, int target)
        {
            if (index < 0 || target < 0 || target >= _files.Items.Count || index == target) return;
            object item = _files.Items[index];
            _files.Items.RemoveAt(index);
            _files.Items.Insert(target, item);
            _files.SelectedIndex = target;
            _files.ScrollIntoView(item);
        }

        private void RememberDrag(object sender, MouseButtonEventArgs e)
        {
            _dragItem = ItemAt(e.OriginalSource);
            _dragStart = e.GetPosition(_files);
        }

        private void StartDrag(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                _dragItem = null;
                return;
            }
            if (_dragItem == null || _activeDragItem != null) return;
            Point current = e.GetPosition(_files);
            if (Math.Abs(current.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(current.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;

            try
            {
                _activeDragItem = _dragItem;
                DragDrop.DoDragDrop(_files, new DataObject(DragFormat, (string)_activeDragItem.Tag), DragDropEffects.Move);
            }
            finally
            {
                _dragItem = null;
                _activeDragItem = null;
                ClearMarker();
            }
        }

        private ListBoxItem ItemAt(object source)
        {
            var element = source as DependencyObject;
            return element == null ? null : ItemsControl.ContainerFromElement(_files, element) as ListBoxItem;
        }

        private int InsertionIndex(DragEventArgs e)
        {
            ListBoxItem target = ItemAt(e.OriginalSource);
            if (target == null) return _files.Items.Count;
            int index = _files.Items.IndexOf(target);
            return e.GetPosition(target).Y < target.ActualHeight / 2 ? index : index + 1;
        }

        private bool IsOrderDrag(DragEventArgs e)
        {
            return _activeDragItem != null && e.Data.GetDataPresent(DragFormat, false) &&
                (string)e.Data.GetData(DragFormat, false) == (string)_activeDragItem.Tag;
        }

        private void OnDragOver(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (!IsOrderDrag(e))
            {
                e.Effects = DragDropEffects.None;
                ClearMarker();
                return;
            }

            e.Effects = DragDropEffects.Move;
            int insertion = InsertionIndex(e);
            if (insertion == _markedInsertion) return;
            ClearMarker();
            _markedInsertion = insertion;
            _markedItem = (ListBoxItem)_files.Items[Math.Min(insertion, _files.Items.Count - 1)];
            _markedItem.BorderBrush = (Brush)Application.Current.FindResource("Accent");
            _markedItem.BorderThickness = insertion == _files.Items.Count ? new Thickness(0, 0, 0, 2) : new Thickness(0, 2, 0, 0);
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (!IsOrderDrag(e))
            {
                e.Effects = DragDropEffects.None;
                ClearMarker();
                return;
            }
            int insertion = InsertionIndex(e);
            ClearMarker();
            MoveToInsertion(_files.Items.IndexOf(_activeDragItem), insertion);
            e.Effects = DragDropEffects.Move;
        }

        private void MoveToInsertion(int source, int insertion)
        {
            // The gap index refers to the list before the dragged item has been removed.
            MoveItem(source, insertion > source ? insertion - 1 : insertion);
        }

        private void ClearMarker()
        {
            if (_markedItem == null) return;
            _markedItem.ClearValue(BorderBrushProperty);
            _markedItem.ClearValue(BorderThicknessProperty);
            _markedItem = null;
            _markedInsertion = -1;
        }

        private void UpdateControls()
        {
            int index = _files.SelectedIndex;
            _up.IsEnabled = index > 0;
            _down.IsEnabled = index >= 0 && index < _files.Items.Count - 1;
            string first = (string)((ListBoxItem)_files.Items[0]).Tag;
            _output.Text = "저장 위치: " + Converter.UniquePath(first, "_병합", "pdf");
        }
    }
}
