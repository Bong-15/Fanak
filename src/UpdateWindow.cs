using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Fanak
{
    internal sealed class UpdateWindow : Window
    {
        private readonly UpdateRelease _release;
        private readonly string _targetFolder;
        private readonly Func<string, Version, bool> _install;
        private readonly Button _action = new Button { Content = "다운로드 및 설치", MinWidth = 140, Margin = new Thickness(0, 0, 8, 0) };
        private readonly Button _later = new Button { Content = "나중에", MinWidth = 85 };
        private readonly TextBlock _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
        private readonly ProgressBar _progress = new ProgressBar { Height = 6, Minimum = 0, Visibility = Visibility.Collapsed };
        private CancellationTokenSource _cancel;
        private string _work;
        private bool _downloading, _installing;

        public UpdateWindow(UpdateRelease release, Func<string, Version, bool> install, Action skip, bool quiet)
        {
            _release = release; _install = install;
            string current = AppDomain.CurrentDomain.BaseDirectory;
            _targetFolder = UpdateService.SelectInstallDirectory(current, release.Version);
            bool relocate = !UpdatePackage.SameDirectory(current, _targetFolder);
            Title = "FoxDrop 업데이트"; Width = 480; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
            // Found in the background: it may appear, but not take the keyboard from whatever is being typed.
            Ui.Prepare(this, !quiet);
            var page = new StackPanel { Margin = new Thickness(20) };
            page.Children.Add(Ui.Heading("FoxDrop " + release.Version + " 업데이트"));
            page.Children.Add(Ui.Hint("현재 " + UpdateService.Current + " · 다운로드 " + (release.Size / 1048576.0).ToString("0") + " MB"));
            page.Children.Add(new TextBox { Text = release.Notes ?? "", IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 165, Margin = new Thickness(0, 12, 0, 0) });
            page.Children.Add(_status); page.Children.Add(_progress);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            _action.Style = Ui.Find("PrimaryButton"); buttons.Children.Add(_action); buttons.Children.Add(_later);
            var never = new Button { Content = "이 버전 건너뛰기", Margin = new Thickness(8, 0, 0, 0) };
            never.Click += (s, e) => { if (_downloading) return; skip(); Close(); };
            buttons.Children.Add(never);
            page.Children.Add(buttons);
            _status.Text = relocate
                ? "동기화 또는 네트워크 폴더에서 실행 중이므로 로컬 앱 폴더에 새 버전을 설치합니다. 기존 폴더와 서명은 유지됩니다."
                : "설정과 서명 보관함을 유지한 채 FoxDrop을 재시작합니다.";
            if (relocate) _action.Content = "로컬에 설치 및 업데이트";
            Content = page;
            _action.Click += async (s, e) => await Install();
            _later.Click += (s, e) => { if (_downloading) _cancel.Cancel(); else Close(); };
            Closing += (s, e) => { if (_downloading) { _cancel.Cancel(); e.Cancel = true; } };
            Closed += (s, e) => { if (!_installing && _work != null) UpdateService.TryCleanup(_work); };
        }

        private async Task Install()
        {
            if (_work == null)
            {
                _downloading = true; _cancel = new CancellationTokenSource(); _action.IsEnabled = false; _later.Content = "취소";
                _progress.Visibility = Visibility.Visible; _progress.Maximum = _release.Size; _progress.Value = 0; _progress.IsIndeterminate = false;
                _status.Text = "업데이트 다운로드 중…";
                try
                {
                    string folder = _targetFolder;
                    var progress = new Progress<long>(value =>
                    {
                        if (value < 0) { _progress.IsIndeterminate = true; _status.Text = "체크섬과 설치 파일 확인 중…"; }
                        else { _progress.Value = value; _status.Text = "다운로드 중 " + (100.0 * value / _release.Size).ToString("0") + "%"; }
                    });
                    _work = await Task.Run(() => UpdateService.Prepare(_release, folder, value => ((IProgress<long>)progress).Report(value), _cancel.Token));
                    _status.Text = "다운로드 및 무결성 검증 완료";
                    _action.Content = "설치 및 재시작";
                }
                catch (Exception ex) { _status.Text = _cancel.IsCancellationRequested ? "다운로드를 취소했습니다." : ex.Message; }
                finally
                {
                    _downloading = false; _cancel.Dispose(); _cancel = null; _action.IsEnabled = true; _later.Content = "나중에";
                    _progress.IsIndeterminate = false; _progress.Visibility = Visibility.Collapsed;
                }
            }
            if (_work == null) return;
            try
            {
                // Set this before the callback shuts down the application and closes its windows.
                _installing = true;
                if (!_install(_work, _release.Version)) { _installing = false; _status.Text = "진행 중인 변환과 편집 창을 마친 뒤 설치를 눌러 주세요."; }
            }
            catch (Exception ex) { _installing = false; _status.Text = ex.Message; }
        }
    }
}
