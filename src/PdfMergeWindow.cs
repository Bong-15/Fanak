using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Fanak
{
    internal sealed class PdfMergeWindow : Window
    {
        private readonly ReorderListBox _files = new ReorderListBox { MinHeight = 200, MaxHeight = 340 };
        private readonly Button _up = new Button { Content = "↑ 위로", Margin = new Thickness(0, 0, 0, 8) };
        private readonly Button _down = new Button { Content = "↓ 아래로" };
        private readonly TextBlock _output;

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

            _up.Click += (s, e) => _files.MoveSelected(-1);
            _down.Click += (s, e) => _files.MoveSelected(1);
            _files.SelectionChanged += (s, e) => UpdateControls();
            _files.OrderChanged += UpdateControls;
            _files.SelectedIndex = 0;
            merge.Click += (s, e) =>
            {
                submit(new ConvertRequest { Files = _files.Items.Cast<ListBoxItem>().Select(item => (string)item.Tag).ToArray(), Format = Converter.MergeAction });
                Close();
            };
            cancel.Click += (s, e) => Close();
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
