using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Fanak
{
    internal sealed class ImagePdfOptions
    {
        public bool FitA4;
        public double MarginMm;
    }

    internal sealed class ImagePdfWindow : Window
    {
        private const double A4MarginMm = 15;
        private readonly ReorderListBox _files = new ReorderListBox { MinHeight = 200, MaxHeight = 320 };
        private readonly Button _up = new Button { Content = "↑ 위로", Margin = new Thickness(0, 0, 0, 8) };
        private readonly Button _down = new Button { Content = "↓ 아래로" };
        private readonly TextBlock _output = Ui.Hint("");

        public ImagePdfWindow(string[] files, Action<ConvertRequest> submit)
        {
            Title = "이미지를 PDF로";
            Width = 500;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            Ui.Prepare(this);

            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(Ui.Heading(files.Length + "개의 이미지"));
            TextBlock hint = Ui.Hint("위에서부터 한 장이 한 쪽이 됩니다. 드래그하거나 버튼으로 순서를 바꾸세요.");
            hint.Margin = new Thickness(0, 4, 0, 12);
            panel.Children.Add(hint);

            foreach (string file in files.OrderBy(f => Path.GetFileName(f), NaturalOrder.Instance))
                _files.Items.Add(new ListBoxItem { Content = Path.GetFileName(file), Tag = file, ToolTip = file, Padding = new Thickness(8, 6, 8, 6), Cursor = Cursors.Hand });
            var order = new DockPanel();
            var direction = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
            direction.Children.Add(_up);
            direction.Children.Add(_down);
            DockPanel.SetDock(direction, Dock.Right);
            order.Children.Add(direction);
            order.Children.Add(_files);
            panel.Children.Add(order);

            var original = new RadioButton { Content = "이미지 크기 그대로", IsChecked = true };
            var a4 = new RadioButton { Content = "A4에 맞춤", Margin = new Thickness(18, 0, 0, 0) };
            var margin = new RadioButton { Content = "A4, 여백 " + A4MarginMm + " mm", Margin = new Thickness(18, 0, 0, 0) };
            var size = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
            size.Children.Add(original);
            size.Children.Add(a4);
            size.Children.Add(margin);
            panel.Children.Add(size);
            _output.Margin = new Thickness(0, 12, 0, 0);
            panel.Children.Add(_output);

            StackPanel buttons = Ui.SaveCancelButtons(() =>
            {
                submit(new ConvertRequest
                {
                    Files = _files.Items.Cast<ListBoxItem>().Select(item => (string)item.Tag).ToArray(),
                    Format = "PDF",
                    ImagePdf = new ImagePdfOptions { FitA4 = original.IsChecked != true, MarginMm = margin.IsChecked == true ? A4MarginMm : 0 }
                });
                Close();
            }, Close);
            buttons.Margin = new Thickness(0, 18, 0, 0);
            panel.Children.Add(buttons);
            Content = panel;

            _up.Click += (s, e) => _files.MoveSelected(-1);
            _down.Click += (s, e) => _files.MoveSelected(1);
            _files.SelectionChanged += (s, e) => UpdateControls();
            _files.OrderChanged += UpdateControls;
            _files.SelectedIndex = 0;
        }

        private void UpdateControls()
        {
            int index = _files.SelectedIndex;
            _up.IsEnabled = index > 0;
            _down.IsEnabled = index >= 0 && index < _files.Items.Count - 1;
            _output.Text = "저장 위치: " + Converter.UniquePath((string)((ListBoxItem)_files.Items[0]).Tag, "", "pdf");
        }
    }
}
