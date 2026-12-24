using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Fanak
{
    // Shared vertical drag ordering for the PDF file list and the PDF page list.
    internal sealed class ReorderListBox : ListBox
    {
        private readonly string _dragFormat = "Fanak.Reorder." + Guid.NewGuid().ToString("N");
        private ListBoxItem _pressedItem;
        private ListBoxItem _activeItem;
        private Point _dragStart;
        private ListBoxItem _markedItem;
        private int _markedInsertion = -1;
        private ScrollViewer _scrollViewer;
        private DateTime _lastScroll;

        public event Action OrderChanged;

        public ReorderListBox()
        {
            SetResourceReference(StyleProperty, typeof(ListBox));
            AllowDrop = true;
            PreviewMouseLeftButtonDown += RememberDrag;
            PreviewMouseLeftButtonUp += (s, e) => _pressedItem = null;
            PreviewMouseMove += StartDrag;
            DragOver += OnDragOver;
            DragLeave += (s, e) => ClearMarker();
            Drop += OnDrop;
        }

        public void MoveSelected(int offset)
        {
            if (SelectedItems.Count != 1) return;
            MoveItem(SelectedIndex, SelectedIndex + offset);
        }

        internal void MoveToInsertion(int source, int insertion)
        {
            MoveItem(source, insertion > source ? insertion - 1 : insertion);
        }

        private void MoveItem(int index, int target)
        {
            if (index < 0 || index >= Items.Count || target < 0 || target >= Items.Count || index == target) return;
            object item = Items[index];
            Items.RemoveAt(index);
            Items.Insert(target, item);
            if (SelectionMode != SelectionMode.Single) UnselectAll();
            SelectedIndex = target;
            ScrollIntoView(item);
            var handler = OrderChanged;
            if (handler != null) handler();
        }

        private void RememberDrag(object sender, MouseButtonEventArgs e)
        {
            _pressedItem = ItemAt(e.OriginalSource);
            _dragStart = e.GetPosition(this);
        }

        private void StartDrag(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                _pressedItem = null;
                return;
            }
            if (_pressedItem == null || _activeItem != null) return;
            Point current = e.GetPosition(this);
            if (Math.Abs(current.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(current.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            try
            {
                _activeItem = _pressedItem;
                DragDrop.DoDragDrop(this, new DataObject(_dragFormat, "page-or-file"), DragDropEffects.Move);
            }
            finally
            {
                _pressedItem = _activeItem = null;
                ClearMarker();
            }
        }

        internal ListBoxItem ItemAt(object source)
        {
            var element = source as DependencyObject;
            return element == null ? null : ItemsControl.ContainerFromElement(this, element) as ListBoxItem;
        }

        private int InsertionIndex(DragEventArgs e)
        {
            ListBoxItem target = ItemAt(e.OriginalSource);
            if (target == null) return Items.Count;
            int index = Items.IndexOf(target);
            return e.GetPosition(target).Y < target.ActualHeight / 2 ? index : index + 1;
        }

        private bool IsOrderDrag(DragEventArgs e)
        {
            return _activeItem != null && e.Data.GetDataPresent(_dragFormat, false);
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
            if (insertion != _markedInsertion)
            {
                ClearMarker();
                _markedInsertion = insertion;
                _markedItem = (ListBoxItem)Items[Math.Min(insertion, Items.Count - 1)];
                _markedItem.BorderBrush = (Brush)Application.Current.FindResource("Accent");
                _markedItem.BorderThickness = insertion == Items.Count ? new Thickness(0, 0, 0, 2) : new Thickness(0, 2, 0, 0);
            }
            ScrollAtEdge(e.GetPosition(this).Y);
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
            MoveToInsertion(Items.IndexOf(_activeItem), insertion);
            e.Effects = DragDropEffects.Move;
        }

        private void ClearMarker()
        {
            if (_markedItem == null) return;
            _markedItem.ClearValue(BorderBrushProperty);
            _markedItem.ClearValue(BorderThicknessProperty);
            _markedItem = null;
            _markedInsertion = -1;
        }

        private void ScrollAtEdge(double y)
        {
            if ((DateTime.UtcNow - _lastScroll).TotalMilliseconds < 120) return;
            if (_scrollViewer == null) _scrollViewer = FindScrollViewer(this);
            if (_scrollViewer == null || _scrollViewer.ScrollableHeight <= 0) return;
            if (y < 22 && _scrollViewer.VerticalOffset > 0) _scrollViewer.LineUp();
            else if (y > ActualHeight - 22 && _scrollViewer.VerticalOffset < _scrollViewer.ScrollableHeight) _scrollViewer.LineDown();
            else return;
            _lastScroll = DateTime.UtcNow;
        }

        private static ScrollViewer FindScrollViewer(DependencyObject root)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                var viewer = child as ScrollViewer ?? FindScrollViewer(child);
                if (viewer != null) return viewer;
            }
            return null;
        }
    }
}
