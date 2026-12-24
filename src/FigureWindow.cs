using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Fanak
{
    internal sealed class FigureWindow : Window
    {
        private readonly string[] _files;
        private readonly Action<ConvertRequest> _submit;
        private readonly ComboBox _width = new ComboBox { IsEditable = true, Width = 104, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 5, 6, 5) };
        private readonly ComboBox _dpi;
        private readonly ComboBox _format = new ComboBox { Width = 104, Padding = new Thickness(6, 5, 6, 5) };
        private readonly CheckBox _trim = new CheckBox { Content = "바깥 흰 여백 잘라내기", IsChecked = true, Margin = new Thickness(0, 14, 0, 0) };
        private readonly CheckBox _gray = new CheckBox { Content = "회색조로 저장", Margin = new Thickness(0, 8, 0, 0) };
        private readonly StackPanel _report = new StackPanel();
        private readonly Button _save;
        private readonly List<FigureSource> _sources = new List<FigureSource>();
        private bool _closed;

        public FigureWindow(string[] files, int defaultDpi, Action<ConvertRequest> submit)
        {
            _files = files;
            _submit = submit;
            Title = "논문 그림 내보내기";
            Width = 480;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            Ui.Prepare(this);

            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(new TextBlock { Text = files.Length == 1 ? Path.GetFileName(files[0]) : files.Length + "개 파일", Style = Ui.Find("Heading"), TextTrimming = TextTrimming.CharacterEllipsis });
            TextBlock hint = Ui.Hint("인쇄될 폭과 DPI에 맞춰 저장합니다. 단 폭은 저널마다 다르므로 투고 규정의 값을 넣으세요.");
            hint.Margin = new Thickness(0, 4, 0, 14);
            panel.Children.Add(hint);

            foreach (string width in new[] { "85", "120", "174" }) _width.Items.Add(width);
            _width.Text = "174";
            _dpi = Ui.DpiBox(Math.Max(300, defaultDpi).ToString(CultureInfo.InvariantCulture), false);
            _format.Items.Add("TIFF"); _format.Items.Add("PNG"); _format.SelectedIndex = 0;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Ui.Labeled("인쇄 폭 (mm)", _width));
            row.Children.Add(Ui.Labeled("DPI", _dpi));
            row.Children.Add(Ui.Labeled("저장 형식", _format));
            panel.Children.Add(row);
            panel.Children.Add(_trim);
            panel.Children.Add(_gray);

            Border card = Ui.Card(new ScrollViewer { Content = _report, MaxHeight = 190, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            card.Margin = new Thickness(0, 16, 0, 0);
            panel.Children.Add(card);

            StackPanel buttons = Ui.SaveCancelButtons(Save, Close);
            _save = (Button)buttons.Children[0];
            buttons.Margin = new Thickness(0, 18, 0, 0);
            panel.Children.Add(buttons);
            Content = panel;

            foreach (ComboBox box in new[] { _width, _dpi })
            {
                box.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((s, e) => UpdateReport()));
                box.SelectionChanged += (s, e) => Dispatcher.BeginInvoke(new Action(UpdateReport));
            }
            _trim.Checked += (s, e) => UpdateReport();
            _trim.Unchecked += (s, e) => UpdateReport();
            Closed += (s, e) => _closed = true;
            Loaded += (s, e) => InspectFiles();
            UpdateReport();
        }

        private async void InspectFiles()
        {
            foreach (string file in _files)
            {
                FigureSource source = await Task.Run(() => FigureExport.Inspect(file));
                if (_closed) return;
                _sources.Add(source);
                UpdateReport();
            }
        }

        internal bool TryOptions(out FigureOptions options)
        {
            options = null;
            double width;
            int? dpi;
            if (!double.TryParse(_width.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out width) || !(width >= FigureExport.MinWidthMm && width <= FigureExport.MaxWidthMm)) return false;
            if (!Ui.TryReadDpi(_dpi, out dpi) || !dpi.HasValue) return false;
            options = new FigureOptions { WidthMm = width, Dpi = dpi.Value, Format = (string)_format.SelectedItem, Gray = _gray.IsChecked == true, Trim = _trim.IsChecked == true };
            return true;
        }

        private void UpdateReport()
        {
            _report.Children.Clear();
            FigureOptions options;
            _save.IsEnabled = TryOptions(out options);
            if (options == null)
            {
                AddLine("인쇄 폭은 " + FigureExport.MinWidthMm + "~" + FigureExport.MaxWidthMm + " mm로 입력하세요. " + Ui.DpiError, Ui.ErrorBrush);
                return;
            }
            var ink = (Brush)Application.Current.FindResource("Ink");
            foreach (FigureSource source in _sources)
            {
                string name = _files.Length > 1 ? Path.GetFileName(source.File) + "\n" : "";
                if (source.Error != null) AddLine(name + source.Error, Ui.ErrorBrush);
                else if (source.IsPdf) AddLine(name + "쪽마다 " + options.Dpi + " DPI로 새로 그립니다. PDF 안에 든 사진은 원래 해상도를 넘지 못합니다.", ink);
                else
                {
                    int width = options.Trim ? source.Content.Width : source.Width, height = options.Trim ? source.Content.Height : source.Height;
                    double actual = FigureExport.EffectiveDpi(width, options.WidthMm);
                    string size = "인쇄 " + options.WidthMm.ToString("0.#", CultureInfo.InvariantCulture) + " × " + (options.WidthMm * height / width).ToString("0.#", CultureInfo.InvariantCulture) + " mm";
                    if (Math.Round(actual) >= options.Dpi) AddLine(name + size + "  ·  " + options.Dpi + " DPI 충족", ink);
                    else AddLine(name + size + "  ·  픽셀이 모자라 " + Math.Round(actual) + " DPI로 저장합니다. " + options.Dpi + " DPI가 되려면 폭을 " +
                        Math.Floor(width * 25.4 / options.Dpi) + " mm 이하로 줄이거나, 그림을 가로 " + FigureExport.TargetPixels(options.WidthMm, options.Dpi).ToString("N0", CultureInfo.InvariantCulture) + "픽셀 이상으로 다시 만드세요.", Ui.ErrorBrush);
                }
            }
            if (_sources.Count < _files.Length) AddLine("그림 크기를 확인하는 중… " + _sources.Count + " / " + _files.Length, (Brush)Application.Current.FindResource("Muted"));
        }

        private void AddLine(string text, Brush color)
        {
            TextBlock line = Ui.Hint(text);
            line.Foreground = color;
            line.Margin = new Thickness(0, _report.Children.Count == 0 ? 0 : 8, 0, 0);
            _report.Children.Add(line);
        }

        private void Save()
        {
            FigureOptions options;
            if (!TryOptions(out options)) return;
            _submit(new ConvertRequest { Files = _files, Format = Converter.FigureAction, Figure = options });
            Close();
        }
    }
}
