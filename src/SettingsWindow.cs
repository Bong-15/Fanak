using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fanak
{
    internal sealed class SettingsWindow : Window
    {
        public const int GeneralTab = 0;
        public const int GuideTab = 1;
        public const int SignatureTab = 2;
        private const int MaxHotkeyKeys = 3;
        private static readonly string Version = System.Diagnostics.FileVersionInfo.GetVersionInfo(System.Reflection.Assembly.GetExecutingAssembly().Location).ProductVersion;

        private readonly AppSettings _settings;
        private readonly Action _changed;
        private readonly Action _checkUpdate;
        private readonly TabControl _tabs;
        private readonly TextBlock _keyLabel;
        private readonly TextBlock _keyHint;
        private readonly TextBlock _guideKey;
        private readonly Button _changeKey;
        private readonly ComboBox _defaultDpi;
        private readonly TextBlock _dpiHint;
        private readonly TextBlock _startHint;
        private readonly List<int> _held = new List<int>();
        private bool _capturing;

        public SettingsWindow(AppSettings settings, int tab, Action changed, Action openLog, Action quit, Action checkUpdate = null)
        {
            _settings = settings;
            _changed = changed;
            _checkUpdate = checkUpdate;

            Title = "FoxDrop 설정";
            Width = 540;
            // Fixed, so the window does not jump in size from tab to tab.
            Height = Math.Min(660, Math.Max(400, SystemParameters.WorkArea.Height - 40));
            ResizeMode = ResizeMode.NoResize;
            Ui.Prepare(this);

            _keyLabel = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
            _keyHint = Ui.Hint("");
            _guideKey = new TextBlock { FontWeight = FontWeights.SemiBold };
            _changeKey = new Button { Content = "변경", Margin = new Thickness(12, 0, 0, 0) };
            _changeKey.Click += (s, e) => BeginCapture();
            _defaultDpi = Ui.DpiBox(settings.DefaultDpi.ToString(CultureInfo.InvariantCulture), false);
            _dpiHint = Ui.Hint("DPI 창이 처음 열릴 때의 값이자, PDF를 이미지로 바꿀 때의 해상도입니다.");
            _startHint = Ui.Hint("켜 두면 Windows에 로그인할 때 자동으로 실행됩니다.");

            _tabs = new TabControl();
            _tabs.Items.Add(new TabItem { Header = "일반", Content = Scrolling(BuildGeneral()) });
            _tabs.Items.Add(new TabItem { Header = "사용법", Content = Scrolling(BuildGuide()) });
            _tabs.Items.Add(new TabItem { Header = "서명", Content = Scrolling(new SignatureLibraryPanel(SignatureLibrary.Default)) });
            _tabs.Items.Add(new TabItem { Header = "정보", Content = Scrolling(BuildAbout(openLog, quit)) });
            _tabs.SelectedIndex = tab;

            var close = new Button { Content = "닫기", Style = Ui.Find("PrimaryButton"), IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
            close.Click += (s, e) => Close();
            var bottom = new Border { BorderBrush = (Brush)Application.Current.FindResource("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(20, 12, 20, 12), Child = close };

            var layout = new DockPanel();
            DockPanel.SetDock(bottom, Dock.Bottom);
            layout.Children.Add(bottom);
            layout.Children.Add(_tabs);
            Content = layout;

            ShowHotkey();

            PreviewKeyDown += OnPreviewKeyDown;
            PreviewKeyUp += OnPreviewKeyUp;
            Deactivated += (s, e) => CancelCapture();
            Closing += (s, e) => CommitDefaultDpi();
        }

        public void ShowTab(int tab)
        {
            _tabs.SelectedIndex = tab;
        }

        private static ScrollViewer Scrolling(UIElement content)
        {
            // Without its own weight the page inherits the bold of the selected tab header.
            return new ScrollViewer { Content = content, FontWeight = FontWeights.Normal, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        }

        // ---- General ----

        private UIElement BuildGeneral()
        {
            var page = new StackPanel { Margin = new Thickness(20, 18, 20, 8) };

            var keyRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 8) };
            keyRow.Children.Add(new Border { Style = Ui.Find("KeyChip"), Child = _keyLabel });
            keyRow.Children.Add(_changeKey);
            var reset = new Button { Content = "기본값으로", Margin = new Thickness(8, 0, 0, 0) };
            reset.Click += (s, e) => SetHotkey(AppSettings.DefaultHotkey);
            keyRow.Children.Add(reset);

            var key = new StackPanel();
            key.Children.Add(Ui.Heading("메뉴 호출 키"));
            key.Children.Add(keyRow);
            key.Children.Add(_keyHint);
            page.Children.Add(Ui.Card(key));

            var dpi = new StackPanel();
            dpi.Children.Add(Ui.Heading("기본 DPI"));
            _defaultDpi.Margin = new Thickness(0, 10, 0, 8);
            _defaultDpi.HorizontalAlignment = HorizontalAlignment.Left;
            _defaultDpi.LostKeyboardFocus += (s, e) => CommitDefaultDpi();
            _defaultDpi.SelectionChanged += (s, e) => Dispatcher.BeginInvoke(new Action(CommitDefaultDpi));
            dpi.Children.Add(_defaultDpi);
            dpi.Children.Add(_dpiHint);
            page.Children.Add(Ui.Card(dpi));

            var behavior = new StackPanel();
            behavior.Children.Add(Ui.Heading("앱 동작"));
            var notify = new CheckBox { Content = "변환이 끝나면 알림 표시", IsChecked = _settings.NotifyOnDone, Margin = new Thickness(0, 10, 0, 0) };
            notify.Checked += (s, e) => SetNotify(true);
            notify.Unchecked += (s, e) => SetNotify(false);
            behavior.Children.Add(notify);
            TextBlock notifyHint = Ui.Hint("변환에 실패하면 이 설정과 상관없이 항상 알려 줍니다.");
            notifyHint.Margin = new Thickness(0, 2, 0, 0);
            behavior.Children.Add(notifyHint);
            var start = new CheckBox { Content = "Windows 시작 시 자동 실행", IsChecked = AutoStart.IsEnabled, Margin = new Thickness(0, 12, 0, 0) };
            start.Checked += (s, e) => SetAutoStart(start, true);
            start.Unchecked += (s, e) => SetAutoStart(start, false);
            behavior.Children.Add(start);
            _startHint.Margin = new Thickness(0, 2, 0, 0);
            behavior.Children.Add(_startHint);
            var updates = new CheckBox { Content = "자동으로 최신 버전 확인", IsChecked = _settings.AutoCheckUpdates, Margin = new Thickness(0, 12, 0, 3) };
            updates.Checked += (s, e) => { _settings.AutoCheckUpdates = true; _settings.Save(); };
            updates.Unchecked += (s, e) => { _settings.AutoCheckUpdates = false; _settings.Save(); };
            behavior.Children.Add(updates);
            var check = new Button { Content = "업데이트 확인", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0), IsEnabled = _checkUpdate != null };
            check.Click += (s, e) => _checkUpdate();
            behavior.Children.Add(check);
            page.Children.Add(Ui.Card(behavior));
            return page;
        }

        private void SetNotify(bool enabled)
        {
            _settings.NotifyOnDone = enabled;
            _settings.Save();
        }

        private void SetAutoStart(CheckBox box, bool enabled)
        {
            try
            {
                AutoStart.Set(enabled);
            }
            catch (Exception ex)
            {
                if (!(ex is UnauthorizedAccessException || ex is SecurityException || ex is System.IO.IOException)) throw;
                _startHint.Text = "자동 실행 설정을 바꾸지 못했습니다: " + ex.Message;
                _startHint.Foreground = Ui.ErrorBrush;
            }
        }

        private void CommitDefaultDpi()
        {
            int? dpi;
            if (Ui.TryReadDpi(_defaultDpi, out dpi) && dpi.HasValue)
            {
                _dpiHint.Foreground = (Brush)Application.Current.FindResource("Muted");
                _dpiHint.Text = "DPI 창이 처음 열릴 때의 값이자, PDF를 이미지로 바꿀 때의 해상도입니다.";
                if (dpi.Value == _settings.DefaultDpi) return;
                _settings.DefaultDpi = dpi.Value;
                _settings.Save();
                return;
            }
            _dpiHint.Text = Ui.DpiError + " 이전 값 " + _settings.DefaultDpi + "을 유지합니다.";
            _dpiHint.Foreground = Ui.ErrorBrush;
            _defaultDpi.Text = _settings.DefaultDpi.ToString(CultureInfo.InvariantCulture);
        }

        // ---- Hotkey capture ----

        private void BeginCapture()
        {
            CommitDefaultDpi();
            _capturing = true;
            _held.Clear();
            _keyLabel.Text = "…";
            _changeKey.IsEnabled = false;
            _keyHint.Foreground = (Brush)Application.Current.FindResource("Muted");
            _keyHint.Text = "원하는 키를 누르세요. 최대 3개까지 조합할 수 있고, Esc를 누르면 취소됩니다.";
            Keyboard.Focus(_tabs);
        }

        private void CancelCapture()
        {
            if (!_capturing) return;
            _capturing = false;
            _changeKey.IsEnabled = true;
            ShowHotkey();
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!_capturing) return;
            e.Handled = true;

            Key key = e.Key;
            if (key == Key.System) key = e.SystemKey;
            else if (key == Key.ImeProcessed) key = e.ImeProcessedKey;
            else if (key == Key.DeadCharProcessed) key = e.DeadCharProcessedKey;

            if (key == Key.Escape)
            {
                CancelCapture();
                return;
            }
            if (HotkeyInfo.IsRejected(key))
            {
                _keyHint.Text = key + " 키는 쓸 수 없습니다. 다른 키를 누르세요.";
                _keyHint.Foreground = Ui.ErrorBrush;
                return;
            }

            int vk = HotkeyInfo.ToVirtualKey(key);
            if (vk != 0 && !_held.Contains(vk) && _held.Count < MaxHotkeyKeys) _held.Add(vk);
            if (_held.Count > 0) _keyLabel.Text = HotkeyInfo.Label(HotkeyInfo.Sorted(_held));
        }

        private void OnPreviewKeyUp(object sender, KeyEventArgs e)
        {
            if (!_capturing) return;
            e.Handled = true;
            if (_held.Count == 0) return;

            _capturing = false;
            _changeKey.IsEnabled = true;
            SetHotkey(HotkeyInfo.Sorted(_held));
            _changeKey.Focus();
        }

        private void SetHotkey(int[] keys)
        {
            _settings.HotkeyKeys = keys;
            _settings.Save();
            _changed();
            ShowHotkey();
        }

        private void ShowHotkey()
        {
            string label = HotkeyInfo.Label(_settings.HotkeyKeys);
            _keyLabel.Text = label;
            _guideKey.Text = label;

            string warning = HotkeyInfo.WarningFor(_settings.HotkeyKeys);
            _keyHint.Text = warning ?? "파일을 끄는 중에 이 키를 누르면 변환 메뉴가 열립니다.";
            _keyHint.Foreground = warning != null ? Ui.ErrorBrush : (Brush)Application.Current.FindResource("Muted");
        }

        // ---- Guide ----

        private UIElement BuildGuide()
        {
            var page = new StackPanel { Margin = new Thickness(20, 18, 20, 8) };

            var steps = new StackPanel();
            steps.Children.Add(Ui.Heading("이렇게 쓰세요"));
            steps.Children.Add(Step("1", "탐색기나 바탕 화면에서 파일을 끌기 시작합니다."));
            var keyStep = new StackPanel { Orientation = Orientation.Horizontal };
            keyStep.Children.Add(new TextBlock { Text = "끄는 중에 " });
            keyStep.Children.Add(_guideKey);
            keyStep.Children.Add(new TextBlock { Text = " 키를 누르면 메뉴가 열립니다." });
            steps.Children.Add(Step("2", keyStep));
            steps.Children.Add(Step("3", "원하는 항목 위에 놓습니다. 가운데에 놓으면 취소됩니다."));
            steps.Children.Add(Step("·", "끌기가 불편하면 트레이 아이콘을 오른쪽 단추로 눌러 \"파일 선택하여 변환…\"을 쓰세요."));
            page.Children.Add(Ui.Card(steps));

            page.Children.Add(Features("이미지", new[,]
            {
                { "형식 변환", "PNG, JPG, TIFF, BMP, GIF, WebP, HEIC로 저장합니다. 50% 축소도 있습니다." },
                { "논문 그림", "인쇄 폭(mm)과 DPI를 정해 TIFF·PNG로 저장합니다. 픽셀이 모자라면 실제 DPI를 알려 줍니다. PDF 그림도 됩니다." },
                { "PDF 만들기", "여러 장은 순서와 용지(원본 크기, A4)를 정해 한 파일로 합칩니다." },
                { "자르기 · DPI", "영역을 지정해 자르거나 해상도 값을 바꿉니다." },
                { "이미지 도구", "크기 조절, 용량 압축, 글자 인식(OCR), 여러 장 병합." },
                { "AI 배경 제거", "인물·사물만 남겨 투명 PNG로 저장합니다." },
                { "서명 추출", "흰 종이 배경을 지워 투명 PNG로 저장합니다." }
            }));
            page.Children.Add(Features("PDF", new[,]
            {
                { "병합", "두 개 이상을 순서대로 한 파일로 합칩니다." },
                { "페이지 편집", "순서 변경, 회전, 삭제, 선택 추출. 1-5, 8처럼 쪽 범위로 고를 수 있습니다." },
                { "서명 삽입", "서명 이미지를 원하는 위치와 크기로 넣습니다. 자주 쓰는 서명은 서명 탭에 보관하세요." },
                { "압축", "무손실, 균형, 최소 용량 중에서 고릅니다." },
                { "글자 인식", "스캔한 쪽에 보이지 않는 글자를 넣어 검색·복사할 수 있게 합니다." },
                { "암호", "아는 암호를 풀거나 새 암호를 겁니다." },
                { "내보내기", "이미지, Word, 텍스트, Markdown, 쪽별 PDF. 스캔본은 글자 인식을 시도하며 복잡한 배치는 달라질 수 있습니다." }
            }));
            page.Children.Add(Features("문서", new[,]
            {
                { "Markdown", "Word, PowerPoint, Excel, 한글, 텍스트 파일을 변환합니다. 그림은 옆 폴더에 담습니다." },
                { "PDF", "Word, PowerPoint, Excel, 한글이 설치된 PC에서 쓸 수 있습니다. 한글 파일은 열린 한글 창을 모두 닫고 변환하세요." },
                { "한글 ↔ Word", "한컴오피스가 필요하며 쪽 배치는 달라질 수 있습니다." },
                { "표 → Excel", ".csv와 .tsv를 XLSX로 저장합니다." }
            }));
            page.Children.Add(Features("영상·소리", new[,]
            {
                { "형식 변환", "MP4, MOV, WebM, GIF, MP3, WAV, 첫 프레임 PNG." },
                { "영상 줄이기", "720p·1080p 축소, 용량 압축, 소리 제거." }
            }));

            TextBlock note = Ui.Hint("결과는 원본과 같은 폴더에 저장됩니다. 원본은 바뀌지 않고, 같은 이름이 있으면 번호를 붙입니다.");
            note.Margin = new Thickness(2, 0, 2, 8);
            page.Children.Add(note);
            return page;
        }

        private static UIElement Features(string title, string[,] rows)
        {
            var features = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            features.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
            features.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < rows.GetLength(0); i++)
            {
                features.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var name = new TextBlock { Text = rows[i, 0], FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 8, 7) };
                TextBlock text = Ui.Hint(rows[i, 1]);
                text.Margin = new Thickness(0, 0, 0, 7);
                Grid.SetRow(name, i);
                Grid.SetRow(text, i);
                Grid.SetColumn(text, 1);
                features.Children.Add(name);
                features.Children.Add(text);
            }
            var box = new StackPanel();
            box.Children.Add(Ui.Heading(title));
            box.Children.Add(features);
            return Ui.Card(box);
        }

        private static UIElement Step(string number, string text)
        {
            return Step(number, new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        }

        private static UIElement Step(string number, UIElement content)
        {
            var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            var badge = new TextBlock { Text = number, FontWeight = FontWeights.Bold, Foreground = (Brush)Application.Current.FindResource("Accent"), Width = 20 };
            DockPanel.SetDock(badge, Dock.Left);
            row.Children.Add(badge);
            row.Children.Add(content);
            return row;
        }

        // ---- About ----

        private UIElement BuildAbout(Action openLog, Action quit)
        {
            var page = new StackPanel { Margin = new Thickness(20, 18, 20, 8) };

            var about = new DockPanel();
            var fox = new Image { Width = 64, Height = 64, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Top };
            using (Stream icon = Theme.OpenIconStream())
            {
                BitmapDecoder decoder = BitmapDecoder.Create(icon, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                fox.Source = decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
            }
            DockPanel.SetDock(fox, Dock.Left);
            about.Children.Add(fox);
            var aboutText = new StackPanel();
            aboutText.Children.Add(Ui.Heading("FoxDrop " + Version));
            TextBlock text = Ui.Hint("예전 이름은 Fanak(사막여우)입니다. 실행 파일과 설정 폴더는 업데이트가 이어지도록 예전 이름을 그대로 씁니다. 이 폴더만 복사하면 다른 PC에서도 설치 없이 실행됩니다. 파일은 PC 안에서만 처리하며 외부로 보내지 않습니다.");
            text.Margin = new Thickness(0, 6, 0, 0);
            aboutText.Children.Add(text);
            about.Children.Add(aboutText);
            page.Children.Add(Ui.Card(about));

            var actions = new StackPanel();
            actions.Children.Add(Ui.Heading("문제가 생겼을 때"));
            TextBlock hint = Ui.Hint("변환 기록에서 실패 원인을 볼 수 있습니다. 기록에는 파일 경로가 들어 있으니 다른 사람에게 보내기 전에 확인하세요.");
            hint.Margin = new Thickness(0, 6, 0, 10);
            actions.Children.Add(hint);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var log = new Button { Content = "변환 기록 열기" };
            log.Click += (s, e) => openLog();
            var exit = new Button { Content = "프로그램 종료", Margin = new Thickness(8, 0, 0, 0) };
            exit.Click += (s, e) => quit();
            var clear = new Button { Content = "기록 지우기", Margin = new Thickness(8, 0, 0, 0) };
            clear.Click += (s, e) =>
            {
                try { Log.Clear(); hint.Text = "변환 기록을 지웠습니다."; }
                catch (IOException ex) { hint.Text = "기록을 지우지 못했습니다: " + ex.Message; }
                catch (UnauthorizedAccessException ex) { hint.Text = "기록을 지우지 못했습니다: " + ex.Message; }
            };
            row.Children.Add(log);
            row.Children.Add(clear);
            row.Children.Add(exit);
            actions.Children.Add(row);
            page.Children.Add(Ui.Card(actions));
            return page;
        }
    }
}
