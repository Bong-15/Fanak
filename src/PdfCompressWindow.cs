using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Fanak
{
    internal sealed class PdfCompressWindow : Window
    {
        private readonly RadioButton _lossless = new RadioButton { Content = "무손실 (권장)", IsChecked = true };
        private readonly RadioButton _balanced = new RadioButton { Content = "균형 (JPEG 품질 85)" };
        private readonly RadioButton _small = new RadioButton { Content = "최소 용량 (JPEG 품질 60)" };

        public PdfCompressWindow(string[] files, Action<ConvertRequest> submit)
        {
            Title = "PDF 압축";
            Width = 470;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            Ui.Prepare(this);

            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(Ui.Heading(files.Length == 1 ? Path.GetFileName(files[0]) : files.Length + "개의 PDF 파일"));
            long bytes = files.Where(File.Exists).Sum(f => new FileInfo(f).Length);
            TextBlock size = Ui.Hint("원본 크기: " + FormatSize(bytes));
            size.Margin = new Thickness(0, 3, 0, 14);
            panel.Children.Add(size);
            AddOption(panel, _lossless, "이미지 품질은 그대로 두고 PDF 내부 구조와 무손실 데이터를 압축합니다.");
            AddOption(panel, _balanced, "압축할 수 있는 이미지의 JPEG 품질을 조절합니다.");
            AddOption(panel, _small, "이미지를 더 강하게 압축하므로 화질이 낮아질 수 있습니다.");
            panel.Children.Add(Ui.Hint("텍스트와 벡터 그래픽은 유지합니다. 이미 압축된 PDF는 용량이 줄지 않을 수 있습니다."));
            var compress = new Button { Content = "압축", Style = Ui.Find("PrimaryButton"), IsDefault = true };
            var cancel = new Button { Content = "취소", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            buttons.Children.Add(compress);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);
            Content = panel;
            compress.Click += (s, e) =>
            {
                PdfCompression mode = _small.IsChecked == true ? PdfCompression.Small : _balanced.IsChecked == true ? PdfCompression.Balanced : PdfCompression.Lossless;
                submit(new ConvertRequest { Files = files, Format = Converter.CompressAction, Compression = mode });
                Close();
            };
            cancel.Click += (s, e) => Close();
        }

        private static void AddOption(StackPanel panel, RadioButton button, string explanation)
        {
            panel.Children.Add(button);
            TextBlock hint = Ui.Hint(explanation);
            hint.Margin = new Thickness(20, 4, 0, 12);
            panel.Children.Add(hint);
        }

        internal static string FormatSize(long bytes)
        {
            if (bytes >= 1024 * 1024) return (bytes / 1048576.0).ToString("0.##") + " MB";
            if (bytes >= 1024) return (bytes / 1024.0).ToString("0.##") + " KB";
            return bytes + " B";
        }
    }
}
