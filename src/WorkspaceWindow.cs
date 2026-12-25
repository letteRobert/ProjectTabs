using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace ProjectTabs
{
    internal sealed partial class MainWindow
    {
        internal string CurrentWorkspaceId { get; private set; }
        internal int SelectedTab { get { return tabs.IndexOf(singleTab); } }
        internal int MissingCount { get { return tabs.Count(t => t.Missing); } }
        private readonly DispatcherTimer snapshotTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };

        private string[] lastSnapshot;
        private int lastSelection;

        private void BindProject(Workspace project)
        {
            snapshotTimer.Stop();
            if (project == null || project.Id != CurrentWorkspaceId)
            {
                lastSnapshot = project == null ? null : project.Tabs.ToArray();
                lastSelection = project == null ? -1 : project.SelectedIndex;
            }
            if (project == null || CurrentWorkspaceId != project.Id)
                layout = project == null || project.Layout == null ? new PaneLayout() : project.Layout.Copy();
            CurrentWorkspaceId = project == null ? null : project.Id;
            if (rail != null)
            {
                RefreshRailProjects();
                UpdateButtons();
            }
            Find<Button>("SaveProjectButton").Content = project == null ? "存为项目" : "更新快照";
            View.Title = (project == null ? "" : project.Name + " · ") + "文件夹管理器";
#if PROJECT_PREVIEW
            View.Title += "   4.1.0 预览";
#endif
        }

        private void SetupProjects(Workspace project)
        {
            BindProject(project);
            SetupRail();
            var button = Find<Button>("ProjectButton");
            button.Click += delegate {
                var menu = WindowsAppearance.CreateContextMenu();
                if (CurrentWorkspaceId != null)
                    AddMenu(menu, "添加文件夹…", () => ChooseAdditionalFolder(CurrentWorkspaceId));
                AddMenu(menu, "项目切换器", SwitcherWindow.Toggle).InputGestureText =
                    Program.Projects.Settings.RunInTray ? Program.Projects.Settings.SwitcherHotkey : "";
                AddMenu(menu, CurrentWorkspaceId == null ? "存为项目…" : "更新项目快照", SaveProject).InputGestureText = "Ctrl+Shift+S";
                if (CurrentWorkspaceId != null)
                    AddMenu(menu, "另存为新项目…", () => SaveAsWorkspace());
                menu.PlacementTarget = button;
                menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                menu.IsOpen = true;
            };
            snapshotTimer.Tick += delegate {
                snapshotTimer.Stop();
                try { Snapshot(); }
                catch (Exception error) { status.Text = "项目保存失败：" + error.Message; }
            };
            View.Deactivated += delegate {
                snapshotTimer.Stop();
                if (!closed && CurrentWorkspaceId != null) snapshotTimer.Start();
            };
            View.Closing += delegate {
                snapshotTimer.Stop();
                Do(Snapshot);
            };
            View.Closed += delegate { if (Program.Host != null) Program.Host.WindowClosed(); };
        }

        private void Snapshot()
        {
            if (CurrentWorkspaceId == null || current == null) return;
            var paths = tabs.Select(t => t.Path).ToArray();
            // An unchanged secondary window must not overwrite a newer snapshot on close.
            if (lastSnapshot != null && lastSelection == SelectedTab && lastSnapshot.SequenceEqual(paths)) return;
            Program.Projects.UpdateSnapshot(CurrentWorkspaceId, paths, SelectedTab);
            lastSnapshot = paths;
            lastSelection = SelectedTab;
        }

        private void SaveProject()
        {
            if (CurrentWorkspaceId == null) SaveAsWorkspace();
            else { Snapshot(); status.Text = "项目快照已更新"; }
        }

        private bool SaveAsWorkspace()
        {
            string name = "";
            while ((name = Prompt("项目名称", name)) != null)
            {
                try { name = WorkspacesStore.ValidateName(name); }
                catch (ArgumentException error) { MessageBox.Show(View, error.Message); continue; }
                var target = Program.Projects.FindByName(name);
                if (target != null)
                {
                    var answer = MessageBox.Show(View, "已存在项目“" + name + "”。选择“是”覆盖，“否”改名。", "项目重名",
                        MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.No);
                    if (answer == MessageBoxResult.No) continue;
                    if (answer != MessageBoxResult.Yes) return false;
                    var owner = BoundWindow(target.Id);
                    if (owner != null && owner != this)
                    {
                        MessageBox.Show(View, "该项目正在其他窗口打开，请先关闭该窗口或改名。");
                        continue;
                    }
                }
                if (target == null || target.Id != CurrentWorkspaceId) Snapshot();
                var paths = tabs.Select(t => t.Path);
                if (target == null) target = Program.Projects.Create(name, paths, SelectedTab);
                else
                {
                    Program.Projects.UpdateSnapshot(target.Id, paths, SelectedTab);
                    Program.Projects.MarkUsed(target.Id);
                }
                showProjectHistory = false;
                railSearch.Clear();
                BindProject(target);
                status.Text = "已保存项目：" + target.Name;
                return true;
            }
            return false;
        }

        private static MainWindow BoundWindow(string id)
        {
            return Application.Current.Windows.Cast<Window>().Select(w => w.Tag).OfType<MainWindow>()
                .FirstOrDefault(m => !m.closed && m.CurrentWorkspaceId == id);
        }

        internal void SwitchProject(string id)
        {
            if (CurrentWorkspaceId == id) { Program.Projects.MarkUsed(id); RefreshRailProjects(); return; }
            if (CurrentWorkspaceId == null) Save(); else Snapshot();
            var owner = BoundWindow(id);
            if (owner != null) owner.Snapshot();
            Program.Projects.MarkUsed(id);
            var target = Program.Projects.Find(id);
            if (target == null) throw new InvalidOperationException("项目已删除。");
            var next = target.Tabs.Select(path => new FolderTab(path) { Missing = !System.IO.Directory.Exists(path) }).ToList();
            if (next.Count == 0) next.Add(new FolderTab(target.Roots.FirstOrDefault() ?? DefaultFolder()));
            LeaveSplit();
            tabs.Clear();
            tabs.AddRange(next);
            showProjectHistory = false;
            railSearch.Clear();
            BindProject(target);
            Select(tabs[Math.Max(0, Math.Min(target.SelectedIndex, tabs.Count - 1))]);
            if (layout.Split) EnterSplit();
        }

        internal static MainWindow OpenWorkspace(string id, bool separate = false)
        {
            var manager = BoundWindow(id);
            if (manager != null && separate) manager.Snapshot();
            Program.Projects.MarkUsed(id);
            var project = Program.Projects.Find(id);
            if (project == null) throw new InvalidOperationException("项目已删除。");
            if (manager == null || separate)
            {
                manager = new MainWindow(Program.Session, project);
                manager.View.Show();
            }
            HotkeyHost.Bring(manager.View);
            return manager;
        }

        internal static void DeleteProject(Window owner, Workspace project)
        {
            if (MessageBox.Show(owner, "确认删除项目“" + project.Name + "”？只删除项目记录，保留所有文件和文件夹。",
                "删除项目", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            Program.Projects.Delete(project.Id);
            foreach (var manager in Managers().Where(m => m.CurrentWorkspaceId == project.Id))
                manager.BindProject(null);
            RefreshAllRails();
        }

        private Action<string[]> ProjectSettings(TabControl pages)
        {
            var page = Page(pages, "项目");
            var projectPage = pages.Items.Cast<TabItem>().Last();
            var settings = Program.Projects.Settings;
            var tray = Option(page, "常驻托盘（启用全局热键）", settings.RunInTray);
            
            var showHint = Option(page, "关闭最后一个窗口时再次提示（仅一次）", !settings.TrayHintSeen);
            var key = new TextBox { IsReadOnly = true, Text = settings.SwitcherHotkey, Padding = new Thickness(5) };
            var hint = new TextBlock { Text = "点击输入框后按下新的组合键", Margin = new Thickness(0,5,0,8) };
            Heading(page, "项目切换器快捷键");
            page.Children.Add(key);
            page.Children.Add(hint);
            Action<bool> conflict = failed => {
                hint.Text = failed ? Program.Host.RegistrationMessage : "点击输入框后按下新的组合键";
                key.BorderBrush = failed ? System.Windows.Media.Brushes.Red : SystemColors.ControlDarkBrush;
            };
            conflict(Program.Host != null && Program.Host.Conflict);
            key.PreviewKeyDown += (s,e) => {
                var k = e.Key == Key.System ? e.SystemKey : e.Key;
                if (k == Key.Tab || k == Key.Escape) return;
                var value = Chord(k, Keyboard.Modifiers);
                if (value == null || k == Key.LWin || k == Key.RWin) return;
                e.Handled = true;
                key.Text = value;
                conflict(false);
            };
            Heading(page, "已归档项目");
            var archived = new ListBox { Height = 130, DisplayMemberPath = "Name" };
            Action refreshList = () => archived.ItemsSource = Program.Projects.All.Where(w => w.Archived).ToList();
            refreshList();
            page.Children.Add(archived);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            page.Children.Add(row);
            foreach (string label in new[] { "取消归档", "删除项目" })
            {
                var action = new Button { Content = label, Margin = new Thickness(0,6,8,0), Padding = new Thickness(10,4,10,4) };
                row.Children.Add(action);
                action.Click += delegate {
                    var item = archived.SelectedItem as Workspace;
                    if (item == null) return;
                    Do(() => {
                        if (label == "取消归档") Program.Projects.SetArchived(item.Id, false);
                        else DeleteProject(Window.GetWindow(page), item);
                        refreshList();
                    });
                };
            }
            return reserved => {
                settings.TrayHintSeen = showHint.IsChecked != true;
                settings.RunInTray = tray.IsChecked == true;
                settings.SwitcherHotkey = key.Text;
                if (settings.RunInTray && reserved.Contains(key.Text))
                    throw new ArgumentException("项目切换器与其他快捷键重复。");
                var saved = Program.Projects.Settings;
                if (saved.RunInTray == settings.RunInTray && saved.SwitcherHotkey == settings.SwitcherHotkey &&
                    saved.TrayHintSeen == settings.TrayHintSeen) return;
                if (Program.Host != null && !Program.Host.Apply(settings))
                {
                    conflict(true);
                    pages.SelectedItem = projectPage;
                    throw new ArgumentException(hint.Text);
                }
            };
        }
    }
}
