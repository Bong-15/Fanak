using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Animation;
using Ellipse = System.Windows.Shapes.Ellipse;
using System.Windows.Threading;

namespace Fanak
{
    // The card in the screen corner that follows conversions from start to finish. Tray balloons can't hold buttons.
    // It never takes focus, because the user is usually busy in another window.
    internal sealed class StatusWindow : Window
    {
        private const double CardWidth = 360;
        private const double ShadowSpace = 14;
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        // A conversion that ends sooner than this needs no progress card, only the result.
        private static readonly TimeSpan ShowDelay = TimeSpan.FromMilliseconds(500);
        private static readonly TimeSpan DoneStays = TimeSpan.FromSeconds(8);
        private static readonly TimeSpan CancelledStays = TimeSpan.FromSeconds(4);

        private readonly Action _cancel;
        private readonly Action _openLog;
        private readonly TextBlock _title = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _name = new TextBlock { Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _detail = new TextBlock { FontSize = 12, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap, MaxHeight = 72, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly ProgressBar _bar = new ProgressBar { Height = 5, Margin = new Thickness(0, 10, 0, 0), BorderThickness = new Thickness(0) };
        private readonly Ellipse _ring = new Ellipse { Width = 48, Height = 48, StrokeThickness = 2.5, StrokeDashArray = new DoubleCollection { 9.5, 9.5 }, StrokeDashCap = PenLineCap.Round, Visibility = Visibility.Collapsed, RenderTransformOrigin = new Point(.5, .5) };
        private readonly RotateTransform _ringRotation = new RotateTransform();
        private readonly TextBlock _markText = new TextBlock { Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        // Says how it ended by shape as well as colour.
        private readonly Border _mark = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), BorderBrush = Brushes.White, BorderThickness = new Thickness(1.5), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Collapsed };
        private static readonly Brush DoneBrush = new SolidColorBrush(Color.FromRgb(0x2E, 0x7D, 0x32));
        private static readonly Brush PartialBrush = new SolidColorBrush(Color.FromRgb(0xB2, 0x6A, 0x00));
        private static readonly Brush FailedBrush = new SolidColorBrush(Color.FromRgb(0xC6, 0x28, 0x28));
        private static readonly Brush CancelledBrush = new SolidColorBrush(Color.FromRgb(0x5C, 0x5C, 0x66));
        private readonly StackPanel _buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        private readonly Button _closeButton;
        private readonly DispatcherTimer _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private readonly DispatcherTimer _showTimer = new DispatcherTimer { Interval = ShowDelay };
        private readonly DispatcherTimer _hideTimer = new DispatcherTimer();
        private readonly Stopwatch _elapsed = new Stopwatch();
        private string _progress = "";
        private string _pages = "";
        private bool _cancelling;

        public StatusWindow(Action cancel, Action openLog)
        {
            _cancel = cancel;
            _openLog = openLog;

            Title = "Fanak 변환기";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            SizeToContent = SizeToContent.Height;
            Width = CardWidth + ShadowSpace * 2;
            FontFamily = new FontFamily("Segoe UI, Malgun Gothic");
            FontSize = 13;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            var ink = (Brush)Application.Current.FindResource("Ink");
            var muted = (Brush)Application.Current.FindResource("Muted");
            _title.Foreground = ink;
            _name.Foreground = ink;
            _detail.Foreground = muted;
            _bar.Foreground = (Brush)Application.Current.FindResource("Accent");
            _bar.Background = (Brush)Application.Current.FindResource("Line");
            _ring.Stroke = _bar.Foreground;
            _ring.RenderTransform = _ringRotation;

            _closeButton = new Button { Content = "✕", ToolTip = "닫기", MinWidth = 0, Width = 26, Height = 26, Padding = new Thickness(0), FontSize = 11, BorderBrush = Brushes.Transparent, Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Top };
            _closeButton.Click += (s, e) => HideCard();

            var words = new StackPanel { Margin = new Thickness(12, 0, 6, 0) };
            words.Children.Add(_title);
            words.Children.Add(_name);
            words.Children.Add(_detail);

            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition());
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = new Image { Source = Theme.LargeIcon, Width = 40, Height = 40, VerticalAlignment = VerticalAlignment.Top };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
            Grid.SetColumn(words, 1);
            Grid.SetColumn(_closeButton, 2);
            var badge = new Grid { Width = 48, Height = 48, VerticalAlignment = VerticalAlignment.Top };
            icon.VerticalAlignment = VerticalAlignment.Center;
            _mark.Child = _markText;
            badge.Children.Add(icon); badge.Children.Add(_ring); badge.Children.Add(_mark);
            top.Children.Add(badge);
            top.Children.Add(words);
            top.Children.Add(_closeButton);

            var body = new StackPanel();
            body.Children.Add(top);
            body.Children.Add(_bar);
            body.Children.Add(_buttons);

            Content = new Border
            {
                Background = Brushes.White,
                BorderBrush = (Brush)Application.Current.FindResource("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(16, 14, 14, 14),
                Margin = new Thickness(ShadowSpace),
                Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.2, Color = Color.FromRgb(0x1B, 0x26, 0x36) },
                Child = body
            };

            _clock.Tick += (s, e) => ShowProgress();
            _showTimer.Tick += (s, e) =>
            {
                _showTimer.Stop();
                ShowCard();
            };
            _hideTimer.Tick += (s, e) => HideCard();
            // Someone reaching for a button shouldn't have it vanish under the pointer.
            MouseEnter += (s, e) => _hideTimer.Stop();
            MouseLeave += (s, e) =>
            {
                if (_hideTimer.Interval > TimeSpan.Zero && !_clock.IsEnabled && IsVisible) _hideTimer.Start();
            };
            SizeChanged += (s, e) => PlaceInCorner();
            SourceInitialized += (s, e) =>
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                Native.SetWindowLong(hwnd, GWL_EXSTYLE, Native.GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
            };
        }

        public void BeginWork(string title, string firstFile)
        {
            _hideTimer.Stop();
            _hideTimer.Interval = TimeSpan.Zero;
            _cancelling = false;
            _title.Text = title;
            SetName(firstFile);
            _progress = "";
            _pages = "";
            _bar.Visibility = Visibility.Visible;
            _bar.IsIndeterminate = true;
            _ring.Visibility = Visibility.Visible;
            _mark.Visibility = Visibility.Collapsed;
            _ringRotation.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.5)) { RepeatBehavior = RepeatBehavior.Forever });
            _closeButton.Visibility = Visibility.Collapsed;
            SetButtons(new Button[] { MakeButton("취소", false, RequestCancel) });
            _elapsed.Restart();
            _clock.Start();
            ShowProgress();
            if (IsVisible) return;
            _showTimer.Start();
        }

        public void SetTitle(string title)
        {
            if (!_cancelling) _title.Text = title;
        }

        // Counted by file. Word and Hangul don't report how far along they are, so one file has no percentage to show.
        public void SetFile(string file, int index, int total, int jobsWaiting)
        {
            if (_cancelling) return;
            SetName(file);
            _pages = "";
            _progress = total > 1 ? index + " / " + total + "개" : "";
            if (jobsWaiting > 0) _progress += (_progress.Length > 0 ? " · " : "") + "대기 " + jobsWaiting + "건";
            _bar.IsIndeterminate = total <= 1;
            if (total > 1)
            {
                _bar.Maximum = total;
                _bar.Value = index - 1;
            }
            ShowProgress();
        }

        public void SetPage(int page, int pages)
        {
            if (_cancelling) return;
            _pages = page + " / " + pages + "쪽";
            if (_bar.IsIndeterminate || _progress.Length == 0)
            {
                _bar.IsIndeterminate = false;
                _bar.Maximum = pages;
                _bar.Value = page - 1;
            }
            ShowProgress();
        }

        private void ShowProgress()
        {
            string clock = (int)_elapsed.Elapsed.TotalMinutes + ":" + _elapsed.Elapsed.Seconds.ToString("00");
            _detail.Text = _cancelling
                ? "진행 중인 파일을 멈추고 있습니다. 조금 걸릴 수 있습니다."
                : (_progress.Length > 0 ? _progress + " · " : "") + (_pages.Length > 0 ? _pages + " · " : "") + clock;
        }

        private void RequestCancel()
        {
            _cancelling = true;
            _title.Text = "취소하는 중";
            ShowProgress();
            foreach (object button in _buttons.Children) ((Button)button).IsEnabled = false;
            _cancel();
        }

        public void ShowDone(IList<string> outputs, string note)
        {
            string last = outputs[outputs.Count - 1];
            var buttons = new List<Button>();
            if (outputs.Count == 1) buttons.Add(MakeButton("파일 열기", true, () => OpenFile(last)));
            buttons.Add(MakeButton("폴더 열기", outputs.Count > 1, () => OpenFolder(last)));
            Finish("저장 완료", outputs.Count == 1 ? Path.GetFileName(last) : outputs.Count + "개 파일", note, buttons, DoneStays, "✓", DoneBrush);
        }

        public void ShowFailed(int succeeded, int failed, string error, string lastOutput, Action retry = null)
        {
            var buttons = new List<Button>();
            if (retry != null) buttons.Add(MakeButton("다시 시도", true, () => { HideCard(); retry(); }));
            buttons.Add(MakeButton("변환 기록", false, _openLog));
            if (lastOutput != null) buttons.Add(MakeButton("폴더 열기", false, () => OpenFolder(lastOutput)));
            string summary = succeeded > 0 ? "성공 " + succeeded + "개, 실패 " + failed + "개" : failed > 1 ? failed + "개 파일" : "";
            // Nothing else records that this happened, so it waits to be read.
            Finish(succeeded > 0 ? "일부 실패" : "변환 실패", summary, error, buttons, TimeSpan.Zero, "!", succeeded > 0 ? PartialBrush : FailedBrush);
        }

        public void ShowCancelled(int kept, string lastOutput)
        {
            var buttons = new List<Button>();
            if (lastOutput != null) buttons.Add(MakeButton("폴더 열기", false, () => OpenFolder(lastOutput)));
            Finish("변환 취소", kept > 0 ? "이미 끝난 " + kept + "개는 남겨 두었습니다." : "저장된 파일은 없습니다.", null, buttons, CancelledStays, "–", CancelledBrush);
        }

        public void HideCard()
        {
            _showTimer.Stop();
            _hideTimer.Stop();
            _clock.Stop();
            _elapsed.Stop();
            Hide();
        }

        private void Finish(string title, string name, string detail, IList<Button> buttons, TimeSpan stays, string mark, Brush color)
        {
            _showTimer.Stop();
            _clock.Stop();
            _elapsed.Stop();
            _title.Text = title;
            SetName(name);
            _detail.Text = detail ?? "";
            _detail.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
            _bar.IsIndeterminate = false;
            _bar.Visibility = Visibility.Collapsed;
            _ringRotation.BeginAnimation(RotateTransform.AngleProperty, null);
            _ring.Visibility = Visibility.Collapsed;
            _markText.Text = mark;
            _mark.Background = color;
            _mark.Visibility = Visibility.Visible;
            _closeButton.Visibility = Visibility.Visible;
            SetButtons(buttons);
            ShowCard();

            _hideTimer.Stop();
            _hideTimer.Interval = stays;
            if (stays > TimeSpan.Zero && !IsMouseOver) _hideTimer.Start();
        }

        private void SetName(string name)
        {
            string shown = name != null && Path.IsPathRooted(name) ? Path.GetFileName(name) : name;
            _name.Text = shown ?? "";
            _name.ToolTip = string.IsNullOrEmpty(shown) ? null : shown;
            _name.Visibility = string.IsNullOrEmpty(shown) ? Visibility.Collapsed : Visibility.Visible;
            _detail.Visibility = Visibility.Visible;
        }

        private void SetButtons(IList<Button> buttons)
        {
            _buttons.Children.Clear();
            _buttons.Margin = new Thickness(0, buttons.Count > 0 ? 10 : 0, 0, 0);
            foreach (Button button in buttons) _buttons.Children.Add(button);
        }

        private Button MakeButton(string label, bool primary, Action action)
        {
            var button = new Button { Content = label, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(12, 4, 12, 4) };
            if (primary) button.Style = Ui.Find("PrimaryButton");
            button.Click += (s, e) => action();
            return button;
        }

        private void OpenFile(string path)
        {
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                HideCard();
            }
            catch (Win32Exception ex)
            {
                Log.Write("파일 열기 실패: " + path + " - " + ex.Message);
                _detail.Text = "이 파일을 열 프로그램을 찾지 못했습니다.";
                _detail.Visibility = Visibility.Visible;
            }
        }

        private void OpenFolder(string path)
        {
            Process.Start("explorer.exe", "/select,\"" + path + "\"");
            HideCard();
        }

        private void ShowCard()
        {
            Show();
            PlaceInCorner();
        }

        private void PlaceInCorner()
        {
            Rect area = SystemParameters.WorkArea;
            Left = area.Right - ActualWidth;
            Top = area.Bottom - ActualHeight;
        }
    }
}
