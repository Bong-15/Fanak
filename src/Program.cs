using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace Fanak
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            UpdatePackage.EnableLongPaths();
            // Fanak.exe --convert PNG [--dpi 300] [--resample] [--crop x,y,w,h] file1 file2 ...
            if (args.Length >= 3 && args[0] == "--convert") return ExitNow(RunCli(args));
            if (args.Length == 1 && args[0] == "--version") { Console.WriteLine(UpdateService.Current); return 0; }

            // Fanak.exe --quit closes the running instance.
            if (args.Length == 1 && args[0] == "--quit")
            {
                Signal(TrayApp.QuitEventName);
                return 0;
            }

            bool isFirst;
            using (var mutex = new Mutex(true, @"Local\Fanak.SingleInstance", out isFirst))
            {
                if (!isFirst)
                {
                    // Opening the exe again is the easiest way back to a tray app, so show its settings.
                    Signal(TrayApp.ShowSettingsEventName);
                    return 0;
                }
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                Theme.Apply(app);
                using (new TrayApp(app))
                {
                    app.Run();
                }
                GC.KeepAlive(mutex);
            }
            return ExitNow(0);
        }

        private static void Signal(string eventName)
        {
            using (var signal = new EventWaitHandle(false, EventResetMode.AutoReset, eventName)) signal.Set();
        }

        // After rendering a PDF, the Windows PDF engine never finishes unloading and a normal exit spins
        // forever. Every file is closed by this point, so nothing is lost by skipping that step.
        private static int ExitNow(int code)
        {
            OfficePdf.StopActive();
            Native.TerminateProcess(Native.GetCurrentProcess(), (uint)code);
            return code;
        }

        private static int RunCli(string[] args)
        {
            var request = new ConvertRequest { Format = args[1] };
            var files = new List<string>();
            var signatures = new List<PdfSignaturePlacement>();
            var resize = new ImageResizeOptions();
            var imageCompress = new ImageCompressOptions();
            var imageMerge = new ImageMergeOptions();
            for (int i = 2; i < args.Length; i++)
            {
                if (args[i] == "--dpi" && i + 1 < args.Length) request.Dpi = int.Parse(args[++i], CultureInfo.InvariantCulture);
                else if (args[i] == "--resample") request.Resample = true;
                else if (args[i] == "--crop" && i + 1 < args.Length)
                {
                    int[] v = args[++i].Split(',').Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
                    request.Crop = new Int32Rect(v[0], v[1], v[2], v[3]);
                }
                else if (args[i] == "--pages" && i + 1 < args.Length)
                {
                    try
                    {
                        request.PdfPages = args[++i].Split(',').Select(value =>
                        {
                            string[] parts = value.Split(':');
                            if (parts.Length > 2) throw new FormatException();
                            return new PdfPageEdit { Number = int.Parse(parts[0], CultureInfo.InvariantCulture), Rotation = parts.Length == 2 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : 0 };
                        }).ToArray();
                    }
                    catch (FormatException) { Log.Write("페이지 번호 또는 회전 각도가 올바르지 않습니다."); return 1; }
                    catch (OverflowException) { Log.Write("페이지 번호 또는 회전 각도가 올바르지 않습니다."); return 1; }
                }
                else if (args[i] == "--extract") request.ExtractPages = true;
                else if (args[i] == "--compression" && i + 1 < args.Length)
                {
                    if (!Enum.TryParse(args[++i], true, out request.Compression)) { Log.Write("PDF 압축 옵션이 올바르지 않습니다."); return 1; }
                }
                else if (args[i] == "--threshold" && i + 1 < args.Length)
                {
                    if (!int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out request.SignatureThreshold)) { Log.Write("서명 배경 기준이 올바르지 않습니다."); return 1; }
                }
                else if (args[i] == "--keep-canvas") request.TrimSignature = false;
                else if (args[i] == "--signature" && i + 1 < args.Length) request.SignatureFile = args[++i];
                else if (args[i] == "--placement" && i + 1 < args.Length)
                {
                    try
                    {
                        string[] parts = args[++i].Split(',');
                        if (parts.Length != 5) throw new FormatException();
                        signatures.Add(new PdfSignaturePlacement { Page = int.Parse(parts[0], CultureInfo.InvariantCulture),
                            X = double.Parse(parts[1], CultureInfo.InvariantCulture), Y = double.Parse(parts[2], CultureInfo.InvariantCulture),
                            Width = double.Parse(parts[3], CultureInfo.InvariantCulture), Height = double.Parse(parts[4], CultureInfo.InvariantCulture) });
                    }
                    catch (FormatException) { Log.Write("PDF 서명 위치가 올바르지 않습니다."); return 1; }
                    catch (OverflowException) { Log.Write("PDF 서명 위치가 올바르지 않습니다."); return 1; }
                }
                else if (args[i] == "--size" && i + 1 < args.Length)
                {
                    string[] dimensions = args[++i].Split(',');
                    if (dimensions.Length != 2 || !int.TryParse(dimensions[0], out resize.Width) || !int.TryParse(dimensions[1], out resize.Height)) { Log.Write("이미지 크기 옵션이 올바르지 않습니다."); return 1; }
                }
                else if (args[i] == "--stretch") resize.KeepAspect = false;
                else if (args[i] == "--output-format" && i + 1 < args.Length)
                {
                    string target = args[++i].ToUpperInvariant();
                    resize.Format = imageCompress.Format = imageMerge.Format = target == "JPEG" ? "JPG" : target;
                }
                else if (args[i] == "--quality" && i + 1 < args.Length)
                {
                    if (!int.TryParse(args[++i], out imageCompress.Quality)) { Log.Write("JPEG 품질 옵션이 올바르지 않습니다."); return 1; }
                }
                else if (args[i] == "--target-kb" && i + 1 < args.Length)
                {
                    long kb;
                    if (!long.TryParse(args[++i], out kb)) { Log.Write("목표 용량이 올바르지 않습니다."); return 1; }
                    imageCompress.TargetKb = kb;
                }
                else if (args[i] == "--layout" && i + 1 < args.Length)
                {
                    if (!Enum.TryParse(args[++i], true, out imageMerge.Layout)) { Log.Write("이미지 배치 옵션이 올바르지 않습니다."); return 1; }
                }
                else if (args[i] == "--columns" && i + 1 < args.Length)
                {
                    if (!int.TryParse(args[++i], out imageMerge.Columns)) { Log.Write("격자 열 수가 올바르지 않습니다."); return 1; }
                }
                else if (args[i] == "--gap" && i + 1 < args.Length)
                {
                    if (!int.TryParse(args[++i], out imageMerge.Gap)) { Log.Write("이미지 간격이 올바르지 않습니다."); return 1; }
                }
                else if (args[i] == "--image-dpi" && i + 1 < args.Length)
                {
                    if (!int.TryParse(args[++i], out imageMerge.Dpi)) { Log.Write("이미지 DPI가 올바르지 않습니다."); return 1; }
                }
                else if (args[i] == "--labels") imageMerge.Labels = true;
                else if (args[i] == "--transparent") imageMerge.Transparent = true;
                else if (args[i] == "--ocr-language" && i + 1 < args.Length) request.OcrLanguage = args[++i];
                else files.Add(args[i]);
            }
            request.Files = files.ToArray();
            request.SignaturePlacements = signatures.ToArray();
            request.ImageResize = resize;
            request.ImageCompress = imageCompress;
            request.ImageMerge = imageMerge;

            int failures = 0;
            try
            {
                foreach (string output in Converter.Run(request, (file, ex) =>
                {
                    failures++;
                    Log.Write("변환 실패: " + file + " - " + ex.Message);
                }))
                {
                    Log.Write("변환 완료: " + output);
                }
            }
            catch (ArgumentException ex)
            {
                failures++;
                Log.Write("변환 실패: " + ex.Message);
            }
            return failures == 0 ? 0 : 1;
        }
    }

    // Conversions run one at a time on their own thread, so the mouse hook on the UI thread never lags.
    internal sealed class ConversionQueue
    {
        private readonly BlockingCollection<ConvertRequest> _jobs = new BlockingCollection<ConvertRequest>();
        private readonly Thread _thread;
        private volatile bool _stopping;

        public event Action<ConvertRequest, List<string>, int, string> BatchFinished;

        public ConversionQueue()
        {
            _thread = new Thread(Work) { IsBackground = true, Name = "Fanak conversions" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        public void Enqueue(ConvertRequest request)
        {
            _jobs.Add(request);
        }

        private void Work()
        {
            foreach (ConvertRequest job in _jobs.GetConsumingEnumerable())
            {
                if (_stopping) return;
                int failed = 0;
                string firstError = null;
                var outputs = new List<string>();
                try
                {
                    outputs = Converter.Run(job, (file, ex) =>
                    {
                        failed++;
                        if (firstError == null) firstError = ex.Message;
                        Log.Write("변환 실패: " + file + " - " + ex.Message);
                    });
                }
                catch (Exception ex)
                {
                    failed++;
                    firstError = ex.Message;
                    Log.Write("변환 실패: " + ex.Message);
                }
                outputs.ForEach(output => Log.Write("변환 완료: " + output));

                var handler = BatchFinished;
                if (handler != null && !_stopping) handler(job, outputs, failed, firstError);
            }
        }

        public void Stop()
        {
            _stopping = true;
            _jobs.CompleteAdding();
            _thread.Join(TimeSpan.FromSeconds(3));
        }
    }

    internal sealed class TrayApp : IDisposable
    {
        public const string QuitEventName = @"Local\Fanak.Quit";
        public const string ShowSettingsEventName = @"Local\Fanak.ShowSettings";
        private const int MaxTrayText = 63;
        private const int MaxBalloonText = 250;

        private readonly Application _app;
        private readonly Dispatcher _dispatcher;
        private readonly AppSettings _settings;
        private readonly MouseWatcher _watcher;
        private readonly RadialWindow _window;
        private readonly ConversionQueue _queue;
        private readonly WinForms.NotifyIcon _tray;
        private readonly DispatcherTimer _hideTimer;
        private readonly StatusWindow _status;
        // What the work since the queue was last empty has produced, reported together when it empties again.
        private readonly List<string> _outputs = new List<string>();
        private CancellationTokenSource _cancel = new CancellationTokenSource();
        private SettingsWindow _settingsWindow;
        private string _firstError;
        private string _note;
        private int _failed;
        private int _pending;
        private bool _checkingUpdates;
        private UpdateWindow _updateWindow;
        private readonly DispatcherTimer _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };

        public TrayApp(Application app)
        {
            _app = app;
            _dispatcher = Dispatcher.CurrentDispatcher;
            _settings = AppSettings.Load();

            _window = new RadialWindow();
            // Leaves the drop callback first, because Explorer stays blocked until it returns.
            _window.FormatChosen += (files, format) =>
                _dispatcher.BeginInvoke(new Action(() => OnFormatChosen(files, format)));

            _status = new StatusWindow(CancelAll, OpenLog);
            _queue = new ConversionQueue();
            _queue.BatchFinished += (job, outputs, failed, error) =>
                _dispatcher.BeginInvoke(new Action(() => OnBatchFinished(job, outputs, failed, error)));

            // The drop arrives just after the button is released, so hiding has to wait a moment.
            _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _hideTimer.Tick += (s, e) =>
            {
                _hideTimer.Stop();
                _window.Dismiss();
            };

            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add("설정", null, (s, e) => ShowSettings(SettingsWindow.GeneralTab));
            menu.Items.Add("사용법", null, (s, e) => ShowSettings(SettingsWindow.GuideTab));
            menu.Items.Add("서명 관리", null, (s, e) => ShowSettings(SettingsWindow.SignatureTab));
            menu.Items.Add("변환 기록 열기", null, (s, e) => OpenLog());
            menu.Items.Add("업데이트 확인", null, (s, e) => CheckUpdates(true));
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add("종료", null, (s, e) => _app.Shutdown());
            _tray = new WinForms.NotifyIcon
            {
                Icon = LoadTrayIcon(),
                ContextMenuStrip = menu,
                Visible = true
            };
            _tray.DoubleClick += (s, e) => ShowSettings(SettingsWindow.GeneralTab);
            SetStatus("대기 중");

            _watcher = new MouseWatcher { Hotkey = _settings.HotkeyKeys };
            _watcher.HotkeyDragStarted += () => _dispatcher.BeginInvoke(new Action(() =>
            {
                _hideTimer.Stop();
                _window.ShowAtCursor();
            }));
            _watcher.ButtonReleased += () => _dispatcher.BeginInvoke(new Action(() =>
            {
                if (_window.IsVisible) _hideTimer.Start();
            }));

            WaitForSignal(QuitEventName, () => _app.Shutdown());
            WaitForSignal(ShowSettingsEventName, () => ShowSettings(SettingsWindow.GeneralTab));

            try
            {
                AutoStart.RefreshPath();
            }
            catch (Exception ex)
            {
                if (!(ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is IOException)) throw;
                Log.Write("자동 실행 경로 갱신 실패: " + ex.Message);
            }

            Log.Write("앱 시작");
            if (_settings.IsFirstRun)
            {
                _settings.Save();
                ShowSettings(SettingsWindow.GuideTab);
            }
            else if (_settings.NotifyOnDone)
            {
                ShowBalloon("Fanak 변환기 실행 중", "파일을 끌다가 " + HotkeyInfo.Label(_settings.HotkeyKeys) + " 키를 누르면 메뉴가 열립니다.", WinForms.ToolTipIcon.None);
            }
            _updateTimer.Tick += (s, e) => { _updateTimer.Interval = TimeSpan.FromHours(8); if (_settings.AutoCheckUpdates) CheckUpdates(false); };
            _updateTimer.Start();
        }

        private void WaitForSignal(string eventName, Action action)
        {
            var signal = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
            ThreadPool.RegisterWaitForSingleObject(signal, (state, timedOut) =>
                _dispatcher.BeginInvoke(action), null, Timeout.Infinite, false);
        }

        private void ShowSettings(int tab)
        {
            if (_settingsWindow != null)
            {
                _settingsWindow.ShowTab(tab);
                _settingsWindow.Activate();
                return;
            }
            _settingsWindow = new SettingsWindow(_settings, tab,
                () => _watcher.Hotkey = _settings.HotkeyKeys, OpenLog, () => _app.Shutdown(), () => CheckUpdates(true));
            _settingsWindow.Closed += (s, e) => _settingsWindow = null;
            _settingsWindow.Show();
        }

        private async void CheckUpdates(bool manual)
        {
            if (_updateWindow != null) { if (manual) _updateWindow.Activate(); return; }
            if (_checkingUpdates) return;
            _checkingUpdates = true;
            try
            {
                var release = await Task.Run(() => UpdateService.Check(CancellationToken.None));
                if (release == null) { if (manual) MessageBox.Show("현재 최신 버전입니다.", "Fanak 업데이트"); return; }
                _updateWindow = new UpdateWindow(release, InstallUpdate);
                _updateWindow.Closed += (s, e) => _updateWindow = null;
                _updateWindow.Show();
            }
            catch (Exception ex) { Log.Write("업데이트 확인 실패: " + ex.Message); if (manual) MessageBox.Show(ex.Message, "Fanak 업데이트"); }
            finally { _checkingUpdates = false; }
        }

        private bool InstallUpdate(string work, Version version)
        {
            if (_pending != 0 || _app.Windows.Cast<Window>().Any(w => w.IsVisible && w != _window && w != _status && w != _settingsWindow && w != _updateWindow)) return false;
            _settings.Save();
            string destination = Path.GetDirectoryName(Path.GetFullPath(work));
            if (!UpdatePackage.SameDirectory(destination, AppDomain.CurrentDomain.BaseDirectory))
            {
                string settings = Path.Combine(destination, "settings.ini");
                if (!File.Exists(settings)) _settings.SaveToNew(settings);
            }
            UpdateService.StartInstaller(AppDomain.CurrentDomain.BaseDirectory, work, version);
            _app.Shutdown();
            return true;
        }

        private void OnFormatChosen(string[] files, string format)
        {
            _hideTimer.Stop();
            if (format == Converter.DpiAction)
            {
                new DpiWindow(files, _settings.DefaultDpi, Submit).Show();
            }
            else if (format == Converter.CropAction)
            {
                OpenImageEditor(files[0], "자르기", image => new CropWindow(files[0], image, Submit));
            }
            else if (format == Converter.MergeAction)
            {
                new PdfMergeWindow(files, Submit).Show();
            }
            else if (format == Converter.PageEditAction)
            {
                new PdfPageWindow(files[0], Submit).Show();
            }
            else if (format == Converter.CompressAction)
            {
                new PdfCompressWindow(files, Submit).Show();
            }
            else if (format == Converter.SignatureAction)
            {
                OpenImageEditor(files[0], "서명 추출", image => new SignatureWindow(files[0], image, Submit));
            }
            else if (format == Converter.PdfSignAction)
            {
                string pdf = files.First(f => Converter.KindOf(f) == FileKind.Pdf);
                string signature = files.FirstOrDefault(f => Converter.KindOf(f) == FileKind.Image);
                new PdfSignWindow(pdf, signature, Submit).Show();
            }
            else if (format == Converter.ImageToolsAction)
            {
                new ImageToolsWindow(files, action => OpenImageTool(files, action)).Show();
            }
            else if (format == "PDFDOCX")
            {
                new PdfWordWindow(files, Submit).Show();
            }
            else if (format == "BACKGROUND" && files.Length == 1)
            {
                new BackgroundWindow(files[0], Submit).Show();
            }
            else
            {
                Submit(new ConvertRequest { Files = files, Format = format, PdfDpi = _settings.DefaultDpi });
            }
        }

        private void Submit(ConvertRequest request)
        {
            string title;
            switch (request.Format)
            {
                case Converter.KeepFormat: title = "저장 중"; break;
                case Converter.MergeAction: title = "PDF 병합 중"; break;
                case Converter.PageEditAction: title = request.ExtractPages ? "PDF 페이지 추출 중" : "PDF 페이지 편집 중"; break;
                case Converter.CompressAction: title = "PDF 압축 중"; break;
                case Converter.SignatureAction: title = "서명 추출 중"; break;
                case Converter.PdfSignAction: title = "PDF 서명 삽입 중"; break;
                case Converter.ResizeAction: title = "이미지 크기 조절 중"; break;
                case Converter.ImageCompressAction: title = "이미지 압축 중"; break;
                case Converter.OcrAction: title = "텍스트 인식 중"; break;
                case Converter.ImageMergeAction: title = "이미지 병합 중"; break;
                default: title = Converter.Label(request.Format) + " 처리 중"; break;
            }
            if (_pending == 0)
            {
                _cancel.Dispose();
                _cancel = new CancellationTokenSource();
                _outputs.Clear();
                _firstError = null;
                _note = null;
                _failed = 0;
                _status.BeginWork(title, request.Files[0]);
            }
            _pending++;
            SetStatus("변환 중…");
            request.Cancel = _cancel.Token;
            request.FileStarted = (file, index, total) => _dispatcher.BeginInvoke(new Action(() =>
            {
                _status.SetTitle(title);
                _status.SetFile(file, index, total, _pending - 1);
            }));
            _queue.Enqueue(request);
        }

        private void CancelAll()
        {
            _cancel.Cancel();
            OfficePdf.StopActive();
        }

        private void OpenImageTool(string[] files, string action)
        {
            switch (action)
            {
                case Converter.ResizeAction:
                    OpenImageEditor(files[0], "이미지 크기 조절", image => new ImageResizeWindow(files, image, Submit));
                    break;
                case Converter.ImageCompressAction: new ImageCompressWindow(files, Submit).Show(); break;
                case Converter.OcrAction: new ImageOcrWindow(files, Submit).Show(); break;
                case Converter.ImageMergeAction: new ImageMergeWindow(files, _settings.DefaultDpi, Submit).Show(); break;
            }
        }

        // Large images decode off the UI thread so the mouse hook does not stall the whole system's pointer.
        private void OpenImageEditor(string file, string name, Func<BitmapSource, Window> create)
        {
            Task.Run(() => Converter.LoadUpright(file)).ContinueWith(task =>
            {
                if (task.IsFaulted)
                {
                    string message = task.Exception.GetBaseException().Message;
                    Log.Write(name + " 창 열기 실패: " + file + " - " + message);
                    _status.ShowFailed(0, 1, message, null);
                    return;
                }
                create(task.Result).Show();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private void OnBatchFinished(ConvertRequest job, List<string> outputs, int failed, string error)
        {
            _pending--;
            _outputs.AddRange(outputs);
            _failed += failed;
            if (_firstError == null) _firstError = error;
            if (job.Dpi.HasValue) _note = job.Dpi.Value + " DPI로 저장된 것을 확인했습니다.";
            if (job.CompressionBefore > 0)
                _note = PdfCompressWindow.FormatSize(job.CompressionBefore) + " → " + PdfCompressWindow.FormatSize(job.CompressionAfter) +
                    " (" + (100.0 * (job.CompressionBefore - job.CompressionAfter) / job.CompressionBefore).ToString("0.#") + "% 감소)";
            if (_pending > 0) return;

            SetStatus("대기 중");
            string last = _outputs.LastOrDefault();
            if (_failed > 0) _status.ShowFailed(_outputs.Count, _failed, _firstError, last);
            else if (_cancel.IsCancellationRequested) _status.ShowCancelled(_outputs.Count, last);
            else if (_outputs.Count > 0 && _settings.NotifyOnDone) _status.ShowDone(_outputs.ToList(), _note);
            else _status.HideCard();
        }

        private void ShowBalloon(string title, string text, WinForms.ToolTipIcon icon)
        {
            _tray.ShowBalloonTip(5000, title, text.Length > MaxBalloonText ? text.Substring(0, MaxBalloonText) : text, icon);
        }

        private void SetStatus(string status)
        {
            string text = "Fanak 변환기 - " + status;
            _tray.Text = text.Length > MaxTrayText ? text.Substring(0, MaxTrayText) : text;
        }

        private static void OpenLog()
        {
            if (File.Exists(Log.FilePath)) Process.Start("notepad.exe", "\"" + Log.FilePath + "\"");
        }

        private static Drawing.Icon LoadTrayIcon()
        {
            using (Stream stream = Theme.OpenIconStream())
            {
                return new Drawing.Icon(stream, WinForms.SystemInformation.SmallIconSize);
            }
        }

        public void Dispose()
        {
            _watcher.Dispose();
            _hideTimer.Stop();
            _updateTimer.Stop();
            _tray.Visible = false;
            _tray.Dispose();
            _cancel.Cancel();
            _queue.Stop();
            Log.Write("앱 종료");
        }
    }
}
