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
    internal sealed partial class MainWindow
    {

        private Button TreeButton(object content, string tip, Action action)
        {
            var button = new Button { Content = content, ToolTip = tip, Padding = new Thickness(4,1,4,1),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 30 };
            button.Click += delegate { Do(action); };
            return button;
        }

        private Button FileButton(string path, Action action)
        {
            var line = new DockPanel();
            line.Children.Add(new ShellIcon { ItemPath = path, Margin = new Thickness(0,0,8,0) });
            line.Children.Add(new TextBlock { Text = FolderName(path), TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center });
            var button = TreeButton(line, path, action);
            button.Tag = path;
            return button;
        }

        private StackPanel ProjectNode(Workspace project)
        {
            var id = project.Id;
            bool active = id == CurrentWorkspaceId;
            var node = new StackPanel { Margin = new Thickness(0,2,0,2), Tag = id };
            var header = new DockPanel { MinHeight = 37 };
            node.Children.Add(header);
            var body = new StackPanel { Margin = new Thickness(16,2,0,0) };
            var title = new TextBlock { Text = project.Name, FontSize = 15, FontWeight = active ? FontWeights.Bold : FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 48 };
            var open = TreeButton(title, project.Name + " · 单击切换，Ctrl + 单击另开窗口", () => {
                if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) OpenWorkspace(id, true);
                else SwitchProject(id);
            });
            var menu = WindowsAppearance.CreateContextMenu();
            header.ContextMenu = menu;
            var more = TreeButton("•••", "项目操作", () => { menu.PlacementTarget = header;
                menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; menu.IsOpen = true; });
            more.Width = 32;
            more.Opacity = active ? 1 : 0;
            header.MouseEnter += delegate { more.Opacity = 1; };
            header.MouseLeave += delegate { if (!active) more.Opacity = 0; };
            DockPanel.SetDock(more, Dock.Right);
            header.Children.Add(more);
            if (active)
            {
                RegisterDrop(node, id);
                var arrow = TreeButton("›", "展开或收起项目", delegate {});
                arrow.Width = 24;
                arrow.FontSize = 18;
                Action<bool> expand = show => {
                    arrow.Content = show ? "⌄" : "›";
                    body.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                    if (!show || body.Children.Count != 0) return;
                    foreach (var root in project.Roots) body.Children.Add(ProjectFolderButton(project, root));
                    if (project.Roots.Count == 0) body.Children.Add(TreeButton("＋ 添加文件夹", "添加文件夹", () => ChooseAdditionalFolder(id)));
                };
                arrow.Click += delegate {
                    var show = body.Visibility != Visibility.Visible;
                    if (show) expanded.Add(id); else expanded.Remove(id);
                    expand(show);
                    HighlightFolders();
                };
                header.Children.Add(arrow);
                expand(active || expanded.Contains(id) || railSearch.Text.Trim().Length > 0);
                AddMenu(menu, "添加文件夹…", () => ChooseAdditionalFolder(id));
            }
            header.Children.Add(open);
            if (active) header.SetResourceReference(Panel.BackgroundProperty, "Selected");
            node.Children.Add(body);
            AddMenu(menu, "重命名项目", () => {
                var name = Prompt("重命名项目", project.Name);
                if (name == null) return;
                Program.Projects.Rename(id, name);
                foreach (var manager in Managers().Where(m => m.CurrentWorkspaceId == id))
                    manager.BindProject(Program.Projects.Find(id));
                RefreshAllRails();
            });
            if (active) AddMenu(menu, "移到历史项目", () => {
                var bound = Managers().Where(m => m.CurrentWorkspaceId == id).ToArray();
                foreach (var m in bound) m.Snapshot();
                Program.Projects.SetArchived(id, true);
                foreach (var m in bound) m.BindProject(null);
                RefreshAllRails();
            });
            AddMenu(menu, "删除项目", () => DeleteProject(View, project));
            return node;
        }

        private void SetupComputerDrives()
        {
            var drives = Find<StackPanel>("ComputerDrives");
            foreach (var drive in DriveInfo.GetDrives())
                drives.Children.Add(ComputerFolderNode(drive.Name));
        }

        private Button ProjectFolderButton(Workspace project, string path)
        {
            var folder = FileButton(path, () => OpenExternalFolder(path));
            members.Add(folder);
            var menu = WindowsAppearance.CreateContextMenu();
            folder.ContextMenu = menu;
            AddMenu(menu, "复制路径", () => Clipboard.SetText(path));
            AddMenu(menu, "从项目移除", () => {
                Program.Projects.ChangeRoots(project.Id, null, path);
                RefreshAllRails();
                status.Text = "已从项目移除，保留磁盘文件和打开的标签 · " + path;
            });
            return folder;
        }

        private StackPanel ComputerFolderNode(string path)
        {
            var node = new StackPanel();
            var row = new DockPanel();
            var children = new StackPanel { Margin = new Thickness(16,0,0,0), Visibility = Visibility.Collapsed };
            var arrow = TreeButton("›", "展开子目录", delegate {});
            arrow.Width = 22;
            arrow.FontSize = 16;
            arrow.Click += delegate {
                if (children.Visibility == Visibility.Visible) { children.Visibility = Visibility.Collapsed; arrow.Content = "›"; return; }
                children.Visibility = Visibility.Visible;
                arrow.Content = "⌄";
                arrow.IsEnabled = false;
                children.Children.Clear();
                children.Children.Add(Hint("正在读取…"));
                Task.Run(() => Directory.GetDirectories(path).OrderBy(p => p, StringComparer.CurrentCultureIgnoreCase).ToArray())
                    .ContinueWith(task => {
                        var error = task.Exception;
                        View.Dispatcher.BeginInvoke(new Action(() => {
                            if (closed) return;
                            arrow.IsEnabled = true;
                            children.Children.Clear();
                            if (error != null) { children.Children.Add(Hint(error.GetBaseException().Message)); return; }
                            foreach (var sub in task.Result) children.Children.Add(ComputerFolderNode(sub));
                            if (task.Result.Length == 0) children.Children.Add(Hint("无子目录"));
                        }));
                    });
            };
            row.Children.Add(arrow);
            var folder = FileButton(path, () => {
                if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) OpenExternalFolder(path);
                else Navigate(path);
            });
            var menu = WindowsAppearance.CreateContextMenu();
            folder.ContextMenu = menu;
            AddMenu(menu, "复制路径", () => Clipboard.SetText(path));
            AddMenu(menu, "在新标签打开", () => OpenExternalFolder(path));
            var attach = AddMenu(menu, "添加到当前项目", () => AttachFolders(new[] {path}));
            menu.Opened += (s,e) => attach.IsEnabled = CurrentWorkspaceId != null;
            row.Children.Add(folder);
            node.Children.Add(row);
            node.Children.Add(children);
            return node;
        }
    }
}
