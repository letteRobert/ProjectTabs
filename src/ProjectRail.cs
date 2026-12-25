using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ProjectTabs
{
    internal sealed partial class MainWindow
    {

        private DockPanel rail;
        private TextBox railSearch;
        private bool showProjectHistory;
        private readonly HashSet<string> expanded = new HashSet<string>();
        private readonly List<Button> members = new List<Button>();

        private static MainWindow[] Managers()
        {
            return Application.Current.Windows.Cast<Window>().Select(w => w.Tag).OfType<MainWindow>()
                .Where(m => !m.closed && m.rail != null).ToArray();
        }

        private static void RefreshAllRails()
        {
            foreach (var m in Managers()) m.RefreshRailProjects();
        }

        private void SetupRail()
        {
            rail = Find<DockPanel>("ProjectRail");
            railSearch = Find<TextBox>("RailSearch");
            Button("RailAdd", () => {
                var path = FolderPicker.Choose(View, CurrentPath, false);
                if (path != null) CreateFromFolders(new[] {path});
            });
            Button("OpenProjectsTab", () => ShowProjectList(false));
            Button("HistoryProjectsTab", () => ShowProjectList(true));
            Button("SortProjectRail", SortRail);
            railSearch.TextChanged += delegate { RefreshRailProjects(); };
            railSearch.KeyDown += (s,e) => {
                if (e.Key == Key.Escape) railSearch.Clear();
                else if (e.Key == Key.Enter)
                {
                    var match = VisibleProjects(railSearch.Text).FirstOrDefault();
                    if (match != null) Do(() => SwitchProject(match.Id));
                }
                else return;
                e.Handled = true;
            };
            RegisterDrop(rail, null);
            View.Activated += delegate {
                var bound = Program.Projects.Find(CurrentWorkspaceId);
                if (bound != null && bound.Archived) { Do(Snapshot); BindProject(null); }
                else RefreshRailProjects();
            };
            Find<Grid>("BrowserPage").SizeChanged += (s,e) => {
                foreach (var b in Find<StackPanel>("Commands").Children.OfType<Button>())
                {
                    var label = ((StackPanel)b.Content).Children.OfType<TextBlock>().Last();
                    if (b.ToolTip == null) b.ToolTip = label.Text;
                    label.Visibility = e.NewSize.Width < 800 && b.Name != "AttachProjectButton" ? Visibility.Collapsed : Visibility.Visible;
                }
            };
            RefreshRailProjects();
        }

        private void RegisterDrop(FrameworkElement node, string id)
        {
            node.AllowDrop = true;
            node.DragOver += (s,e) => {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
                e.Handled = true;
            };
            node.Drop += (s,e) => {
                e.Handled = true;
                e.Effects = DragDropEffects.Link;
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths == null) return;
                Do(() => {
                    var folders = paths.Where(Directory.Exists).ToArray();
                    if (folders.Length == 0) throw new ArgumentException("请拖入文件夹。");
                    if (id == null) CreateFromFolders(folders);
                    else AddRoots(id, folders);
                });
            };
        }

        private void CreateFromFolders(string[] folders)
        {
            var name = Prompt("新建项目", FolderName(folders[0]).TrimEnd(':'));
            if (name == null) return;
            var project = Program.Projects.Create(name, folders, 0);
            railSearch.Clear();
            SwitchProject(project.Id);
        }

        private void ChooseAdditionalFolder(string id)
        {
            var project = Program.Projects.Find(id);
            if (project == null) return;
            var folder = FolderPicker.Choose(View, project.Roots.FirstOrDefault() ?? CurrentPath, true);
            if (folder != null) AddRoots(id, new[] {folder});
        }

        internal void AttachFolders(string[] paths)
        {
            if (CurrentWorkspaceId != null) AddRoots(CurrentWorkspaceId, paths);
        }

        private void AddRoots(string id, string[] paths)
        {
            Program.Projects.ChangeRoots(id, paths);
            expanded.Add(id);
            RefreshAllRails();
            status.Text = "项目文件夹已更新 · " + Program.Projects.Find(id).Name;
        }

        private void ShowProjectList(bool history)
        {
            showProjectHistory = history;
            RefreshRailProjects();
        }

        private IEnumerable<Workspace> VisibleProjects(string term)
        {
            return SwitcherWindow.Match(term, null, true, preserveOrder: true)
                .Where(p => showProjectHistory
                    ? p.Id != CurrentWorkspaceId
                    : p.Id == CurrentWorkspaceId && !p.Archived);
        }

        private void RefreshRailProjects()
        {
            var term = railSearch.Text.Trim();
            Find<TextBlock>("RailHint").Visibility = term.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            StyleProjectTab(Find<Button>("OpenProjectsTab"), !showProjectHistory);
            StyleProjectTab(Find<Button>("HistoryProjectsTab"), showProjectHistory);
            var nodes = Find<StackPanel>("RailItems");
            nodes.Children.Clear();
            members.Clear();
            foreach (var project in VisibleProjects(term)) nodes.Children.Add(ProjectNode(project));
            if (nodes.Children.Count == 0)
            {
                var message = term.Length > 0 ? "没有匹配的项目" : showProjectHistory ? "暂无历史项目"
                    : "从历史项目打开，或点 ＋ 新建项目";
                nodes.Children.Add(Hint(message));
            }
            var currentProject = Program.Projects.Find(CurrentWorkspaceId);
            Find<Button>("SortProjectRail").IsEnabled = showProjectHistory
                ? VisibleProjects("").Take(2).Count() == 2
                : currentProject != null && currentProject.Roots.Count >= 2;
            HighlightFolders();
            SyncPanes(currentProject);
        }

        private void SortRail()
        {
            string currentId = CurrentWorkspaceId;
            bool history = showProjectHistory;
            var items = new List<ListBoxItem>();
            if (history)
            {
                foreach (var project in VisibleProjects(""))
                    items.Add(new ListBoxItem { Content = project.Name, Tag = project.Id });
            }
            else
            {
                var project = Program.Projects.Find(currentId);
                if (project == null) return;
                foreach (var folder in project.Roots)
                    items.Add(new ListBoxItem { Content = FolderName(folder), ToolTip = folder, Tag = folder });
            }
            if (items.Count < 2) return;

            var dialog = new Window { Title = history ? "历史项目排序" : "关联文件夹排序",
                Owner = View, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Width = 460, Height = 380, MinWidth = 350, MinHeight = 260 };
            var panel = new DockPanel { Margin = new Thickness(16) };
            var controls = new DockPanel { Margin = new Thickness(0,10,0,0) };
            DockPanel.SetDock(controls, Dock.Bottom);
            panel.Children.Add(controls);
            var list = new ListBox();
            foreach (var item in items) list.Items.Add(item);
            panel.Children.Add(list);
            dialog.Content = panel;

            var save = new Button { Content = "保存顺序", IsDefault = true, Padding = new Thickness(12,5,12,5) };
            var cancel = new Button { Content = "取消", IsCancel = true, Margin = new Thickness(6,0,0,0),
                Padding = new Thickness(12,5,12,5) };
            DockPanel.SetDock(cancel, Dock.Right);
            DockPanel.SetDock(save, Dock.Right);
            controls.Children.Add(cancel);
            controls.Children.Add(save);
            var moves = new StackPanel { Orientation = Orientation.Horizontal };
            controls.Children.Add(moves);
            var up = new Button { Content = "上移", Padding = new Thickness(10,5,10,5) };
            var down = new Button { Content = "下移", Padding = new Thickness(10,5,10,5), Margin = new Thickness(6,0,0,0) };
            moves.Children.Add(up);
            moves.Children.Add(down);
            Action<int> move = offset => {
                int from = list.SelectedIndex;
                int to = from + offset;
                if (from < 0 || to < 0 || to >= list.Items.Count) return;
                var item = list.Items[from];
                list.Items.RemoveAt(from);
                list.Items.Insert(to, item);
                list.SelectedIndex = to;
                list.ScrollIntoView(item);
            };
            up.Click += (s,e) => move(-1);
            down.Click += (s,e) => move(1);
            list.SelectionChanged += (s,e) => {
                up.IsEnabled = list.SelectedIndex > 0;
                down.IsEnabled = list.SelectedIndex >= 0 && list.SelectedIndex < list.Items.Count - 1;
            };
            list.SelectedIndex = 0;
            save.Click += (s,e) => dialog.DialogResult = true;
            if (dialog.ShowDialog() != true) return;
            var order = list.Items.OfType<ListBoxItem>().Select(item => (string)item.Tag).ToArray();
            if (history) Program.Projects.ReorderHistory(currentId, order);
            else Program.Projects.ReorderRoots(currentId, order);
            RefreshAllRails();
        }

        private static void StyleProjectTab(Button tab, bool selected)
        {
            tab.SetResourceReference(Control.BackgroundProperty, selected ? "Selected" : "Panel");
            tab.SetResourceReference(Control.ForegroundProperty, selected ? "SelectionText" : "Ink");
            tab.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
        }

        private static TextBlock Hint(string text)
        {
            var label = new TextBlock { Text = text, Margin = new Thickness(8,6,4,6), TextWrapping = TextWrapping.Wrap };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            return label;
        }

        private void HighlightFolders()
        {
            foreach (var button in members)
                button.SetResourceReference(Control.BackgroundProperty,
                    current != null && string.Equals(current.Path, (string)button.Tag, StringComparison.OrdinalIgnoreCase) ? "Selected" : "Panel");
        }
    }
}
