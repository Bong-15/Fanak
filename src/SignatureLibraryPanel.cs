using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Fanak
{
    internal sealed class SignatureNameDialog : Window
    {
        private readonly TextBox _name;
        private readonly TextBlock _error = Ui.Hint("");
        private readonly Func<string, RegisteredSignature> _save;
        public RegisteredSignature Result { get; private set; }

        internal SignatureNameDialog(string action, string initialName, BitmapSource image, Func<string, RegisteredSignature> save)
        {
            _save = save;
            Title = action;
            Width = 410;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            Ui.Prepare(this);
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var panel = new StackPanel { Margin = new Thickness(20) };
            if (image != null)
                panel.Children.Add(new Border { Height = 112, Background = Ui.Checkerboard(), BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Padding = new Thickness(8), Child = new Image { Source = image, Stretch = Stretch.Uniform }, Margin = new Thickness(0, 0, 0, 12) });
            panel.Children.Add(Ui.Heading("서명 이름"));
            _name = new TextBox { Text = initialName, MaxLength = 80, Padding = new Thickness(7), Margin = new Thickness(0, 6, 0, 0) };
            panel.Children.Add(_name);
            _error.Foreground = Ui.ErrorBrush;
            _error.Margin = new Thickness(0, 6, 0, 0);
            panel.Children.Add(_error);
            var buttons = Ui.SaveCancelButtons(Confirm, Close);
            ((Button)buttons.Children[0]).Content = action == "서명 등록" ? "등록" : "변경";
            buttons.Margin = new Thickness(0, 12, 0, 0);
            panel.Children.Add(buttons);
            Content = panel;
            ContentRendered += (s, e) => { _name.Focus(); _name.SelectAll(); };
        }

        private void Confirm()
        {
            try
            {
                Result = _save(_name.Text);
                DialogResult = true;
            }
            catch (Exception ex) { _error.Text = ex.Message; }
        }

        public static RegisteredSignature Register(Window owner, SignatureLibrary library, string name, BitmapSource image)
        {
            return Show(owner, new SignatureNameDialog("서명 등록", name, image, value => library.Register(value, image)));
        }

        public static RegisteredSignature Rename(Window owner, SignatureLibrary library, RegisteredSignature entry, BitmapSource image)
        {
            return Show(owner, new SignatureNameDialog("이름 변경", entry.Name, image, value => library.Rename(entry.Name, value)));
        }

        private static RegisteredSignature Show(Window owner, SignatureNameDialog dialog)
        {
            if (owner != null) dialog.Owner = owner;
            return dialog.ShowDialog() == true ? dialog.Result : null;
        }

        public static string ChooseImage(Window owner, string directory = null)
        {
            var dialog = new OpenFileDialog { Title = "추출한 서명 이미지 선택", Filter = "이미지 파일|*.png;*.jpg;*.jpeg;*.jfif;*.bmp;*.tif;*.tiff;*.gif;*.webp;*.heic;*.heif;*.ico|모든 파일|*.*" };
            if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory)) dialog.InitialDirectory = directory;
            return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
        }
    }

    internal sealed class SignatureLibraryPanel : StackPanel
    {
        private readonly SignatureLibrary _library;
        private readonly ListBox _list = new ListBox { Height = 145, DisplayMemberPath = "Name" };
        private readonly Image _preview = new Image { Stretch = Stretch.Uniform };
        private readonly TextBlock _status = Ui.Hint("");
        private readonly Button _add = new Button { Content = "서명 등록" };
        private readonly Button _rename = new Button { Content = "이름 변경" };
        private readonly Button _remove = new Button { Content = "등록 삭제" };
        private bool _loading;

        public SignatureLibraryPanel(SignatureLibrary library)
        {
            _library = library;
            Margin = new Thickness(20, 18, 20, 8);
            Children.Add(Ui.Heading("서명 보관함"));
            TextBlock hint = Ui.Hint("자주 사용하는 서명 이미지를 등록하면 PDF 서명 삽입에서 바로 선택할 수 있습니다. 서명은 현재 Windows 계정의 로컬 폴더에 저장됩니다.");
            hint.Margin = new Thickness(0, 4, 0, 12);
            Children.Add(hint);
            Children.Add(_list);
            Children.Add(new Border { Height = 112, Background = Ui.Checkerboard(), BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), Padding = new Thickness(8), Child = _preview, Margin = new Thickness(0, 10, 0, 10) });
            var buttons = new WrapPanel();
            foreach (Button button in new[] { _add, _rename, _remove })
            {
                button.Margin = new Thickness(0, 0, 6, 6);
                buttons.Children.Add(button);
            }
            _add.Style = Ui.Find("PrimaryButton");
            Children.Add(buttons);
            _status.Margin = new Thickness(0, 3, 0, 0);
            Children.Add(_status);

            _list.SelectionChanged += (s, e) => UpdatePreview();
            _add.Click += (s, e) => Add();
            _rename.Click += (s, e) => Rename();
            _remove.Click += (s, e) => Remove();
            Loaded += (s, e) => { _library.Changed += OnChanged; Refresh(null); };
            Unloaded += (s, e) => _library.Changed -= OnChanged;
            UpdateControls();
        }

        private RegisteredSignature Selected { get { return _list.SelectedItem as RegisteredSignature; } }

        private void OnChanged() { Refresh(null); }

        private void Refresh(string name)
        {
            try
            {
                if (name == null && Selected != null) name = Selected.Name;
                RegisteredSignature[] entries = _library.List();
                _list.ItemsSource = entries;
                _list.SelectedItem = entries.FirstOrDefault(e => e.Name == name) ?? entries.FirstOrDefault();
                _status.Text = entries.Length == 0 ? "아직 등록된 서명이 없습니다." : entries.Length + "개 서명 등록됨";
            }
            catch (Exception ex) { _status.Text = "서명 보관함을 읽을 수 없습니다. " + ex.Message; }
            UpdateControls();
        }

        private void UpdatePreview()
        {
            var entry = Selected;
            _preview.Source = null;
            if (entry != null)
            {
                try { _preview.Source = Converter.LoadUpright(entry.FilePath); }
                catch (Exception ex) { _status.Text = "이미지를 열 수 없습니다. " + ex.Message; }
            }
            UpdateControls();
        }

        private void UpdateControls()
        {
            _add.IsEnabled = !_loading;
            _rename.IsEnabled = _remove.IsEnabled = !_loading && Selected != null;
        }

        private async void Add()
        {
            string file = SignatureNameDialog.ChooseImage(Window.GetWindow(this));
            if (file == null) return;
            _loading = true;
            UpdateControls();
            try
            {
                BitmapSource image = await Task.Run(() => Converter.LoadUpright(file));
                if (!IsLoaded) return;
                RegisteredSignature entry = SignatureNameDialog.Register(Window.GetWindow(this), _library, Path.GetFileNameWithoutExtension(file), image);
                if (entry != null) Refresh(entry.Name);
            }
            catch (Exception ex) { _status.Text = "서명을 불러올 수 없습니다. " + ex.Message; }
            finally { _loading = false; UpdateControls(); }
        }

        private void Rename()
        {
            var entry = Selected;
            if (entry == null) return;
            RegisteredSignature renamed = SignatureNameDialog.Rename(Window.GetWindow(this), _library, entry, _preview.Source as BitmapSource);
            if (renamed != null) Refresh(renamed.Name);
        }

        private void Remove()
        {
            var entry = Selected;
            if (entry == null) return;
            if (MessageBox.Show(Window.GetWindow(this), "‘" + entry.Name + "’ 서명을 보관함에서 삭제할까요?", "등록 삭제", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            try { _library.Remove(entry.Name); }
            catch (Exception ex) { _status.Text = "등록된 서명을 삭제할 수 없습니다. " + ex.Message; }
        }
    }
}
