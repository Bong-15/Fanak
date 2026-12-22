using System;
using System.Windows;
using System.Windows.Controls;

namespace Fanak
{
    internal sealed class PdfWordWindow : Window
    {
        public PdfWordWindow(string[] files, Action<ConvertRequest> submit)
        {
            Title = "Fanak · PDF → Word";
            Width = 440; SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Ui.Prepare(this);
            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(Ui.Heading("Word 저장 방식"));
            var editable = new RadioButton { Content = "편집 가능한 Word", IsChecked = true, Margin = new Thickness(0, 16, 0, 5) };
            panel.Children.Add(editable);
            panel.Children.Add(Ui.Hint("단과 표의 읽는 순서를 복원하고 본문을 편집할 수 있습니다. 셀 배치가 불확실한 복잡한 표는 원본 이미지로 보존합니다."));
            var visual = new RadioButton { Content = "원본 레이아웃 보존", Margin = new Thickness(0, 16, 0, 5) };
            panel.Children.Add(visual);
            panel.Children.Add(Ui.Hint("PDF 각 페이지를 이미지로 넣어 원본의 디자인과 배치를 보존합니다. 본문 글자는 직접 편집할 수 없습니다."));
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
            var save = new Button { Content = "변환", Style = Ui.Find("PrimaryButton"), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
            var cancel = new Button { Content = "취소", IsCancel = true };
            save.Click += (s, e) => { submit(new ConvertRequest { Files = files, Format = visual.IsChecked == true ? "PDFLAYOUT" : "PDFDOCX" }); Close(); };
            cancel.Click += (s, e) => Close();
            row.Children.Add(save); row.Children.Add(cancel); panel.Children.Add(row);
            Content = panel;
        }
    }
}
