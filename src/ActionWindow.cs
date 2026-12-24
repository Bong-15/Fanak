using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Fanak
{
    // Every action for the given files as buttons, for the keyboard and for what the radial menu has no room for.
    internal sealed class ActionWindow : Window
    {
        private readonly Action<string[], string> _choose;
        private readonly TextBlock _name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly StackPanel _groups = new StackPanel();
        private string[] _files;

        public ActionWindow(string[] files, Action<string[], string> choose)
        {
            _choose = choose;
            Title = "작업 선택";
            Width = 680;
            SizeToContent = SizeToContent.Height;
            MaxHeight = Math.Max(400, SystemParameters.WorkArea.Height - 40);
            ResizeMode = ResizeMode.NoResize;
            Ui.Prepare(this);

            var root = new DockPanel { Margin = new Thickness(20) };
            var top = new DockPanel();
            var other = new Button { Content = "다른 파일 선택…", Margin = new Thickness(12, 0, 0, 0) };
            other.Click += (s, e) =>
            {
                string[] picked = PickFiles(this);
                if (picked != null) Load(picked);
            };
            DockPanel.SetDock(other, Dock.Right);
            top.Children.Add(other);
            _name.Style = Ui.Find("Heading");
            _name.VerticalAlignment = VerticalAlignment.Center;
            top.Children.Add(_name);
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);

            var close = new Button { Content = "닫기", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            close.Click += (s, e) => Close();
            DockPanel.SetDock(close, Dock.Bottom);
            root.Children.Add(close);
            root.Children.Add(new ScrollViewer { Content = _groups, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Content = root;

            AllowDrop = true;
            DragOver += (s, e) =>
            {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            Drop += (s, e) =>
            {
                e.Handled = true;
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                string[] dropped = paths == null ? new string[0] : paths.Where(File.Exists).ToArray();
                if (dropped.Length > 0) Load(dropped);
            };
            Load(files);
        }

        public static string[] PickFiles(Window owner)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "변환할 파일 선택", Multiselect = true, Filter = "모든 파일|*.*" };
            bool? picked = owner == null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
            return picked == true && dialog.FileNames.Length > 0 ? dialog.FileNames : null;
        }

        private void Load(string[] files)
        {
            _files = files;
            _name.Text = files.Length == 1 ? Path.GetFileName(files[0]) : Path.GetFileName(files[0]) + " 외 " + (files.Length - 1) + "개";
            _groups.Children.Clear();
            MenuPlan plan = Converter.Plan(files);
            if (plan.Formats.Count == 0)
            {
                TextBlock message = Ui.Hint((plan.Message ?? "").Replace("\n", " "));
                message.Margin = new Thickness(0, 18, 0, 6);
                _groups.Children.Add(message);
                return;
            }
            bool pdf = files.All(f => Converter.KindOf(f) == FileKind.Pdf);
            AddGroup("다른 형식으로 저장", plan, ActionGroup.Format, pdf);
            AddGroup("편집·도구", plan, ActionGroup.Edit, pdf);
        }

        private void AddGroup(string title, MenuPlan plan, ActionGroup group, bool pdf)
        {
            string[] actions = plan.Formats.Where(a => ActionInfo.GroupOf(a) == group).ToArray();
            if (actions.Length == 0) return;
            TextBlock heading = Ui.Hint(title);
            heading.Margin = new Thickness(0, 16, 0, 4);
            _groups.Children.Add(heading);
            var tiles = new UniformGrid { Columns = 3, Margin = new Thickness(-4, 0, -4, 0) };
            foreach (string action in actions)
            {
                string chosen = action;
                Button tile = Ui.Tile(ActionInfo.Title(action), ActionInfo.Description(action, pdf), () =>
                {
                    string[] files = _files;
                    Close();
                    _choose(files, chosen);
                }, ActionInfo.Icon(action));
                tile.Margin = new Thickness(4);
                tiles.Children.Add(tile);
            }
            _groups.Children.Add(tiles);
        }
    }
}
