using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ProjectTabs
{
    internal sealed class SwitcherWindow : Window
    {
        private static SwitcherWindow current;
        private readonly TextBox query = new TextBox { FontSize = 17, Padding = new Thickness(8) };
        private readonly ListBox list = new ListBox { BorderThickness = new Thickness(0) };
        private readonly StackPanel details = new StackPanel { Margin = new Thickness(16,0,0,0) };
        private readonly TextBlock footer = new TextBlock { Margin = new Thickness(0,12,0,0) };
        private int revision;
        private bool busy;
        private static readonly Dictionary<string, Recent> cache = new Dictionary<string, Recent>();
        private class Recent
        {
            internal DateTime Time;
            internal string[] Files;
            internal string[] Paths;
        }

        internal static void Toggle()
        {
            if (current != null && current.IsActive) { current.Close(); return; }
            if (current == null)
            {
                current = new SwitcherWindow();
                current.Show();
            }
            HotkeyHost.Bring(current);
            current.query.Focus();
        }

        internal static List<Workspace> Match(string text, bool? archived = false, bool includeFolders = false, bool preserveOrder = false)
        {
            var term = text.Trim();
            var matches = Program.Projects.All.Where(w => (!archived.HasValue || w.Archived == archived.Value) &&
                (w.Name.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0 ||
                (includeFolders && w.Roots.Any(p => p.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0))));
            if (preserveOrder) return matches.ToList();
            return matches.OrderBy(w => term.Length == 0 ? 0 : w.Name.Equals(term, StringComparison.OrdinalIgnoreCase) ? -1 :
                w.Name.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0 ? int.MaxValue : w.Name.IndexOf(term, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(w => w.LastUsedUtc).ToList();
        }

        private SwitcherWindow()
        {
            Title = "项目切换器";
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Width = Math.Min(810, SystemParameters.WorkArea.Width);
            Height = Math.Min(520, SystemParameters.WorkArea.Height);
            MinWidth = 480;
            MinHeight = 300;
            ShowInTaskbar = false;
            WindowsAppearance.Attach(this);
            SetResourceReference(BackgroundProperty, "Surface");
            SetResourceReference(ForegroundProperty, "Ink");
            var root = new DockPanel { Margin = new Thickness(18) };
            Content = root;
            query.ToolTip = "输入项目名称";
            System.Windows.Automation.AutomationProperties.SetName(query, "搜索项目名称");
            query.Margin = new Thickness(0,0,0,14);
            DockPanel.SetDock(query, Dock.Top);
            root.Children.Add(query);
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
            root.Children.Add(grid);
            grid.Children.Add(list);
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            var scroll = new ScrollViewer { Content = details, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            Grid.SetColumn(scroll, 1);
            grid.Children.Add(scroll);
            query.TextChanged += delegate { RefreshList(); };
            list.SelectionChanged += delegate { scroll.ScrollToTop(); Preview(); };
            PreviewKeyDown += HandleKey;
            ContentRendered += delegate { query.Focus(); };
            Closed += delegate { revision++; current = null; };
            Deactivated += delegate {
                Dispatcher.BeginInvoke(new Action(() => {
                    if (!busy && IsVisible && !IsActive && !list.Items.Cast<ListBoxItem>().Any(i => i.ContextMenu.IsOpen)) Close();
                }));
            };
            RefreshList();
        }

        internal static string When(DateTime utc)
        {
            var date = utc.ToLocalTime();
            var days = (DateTime.Today - date.Date).Days;
            return days == 0 ? "今天 " + date.ToString("HH:mm") : days == 1 ? "昨天 " + date.ToString("HH:mm") :
                date.ToString("yyyy-MM-dd HH:mm");
        }

        private void RefreshList()
        {
            list.Items.Clear();
            var matches = Match(query.Text);
            footer.Text = matches.Count + " 个项目    ↑ ↓ 选择    Enter 打开    1–9 直达    Esc 关闭";
            foreach (var project in matches)
            {
                var row = new StackPanel { Margin = new Thickness(6,4,6,4) };
                int n = list.Items.Count + 1;
                row.Children.Add(new TextBlock { Text = (n <= 9 ? n + "   " : "") + project.Name,
                    TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold, FontSize = 15 });
                row.Children.Add(new TextBlock { Text = When(project.LastUsedUtc), Opacity = .72 });
                var item = new ListBoxItem { Content = row, Tag = project, ToolTip = project.Name,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch, ContextMenu = WindowsAppearance.CreateContextMenu() };
                item.PreviewMouseRightButtonDown += delegate { item.IsSelected = true; };
                item.MouseDoubleClick += delegate { Open(project, null); };
                var archive = new MenuItem { Header = "归档" };
                var delete = new MenuItem { Header = "删除项目…" };
                archive.Click += delegate { Change(project, false); };
                delete.Click += delegate { Change(project, true); };
                item.ContextMenu.Items.Add(archive);
                item.ContextMenu.Items.Add(delete);
                list.Items.Add(item);
            }
            if (matches.Count != 0) list.SelectedIndex = 0;
            else
            {
                details.Children.Clear();
                details.Children.Add(new TextBlock { Text = query.Text.Length == 0 ?
                    "暂无项目。在主窗口按 Ctrl+Shift+S 保存当前标签。" : "没有匹配的项目", TextWrapping = TextWrapping.Wrap });
            }
        }

        private void Change(Workspace project, bool delete)
        {
            busy = true;
            try
            {
                if (delete) MainWindow.DeleteProject(this, project);
                else Program.Projects.SetArchived(project.Id, true);
                RefreshList();
                query.Focus();
            }
            catch (Exception error) { MessageBox.Show(this, error.Message); }
            finally { busy = false; }
        }

        internal bool HasRecentButtons
        {
            get { return details.Children.OfType<StackPanel>().Any(p => p.Children.OfType<Button>().Any()); }
        }

        internal void SelectForTest(string term)
        {
            query.Text = term;
            Open((Workspace)((ListBoxItem)list.SelectedItem).Tag, null);
        }

        private void HandleKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { e.Handled = true; Close(); return; }
            if (Keyboard.Modifiers != ModifierKeys.None || list.SelectedIndex < 0) return;
            if (e.Key == Key.Down || e.Key == Key.Up)
            {
                list.SelectedIndex = Math.Max(0, Math.Min(list.Items.Count - 1, list.SelectedIndex + (e.Key == Key.Up ? -1 : 1)));
                list.ScrollIntoView(list.SelectedItem);
                e.Handled = true;
                return;
            }
            int index = e.Key >= Key.D1 && e.Key <= Key.D9 ? e.Key - Key.D1 :
                e.Key >= Key.NumPad1 && e.Key <= Key.NumPad9 ? e.Key - Key.NumPad1 :
                e.Key == Key.Enter && !(Keyboard.FocusedElement is Button) ? list.SelectedIndex : -1;
            if (index < 0 || index >= list.Items.Count) return;
            e.Handled = true;
            Open((Workspace)((ListBoxItem)list.Items[index]).Tag, null);
        }

        private void Open(Workspace project, string folder)
        {
            busy = true;
            try
            {
                var manager = MainWindow.OpenWorkspace(project.Id);
                if (folder != null) manager.OpenExternalFolder(folder);
                Close();
            }
            catch (Exception error) { MessageBox.Show(this, error.Message, "无法打开项目"); }
            finally { busy = false; }
        }

        internal static string[] ReadRecent(IEnumerable<string> paths)
        {
            var files = new List<FileInfo>();
            foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try { files.AddRange(new DirectoryInfo(path).EnumerateFiles().Take(200)); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (ArgumentException) { }
                catch (NotSupportedException) { }
                catch (System.Security.SecurityException) { }
            }
            return files.OrderByDescending(f => f.LastWriteTimeUtc).Take(5).Select(f => f.FullName).ToArray();
        }

        private void Preview()
        {
            int request = ++revision;
            details.Children.Clear();
            if (list.SelectedItem == null) return;
            var project = (Workspace)((ListBoxItem)list.SelectedItem).Tag;
            details.Children.Add(new TextBlock { Text = "最近修改", FontWeight = FontWeights.Bold });
            var recent = new StackPanel { Margin = new Thickness(0,6,0,16) };
            details.Children.Add(recent);
            details.Children.Add(new TextBlock { Text = "标签路径", FontWeight = FontWeights.Bold });
            for (int i = 0; i < project.Roots.Count; i++)
                details.Children.Add(new TextBlock { Text = (project.Tabs.ElementAtOrDefault(project.SelectedIndex) == project.Roots[i] ? "●  " : "") + project.Roots[i],
                    ToolTip = project.Roots[i], TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0,6,0,0) });
            Recent entry;
            if (!cache.TryGetValue(project.Id, out entry) || DateTime.UtcNow - entry.Time > TimeSpan.FromMinutes(1)
                || !entry.Paths.SequenceEqual(project.Roots))
            {
                recent.Children.Add(new TextBlock { Text = "读取中…" });
                var delay = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
                delay.Tick += delegate {
                    delay.Stop();
                    if (request != revision) return;
                    Task.Run(() => ReadRecent(project.Roots)).ContinueWith(work => {
                        var names = work.IsFaulted ? new string[0] : work.Result;
                        if (work.IsFaulted) System.Diagnostics.Debug.WriteLine(work.Exception);
                        Dispatcher.BeginInvoke(new Action(() => {
                            if (request != revision) return;
                            recent.Children.Clear();
                            if (cache.Count >= 64) cache.Clear();
                            cache[project.Id] = new Recent { Files = names, Paths = project.Roots.ToArray(), Time = DateTime.UtcNow };
                            ShowRecent(recent, project, names);
                        }));
                    });
                };
                delay.Start();
                return;
            }
            ShowRecent(recent, project, entry.Files);
        }

        private void ShowRecent(StackPanel recent, Workspace project, string[] files)
        {
            if (files.Length == 0) recent.Children.Add(new TextBlock { Text = "没有可显示的文件", Opacity = .7 });
            foreach (string path in files)
            {
                var button = new Button { Content = new TextBlock { Text = Path.GetFileName(path), TextTrimming = TextTrimming.CharacterEllipsis },
                    HorizontalContentAlignment = HorizontalAlignment.Left, ToolTip = path, Padding = new Thickness(7,4,7,4),
                    Margin = new Thickness(0,2,0,2) };
                button.Click += delegate { Open(project, Path.GetDirectoryName(path)); };
                recent.Children.Add(button);
            }
        }
    }
}
