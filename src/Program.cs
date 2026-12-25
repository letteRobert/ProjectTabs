using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using System.Xml;
using System.Xml.Serialization;
using VB = Microsoft.VisualBasic.FileIO;

#if PROJECT_PREVIEW
[assembly: System.Reflection.AssemblyVersion("4.1.0.0")]
#else
[assembly: System.Reflection.AssemblyVersion("3.5.0.0")]
#endif
namespace ProjectTabs
{
    internal static class Program
    {
#if PROJECT_PREVIEW
        internal const string Channel = ".ProjectHomePreview36";
        internal const string DataFolder = "ProjectTabs-Preview";
#else
        internal const string Channel = "";
        internal const string DataFolder = "ProjectTabs";
#endif
        internal static WorkspacesStore Projects;
        internal static SessionStore Session;
        internal static HotkeyHost Host;

        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--self-test")
                return SmokeTest(Path.GetFullPath(args[1]));

            string folder = null;
            if (args.Length == 2 && args[0] == "--open-folder")
            {
                try
                {
                    if (!Path.IsPathRooted(args[1]) || !Directory.Exists(args[1]))
                        throw new IOException("无法访问文件夹：" + args[1]);
                    folder = Path.GetFullPath(args[1]);
                }
                catch (Exception error) { MessageBox.Show(error.Message, "打开文件夹"); return 1; }
            }
            bool first;
            using (var instance = new Mutex(true, @"Local\ProjectTabs.Main" + Channel, out first))
            {
                if (!first)
                {
                    if (!FolderReceiver.Forward(folder, Channel))
                    {
                        MessageBox.Show("现有窗口未响应。请关闭旧版本的文件夹管理器后重试。", "打开文件夹");
                        return 1;
                    }
                    return 0;
                }

                try
                {
                    var application = new Application();
                    application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    string dataPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DataFolder);
#if PROJECT_PREVIEW
                    try { InitializePreview(dataPath); }
                    catch (UnauthorizedAccessException)
                    {
                        dataPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, DataFolder);
                        InitializePreview(dataPath);
                    }
#endif
                    Session = new SessionStore(Path.Combine(dataPath, "session.xml"));
                    Projects = new WorkspacesStore(Path.Combine(dataPath, "workspaces.xml"));
                    var window = new MainWindow(Session, folder == null ? Projects.Find(Projects.CurrentProjectId) : null);
                    Action<string> open = path => {
                        var target = application.Windows.OfType<Window>().Where(v => v.Tag is MainWindow)
                            .OrderByDescending(v => v.IsActive).FirstOrDefault();
                        var manager = target == null ? new MainWindow(Session) : (MainWindow)target.Tag;
                        if (target == null) manager.View.Show();
                        if (string.IsNullOrEmpty(path)) { HotkeyHost.Bring(manager.View); }
                        else manager.OpenExternalFolder(path);
                    };
                    if (folder != null) window.View.Loaded += (s,e) => window.OpenExternalFolder(folder);
                    using (var receiver = new FolderReceiver(open, Channel))
                    using (Host = new HotkeyHost(open))
                        return application.Run(window.View);
                }
                catch (Exception error)
                {
                    MessageBox.Show(error.Message, "文件夹管理器启动失败 · " + error.GetType().Name, MessageBoxButton.OK, MessageBoxImage.Error);
                    return 1;
                }
            }
        }

#if PROJECT_PREVIEW
        private static void InitializePreview(string folder)
        {
            var parent = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            Directory.CreateDirectory(folder);
            foreach (string file in new[] { "session.xml", "workspaces.xml" })
            {
                var source = Path.Combine(parent, "ProjectTabs", file);
                var target = Path.Combine(folder, file);
                if (!File.Exists(source) || File.Exists(target)) continue;
                var temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    File.Copy(source, temp);
                    File.Move(temp, target);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            var store = new WorkspacesStore(Path.Combine(folder, "workspaces.xml"));
            var settings = store.Settings;
            if (settings.RunInTray)
            {
                settings.RunInTray = false;
                store.SaveSettings(settings);
            }
        }
#endif
        [System.Runtime.InteropServices.DllImport("user32")]
        private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
        private static int SmokeTest(string testRoot)
        {
            if (Directory.Exists(testRoot) || File.Exists(testRoot)) return 2;
            Directory.CreateDirectory(testRoot);
            var log = Path.Combine(testRoot, "results.txt");
            AppDomain.CurrentDomain.UnhandledException += (sender, ev) => File.WriteAllText(log, ev.ExceptionObject.ToString());
            try
            {
                var application = new Application();
                application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var folders = new[] { "SHP", "CAD", "PDF", "出图" }
                    .Select(name => Directory.CreateDirectory(Path.Combine(testRoot, name)).FullName).ToArray();
                File.WriteAllText(Path.Combine(folders[0], "地块.txt"), "sample");
                File.WriteAllText(Path.Combine(folders[0], "图纸.dwg"), "drawing");
                var pastedFolder = Directory.CreateDirectory(Path.Combine(testRoot, "项目资料 01")).FullName;
                Check(FolderPicker.TestPathField(folders[0], pastedFolder), "Windows folder path field");
                var store = new SessionStore(Path.Combine(testRoot, "state", "session.xml"));
                Session = store;
                var xml = Path.Combine(testRoot, "state", "workspaces.xml");
                Projects = new WorkspacesStore(xml);
                var splitProject = Projects.Create("分窗测试", folders, 0);
                var splitWindow = new MainWindow(store, splitProject);
                splitWindow.View.Show();
                PumpUntil(() => splitWindow.View.IsLoaded && !splitWindow.IsLoading);
                var canvas = (System.Windows.Controls.Canvas)splitWindow.View.FindName("SplitCanvas");
                Action<string> clickMode = name => ((System.Windows.Controls.Button)splitWindow.View.FindName(name))
                    .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                var tabStrip = (FrameworkElement)splitWindow.View.FindName("TabScroll");
                var plus = (FrameworkElement)splitWindow.View.FindName("NewTabButton");
                clickMode("SplitMode");
                Check(!tabStrip.IsVisible && !plus.IsVisible, "Hide tabs in split mode");
                PumpUntil(() => canvas.Children.OfType<System.Windows.Controls.Border>().Count() == 4 && !splitWindow.IsLoading);
                Check(splitWindow.CurrentRowCount == 2, "Split folder listing");
                splitWindow.View.UpdateLayout();
                Check(canvas.Children.OfType<System.Windows.Controls.Border>().All(frame => frame.ActualWidth > 100 && frame.ActualHeight > 100), "Split pane dimensions");
                splitWindow.TestPaneActions(folders);
                var stored = new WorkspacesStore(xml).Find(splitProject.Id);
                Check(stored.Layout.Split && stored.Layout.Order[0] == folders[1] &&
                    stored.Layout.Hidden.Single() == folders[3] && stored.Layout.Widths[0] > 0.5, "Persist split layout");
                var reopened = new MainWindow(store, stored);
                reopened.View.Show();
                var restoredCanvas = (System.Windows.Controls.Canvas)reopened.View.FindName("SplitCanvas");
                PumpUntil(() => reopened.View.IsLoaded && !reopened.IsLoading &&
                    restoredCanvas.Children.OfType<System.Windows.Controls.Border>().Count() == 3);
                reopened.View.UpdateLayout();
                Check(((FrameworkElement)restoredCanvas.Children[0]).Width > ((FrameworkElement)restoredCanvas.Children[1]).Width,
                    "Restored width ratio");
                reopened.View.Close();
                var splitButton = (System.Windows.Controls.Button)splitWindow.View.FindName("SplitMode");
                ((System.Windows.Controls.MenuItem)splitButton.ContextMenu.Items[0]).RaiseEvent(
                    new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                PumpUntil(() => !splitWindow.IsLoading && splitWindow.CurrentRowCount == 2);
                clickMode("UpButton");
                PumpUntil(() => !splitWindow.IsLoading && splitWindow.CurrentPath == testRoot);
                Projects.ChangeRoots(splitProject.Id, new[] { pastedFolder });
                splitWindow.SwitchProject(splitProject.Id);
                Check(canvas.Children.OfType<System.Windows.Controls.Border>().Count() == 5 && splitWindow.CurrentPath == testRoot, "Add root preserves navigation");
                Projects.ChangeRoots(splitProject.Id, new string[0], pastedFolder);
                splitWindow.SwitchProject(splitProject.Id);
                Check(canvas.Children.OfType<System.Windows.Controls.Border>().Count() == 4, "Remove pane");
                Action closeFirst = () => {
                    var frame = (System.Windows.Controls.Border)canvas.Children[0];
                    var body = (System.Windows.Controls.DockPanel)frame.Child;
                    var bar = (System.Windows.Controls.DockPanel)body.Children[0];
                    var close = bar.Children.OfType<System.Windows.Controls.Button>().Single(b => (string)b.Content == "×");
                    close.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                };
                closeFirst();
                splitWindow.SwitchProject(splitProject.Id);
                Check(canvas.Children.OfType<System.Windows.Controls.Border>().Count() == 3 && Projects.Find(splitProject.Id).Roots.SequenceEqual(folders),
                    "Close pane without unlinking, keep closed on rail refresh");
                var railNodes = (System.Windows.Controls.StackPanel)splitWindow.View.FindName("RailItems");
                var projectNode = railNodes.Children.OfType<System.Windows.Controls.StackPanel>().Single(n => (string)n.Tag == splitProject.Id);
                var links = (System.Windows.Controls.StackPanel)projectNode.Children[1];
                links.Children.OfType<System.Windows.Controls.Button>().Single(b => (string)b.Tag == folders[0])
                    .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                PumpUntil(() => canvas.Children.OfType<System.Windows.Controls.Border>().Count() == 4 && !splitWindow.IsLoading);
                Check(splitWindow.CurrentPath == folders[0] && splitWindow.CurrentRowCount == 2, "Reopen from project");
                for (int i = 0; i < 4; i++) closeFirst();
                Check(tabStrip.IsVisible && canvas.Children.OfType<System.Windows.Controls.Border>().Count() == 0, "Last close returns to single");
                clickMode("SplitMode");
                Check(canvas.Children.OfType<System.Windows.Controls.Border>().Count() == 4, "Reset closed panes when reentering split mode");
                clickMode("SingleMode");
                Check(tabStrip.IsVisible && plus.IsVisible, "Restore single mode tabs");
                PumpUntil(() => !splitWindow.IsLoading && splitWindow.CurrentPath == folders[0]);
                Check(canvas.Children.OfType<System.Windows.Controls.Border>().Count() == 0 && splitWindow.TabCount == 4, "Restore single mode");
                splitWindow.View.Close();
                Projects.Delete(splitProject.Id);
                File.WriteAllText(Path.Combine(testRoot, "split-test.txt"), "PASS: resize, maximize, swap, copy, conflict, move, close, restore and reset");
                var window = new MainWindow(store);
                window.View.Show();
                window.OpenTestFolders(folders);
                PumpUntil(() => window.CurrentRowCount == 0 && window.CurrentPath == folders[3] && !window.IsLoading);
                window.SelectTestTab(0);
                PumpUntil(() => window.CurrentRowCount == 2 && !window.IsLoading);
                Check(window.NativeActive, "Native ExplorerBrowser file view");
                var addressBar = (System.Windows.Controls.Border)window.View.FindName("AddressBar");
                var editor = (System.Windows.Controls.TextBox)window.View.FindName("Address");
                addressBar.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left)
                    { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
                Check(editor.IsVisible && editor.SelectedText == window.CurrentPath, "Address click selects full path");
                editor.Text = "discard";
                addressBar.Focus();
                Check(!editor.IsVisible && editor.Text == window.CurrentPath, "Address blur cancels edits");
                var computer = (System.Windows.Controls.Expander)window.View.FindName("Computer");
                Check(!computer.IsExpanded, "Computer collapsed");
                computer.IsExpanded = true;
                window.View.UpdateLayout();
                var drives = (System.Windows.Controls.StackPanel)window.View.FindName("ComputerDrives");
                var firstDrive = (System.Windows.Controls.StackPanel)drives.Children[0];
                var driveButton = ((System.Windows.Controls.DockPanel)firstDrive.Children[0]).Children
                    .OfType<System.Windows.Controls.Button>().Last();
                var drivePath = (string)driveButton.Tag;
                driveButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                PumpUntil(() => !window.IsLoading && string.Equals(window.CurrentPath, drivePath, StringComparison.OrdinalIgnoreCase));
                Check(window.TabCount == folders.Length, "Computer drive uses current tab");
                window.OpenTestFolders(folders);
                window.SelectTestTab(0);
                PumpUntil(() => !window.IsLoading);
                window.View.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => {
                    var dialog = application.Windows.Cast<Window>().Single(w => w.Owner == window.View);
                    var layout = (System.Windows.Controls.DockPanel)dialog.Content;
                    var pages = layout.Children.OfType<System.Windows.Controls.TabControl>().Single();
                    var page = (System.Windows.Controls.TabItem)pages.Items[0];
                    var panel = (System.Windows.Controls.StackPanel)((System.Windows.Controls.ScrollViewer)page.Content).Content;
                    panel.Children.OfType<System.Windows.Controls.CheckBox>().Single(b => (string)b.Content == "显示文件操作工具栏").IsChecked = false;
                    var footer = layout.Children.OfType<System.Windows.Controls.StackPanel>().Single();
                    footer.Children.OfType<System.Windows.Controls.Button>().First().RaiseEvent(
                        new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                }));
                bool originalDefault = FolderAssociation.Enabled;
                window.OpenSettings();
                Check(FolderAssociation.Enabled == originalDefault, "Preserve folder defaults");
                Check(!store.Load().Preferences.ShowToolbar, "Save toolbar preference");
                string delivered = null;
                var suffix = Guid.NewGuid().ToString("N");
                using (var receiver = new FolderReceiver(value => delivered = value, suffix))
                {
                    var send = System.Threading.Tasks.Task.Run(() => FolderReceiver.Forward(folders[1], suffix));
                    PumpUntil(() => send.IsCompleted && delivered != null);
                    Check(send.Result && delivered == folders[1], "Deliver folder path to the running window");
                }
                window.OpenExternalFolder(folders[1]);
                PumpUntil(() => window.CurrentPath == folders[1] && !window.IsLoading);
                window.OpenExternalFolder(folders[0]);
                PumpUntil(() => window.CurrentPath == folders[0] && !window.IsLoading);
                window.View.Close();

                var restored = new MainWindow(store);
                restored.View.Show();
                PumpUntil(() => !restored.IsLoading);
                Check(restored.View.FindName("BookmarkBar") == null && restored.View.FindName("BookmarkButton") == null, "No bookmark controls");
                Check(restored.TabCount == 4 && restored.CurrentPath == folders[0], "Four restored tabs and selection");
                var source = Path.Combine(folders[0], "地块.txt");
                Files.Transfer(source, folders[1], false);
                Check(File.Exists(source) && File.Exists(Path.Combine(folders[1], "地块.txt")), "Copy file");
                try
                {
                    Files.Transfer(source, folders[1], false);
                    throw new InvalidOperationException("Copy accepted an existing target");
                }
                catch (IOException) { }
                var position = Path.Combine(folders[1], "地块.txt");
                Files.Transfer(position, folders[2], true);
                Check(!File.Exists(position) && File.Exists(Path.Combine(folders[2], "地块.txt")), "Move file");
                Files.Rename(Path.Combine(folders[2], "地块.txt"), "用地.txt");
                Check(File.ReadAllText(Path.Combine(folders[2], "用地.txt")) == "sample", "Rename file");
                var fixtureFolder = Directory.CreateDirectory(Path.Combine(folders[0], "影像资料")).FullName;
                File.WriteAllText(Path.Combine(fixtureFolder, "说明.txt"), "contained");
                Files.Transfer(fixtureFolder, folders[3], false);
                Check(File.Exists(Path.Combine(folders[3], "影像资料", "说明.txt")), "Copy non-empty folder");
                var token = CancellationToken.None;
                var snapshot = SearchIndex.Build(new[] { folders[0], fixtureFolder }, token, true);
                Check(snapshot.Count == 4, "Index overlapping search roots once");
                var cache = new SearchIndexCache(Path.Combine(testRoot, "index.bin"));
                cache.TrySave(snapshot, "fixture", token);
                var reloaded = cache.TryLoad("fixture", token);
                Check(reloaded != null && reloaded.Count == snapshot.Count &&
                    reloaded.Match("图纸", SearchCategory.Drawings, token).Rows.Single().FullPath ==
                    Path.Combine(folders[0], "图纸.dwg"), "Reload persisted index and search CAD file");
                Check(reloaded.Match("图?.DWG", SearchCategory.Drawings, token).Total == 1 &&
                    reloaded.Match("图纸 *.dwg", SearchCategory.All, token).Total == 1 &&
                    reloaded.Match("图??.dwg", SearchCategory.All, token).Total == 0 &&
                    reloaded.Match("*.jpg", SearchCategory.Images, token).Total == 0 &&
                    reloaded.Match("*.*", SearchCategory.All, token).Total == snapshot.Count,
                    "Wildcard filename, category and keyword matching");
                restored.View.Close();
                var missing = Path.Combine(testRoot, "缺失");
                var paths = new[] { folders[0], missing, folders[0], folders[2] };
                var project = Projects.Create("  项目CAD ", paths, 2);
                Check(Projects.FindByName("项目cad").Id == project.Id, "Trim and lookup");
                bool duplicate = false;
                try { Projects.Create("项目cad", folders, 0); }
                catch (InvalidOperationException) { duplicate = true; }
                Check(duplicate, "Duplicate rejected");
                Projects = new WorkspacesStore(xml);
                Check(Projects.Find(project.Id).Tabs.SequenceEqual(paths), "Duplicate tabs retained");
                var legacy = Path.Combine(testRoot, "legacy.xml");
                var oldXml = "<WorkspaceData><Workspaces><Workspace><Id>old</Id><Name>old</Name><Archived>true</Archived><Paths><string>oldpath</string></Paths></Workspace></Workspaces></WorkspaceData>";
                File.WriteAllText(legacy, oldXml);
                var oldStore = new WorkspacesStore(legacy);
                Check(oldStore.Find("old").Archived && oldStore.Find("old").Tabs.Single() == "oldpath", "Legacy migration");
                oldStore.UpdateSnapshot("old", new[] {fixtureFolder}, 0);
                Check(File.ReadAllText(legacy + ".v1.bak") == oldXml && new WorkspacesStore(legacy).Find("old").Roots.Single() == "oldpath"
                    && !File.ReadAllText(legacy).Contains("<Paths>"), "Original backup and roots preserved");
                var demo = Projects.Create("苍岭镇设施农用地", folders, 0);
                var sample = Projects.Create("西布河道路临时用地", new[] {folders[0], folders[1]}, 0);
                var survey = Projects.Create("耕地占补平衡验收", new[] {folders[2], folders[3]}, 0);
                Projects.SetArchived(survey.Id, true);
                var first = MainWindow.OpenWorkspace(demo.Id);
                PumpUntil(() => !first.IsLoading && first.NativeActive);
                var nodes = (System.Windows.Controls.StackPanel)first.View.FindName("RailItems");
                Check(nodes.Children.Count == 1 && (string)((FrameworkElement)nodes.Children[0]).Tag == demo.Id, "Only open project appears");
                Action moveFirstDown = () => {
                    first.View.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => {
                        var dialog = application.Windows.Cast<Window>().Single(w => w.Owner == first.View);
                        var panel = (System.Windows.Controls.DockPanel)dialog.Content;
                        var actions = panel.Children.OfType<System.Windows.Controls.DockPanel>().Single();
                        var move = actions.Children.OfType<System.Windows.Controls.StackPanel>().Single().Children
                            .OfType<System.Windows.Controls.Button>().Last();
                        var save = actions.Children.OfType<System.Windows.Controls.Button>().Single(b => b.IsDefault);
                        move.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                        save.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    }));
                    ((System.Windows.Controls.Button)first.View.FindName("SortProjectRail")).RaiseEvent(
                        new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                };
                moveFirstDown();
                Check(new WorkspacesStore(xml).Find(demo.Id).Roots.Take(2).SequenceEqual(new[] {folders[1], folders[0]}) &&
                    Projects.Find(demo.Id).Tabs.SequenceEqual(folders), "Folder sort persists without changing tabs");
                moveFirstDown();
                var historyTab = (System.Windows.Controls.Button)first.View.FindName("HistoryProjectsTab");
                historyTab.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Check(nodes.Children.Count == 3 && nodes.Children.OfType<FrameworkElement>().Any(n => (string)n.Tag == survey.Id),
                    "History includes archived and other projects");
                var firstHistory = (string)((FrameworkElement)nodes.Children[0]).Tag;
                moveFirstDown();
                Check((string)((FrameworkElement)nodes.Children[1]).Tag == firstHistory &&
                    new WorkspacesStore(xml).All.Where(w => w.Id != demo.Id).ElementAt(1).Id == firstHistory,
                    "History sort persists in displayed order");
                var historyNode = nodes.Children.OfType<System.Windows.Controls.StackPanel>().Single(n => (string)n.Tag == sample.Id);
                var historyOpen = ((System.Windows.Controls.DockPanel)historyNode.Children[0]).Children
                    .OfType<System.Windows.Controls.Button>().Last();
                historyOpen.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                PumpUntil(() => !first.IsLoading && first.CurrentWorkspaceId == sample.Id);
                Check(nodes.Children.Count == 1 && (string)((FrameworkElement)nodes.Children[0]).Tag == sample.Id,
                    "Opening history returns to open tab");
                first.SwitchProject(demo.Id);
                PumpUntil(() => !first.IsLoading && first.NativeActive);
                first.View.UpdateLayout();
                Action<string> capture = file => {
                    var surface = (FrameworkElement)first.View.Content;
                    var image = new System.Windows.Media.Imaging.RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight,
                        96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    image.Render(surface);
                    var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
                    using (var stream = File.Create(Path.Combine(testRoot, file))) encoder.Save(stream);
                };
                PumpUntil(() => first.CurrentRowCount == 3);
                PumpUntil(() => ((System.Windows.Controls.TextBlock)first.View.FindName("Status")).Text.StartsWith("3 "));
                var owner = new System.Windows.Interop.WindowInteropHelper(first.View).Handle;
                Check(ShellFileCommands.FolderMenu(owner, new[] {fixtureFolder}, 0, 0, delegate {}, true), "Native project menu");
                capture("wide.png");
                var clientArea = (FrameworkElement)first.View.Content;
                var pixels = PresentationSource.FromVisual(clientArea).CompositionTarget.TransformToDevice;
                using (var shot = new System.Drawing.Bitmap((int)(clientArea.ActualWidth * pixels.M11), (int)(clientArea.ActualHeight * pixels.M22)))
                {
                    using (var graphics = System.Drawing.Graphics.FromImage(shot))
                    {
                        var dc = graphics.GetHdc();
                        try { PrintWindow(owner, dc, 3); }
                        finally { graphics.ReleaseHdc(dc); }
                    }
                    shot.Save(Path.Combine(testRoot, "native.png"), System.Drawing.Imaging.ImageFormat.Png);
                }
                first.View.Width = first.View.MinWidth;
                first.View.Height = first.View.MinHeight;
                first.View.UpdateLayout();
                capture("small.png");
                var filterPath = (System.Windows.Controls.TextBox)first.View.FindName("RailSearch");
                filterPath.Text = folders[1];
                Check(nodes.Children.OfType<System.Windows.Controls.StackPanel>().Any(n => (string)n.Tag == demo.Id), "Search by root path");
                filterPath.Clear();
                first.View.UpdateLayout();
                var node = (System.Windows.Controls.StackPanel)nodes.Children[0];
                var rootButtons = ((System.Windows.Controls.StackPanel)node.Children[1]).Children;
                Check(rootButtons.OfType<System.Windows.Controls.Button>().Count() == 4, "Project folders are flat");
                var native = ((System.Windows.Controls.Grid)first.View.FindName("FolderHost")).Children.OfType<ShellPane>().Single();
                var nativeHandle = native.Handle;
                var attachButton = (System.Windows.Controls.Button)first.View.FindName("AttachProjectButton");
                Check(!attachButton.IsEnabled, "Project attach needs a folder selection");
                var selectFolder = System.Threading.Tasks.Task.Run(() => {
                    var view = System.Windows.Automation.AutomationElement.FromHandle(nativeHandle);
                    var condition = new System.Windows.Automation.PropertyCondition(
                        System.Windows.Automation.AutomationElement.NameProperty, Path.GetFileName(fixtureFolder));
                    var item = view.FindFirst(System.Windows.Automation.TreeScope.Descendants, condition);
                    Check(item != null, "Folder row exists");
                    object pattern;
                    if (!item.TryGetCurrentPattern(System.Windows.Automation.SelectionItemPattern.Pattern, out pattern))
                    {
                        var parent = System.Windows.Automation.TreeWalker.ControlViewWalker.GetParent(item);
                        Check(parent.TryGetCurrentPattern(System.Windows.Automation.SelectionItemPattern.Pattern, out pattern), "Folder row supports selection");
                    }
                    ((System.Windows.Automation.SelectionItemPattern)pattern).Select();
                });
                PumpUntil(() => selectFolder.IsCompleted);
                selectFolder.GetAwaiter().GetResult();
                PumpUntil(() => attachButton.IsEnabled);
                attachButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                attachButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                node = (System.Windows.Controls.StackPanel)nodes.Children[0];
                rootButtons = ((System.Windows.Controls.StackPanel)node.Children[1]).Children;
                Check(rootButtons.Count == 5 && first.TabCount == 4 && first.CurrentPath == folders[0], "Attach selected folder without duplicate or navigation");
                var member = (System.Windows.Controls.Button)rootButtons[4];
                var remove = member.ContextMenu.Items.OfType<System.Windows.Controls.MenuItem>().Single(i => (string)i.Header == "从项目移除");
                remove.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                Check(Projects.Find(demo.Id).Roots.Count == 4 && Directory.Exists(fixtureFolder), "Remove only membership");
                var activate = System.Threading.Tasks.Task.Run(() => {
                    var element = System.Windows.Automation.AutomationElement.FromHandle(nativeHandle);
                    var condition = new System.Windows.Automation.PropertyCondition(
                        System.Windows.Automation.AutomationElement.NameProperty, Path.GetFileName(fixtureFolder));
                    var item = element.FindFirst(System.Windows.Automation.TreeScope.Descendants, condition);
                    Check(item != null, "Native folder row exists");
                    object pattern;
                    if (!item.TryGetCurrentPattern(System.Windows.Automation.InvokePattern.Pattern, out pattern))
                    {
                        var parent = System.Windows.Automation.TreeWalker.ControlViewWalker.GetParent(item);
                        Check(parent.TryGetCurrentPattern(System.Windows.Automation.InvokePattern.Pattern, out pattern), "Native folder default action");
                    }
                    ((System.Windows.Automation.InvokePattern)pattern).Invoke();
                });
                PumpUntil(() => activate.IsCompleted);
                activate.GetAwaiter().GetResult();
                PumpUntil(() => !first.IsLoading && first.CurrentPath == fixtureFolder);
                PumpUntil(() => first.NativeActive && first.CurrentRowCount == 1);
                var back = (System.Windows.Controls.Button)first.View.FindName("BackButton");
                var forward = (System.Windows.Controls.Button)first.View.FindName("ForwardButton");
                back.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                PumpUntil(() => !first.IsLoading && first.CurrentPath == folders[0] && first.CurrentRowCount == 3);
                forward.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                PumpUntil(() => !first.IsLoading && first.CurrentPath == fixtureFolder && first.CurrentRowCount == 1);
                first.CloseOtherForTest();
                first.SwitchProject(sample.Id);
                Check(Projects.Find(demo.Id).Roots.SequenceEqual(folders) && Projects.Find(demo.Id).Tabs.Count == 3 &&
                    Projects.Find(demo.Id).Tabs[0] == fixtureFolder, "Immediate snapshot keeps roots");
                first.SwitchProject(demo.Id);
                Check(first.CurrentPath == fixtureFolder && first.TabCount == 3, "Restore project tabs");
                first.OpenExternalFolder(folders[0]);
                first.OpenExternalFolder(folders[0]);
                Check(first.TabCount == 4, "Reuse folder tab");
                first.SwitchProject(project.Id);
                Projects.Delete(demo.Id);
                Projects.Delete(sample.Id);
                Projects.Delete(survey.Id);
                PumpUntil(() => !first.IsLoading);
                Check(first.SelectedTab == 2 && first.TabCount == 4 && first.MissingCount == 1, "Restore missing tab and index");
                Check(first == MainWindow.OpenWorkspace(project.Id), "Reuse project");
                first.SelectTestTab(1);
                PumpUntil(() => !first.IsLoading);
                Check(first.MissingCount == 1 && first.CurrentPath == missing, "Missing tab");
                var other = Projects.Create("其他", folders, 3);
                var second = MainWindow.OpenWorkspace(other.Id, true);
                PumpUntil(() => !second.IsLoading);
                Check(second != first && second.CurrentPath == folders[3], "Independent windows");
                var rail = (System.Windows.Controls.DockPanel)second.View.FindName("ProjectRail");
                var railItems = (System.Windows.Controls.StackPanel)second.View.FindName("RailItems");
                Check(rail.IsVisible && railItems.Children.Count == 1, "Persistent project navigation");
                var filter = (System.Windows.Controls.TextBox)second.View.FindName("RailSearch");
                ((System.Windows.Controls.Button)second.View.FindName("HistoryProjectsTab")).RaiseEvent(
                    new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                filter.Text = "项目CAD";
                Check(railItems.Children.Count == 1, "Project rail search");
                filter.Clear();
                second.View.UpdateLayout();
                var railImage = new System.Windows.Media.Imaging.RenderTargetBitmap(224, (int)rail.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                railImage.Render(rail);
                var railEncoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                railEncoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(railImage));
                using (var image = File.Create(Path.Combine(testRoot, "rail.png"))) railEncoder.Save(image);
                second.AttachFolders(new[] { fixtureFolder, fixtureFolder });
                PumpUntil(() => !second.IsLoading);
                Check(second.TabCount == 4 && Projects.Find(other.Id).Roots.Count == 5 && Projects.Find(other.Id).Roots.Last() == fixtureFolder, "Attach folders");
                second.SelectTestTab(3);
                PumpUntil(() => !second.IsLoading);
                var deactivated = typeof(Window).GetMethod("OnDeactivated",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                deactivated.Invoke(first.View, new object[] { EventArgs.Empty });
                PumpUntil(() => Projects.Find(project.Id).SelectedIndex == 1);
                Check(new WorkspacesStore(xml).Find(project.Id).SelectedIndex == 1, "Debounced snapshot");
                second.View.Close();
                first.View.Close();
                Projects = new WorkspacesStore(xml);
                Check(Projects.Find(project.Id).SelectedIndex == 1 && Projects.Find(other.Id).SelectedIndex == 3, "Save on close");
                Check(store.Load().Paths.SequenceEqual(folders), "Keep ordinary session independent");
                var timer = Stopwatch.StartNew();
                SwitcherWindow.Toggle();
                var picker = application.Windows.OfType<SwitcherWindow>().Single();
                timer.Stop();
                PumpUntil(() => picker.HasRecentButtons);
                picker.SelectForTest("目ca");
                var selected = application.Windows.Cast<Window>().Select(w => w.Tag).OfType<MainWindow>().Single();
                PumpUntil(() => !selected.IsLoading);
                Check(selected.CurrentWorkspaceId == project.Id && selected.CurrentPath == missing, "Open from switcher");
                selected.SelectTestTab(0);
                PumpUntil(() => !selected.IsLoading && selected.CurrentRowCount == 3);
                Check(selected.NativeActive, "Recover native view");
                selected.View.Close();
                Check(SwitcherWindow.ReadRecent(paths).Contains(source), "Recent file");
                Projects.SetArchived(other.Id, true);
                Check(SwitcherWindow.Match("目ca").Single().Id == project.Id && SwitcherWindow.Match("").Count == 1, "Search and archive");
                Projects.SetArchived(other.Id, false);
                Projects.UpdateSnapshot(project.Id, folders, 0);
                Check(new WorkspacesStore(xml).Find(project.Id).Tabs.SequenceEqual(folders), "Overwrite");
                Projects.Delete(project.Id);
                Check(new WorkspacesStore(xml).Find(project.Id) == null && File.Exists(source), "Delete only record");
                Projects.SaveSettings(new WorkspaceSettings { RunInTray = false });
                string registration = "PASS: register, reject conflicting hotkey and release";
                using (var testHost = new HotkeyHost(path => { }))
                using (var rival = new HotkeyHost(path => { }))
                {
                    var hotkey = new WorkspaceSettings { SwitcherHotkey = "Ctrl+Alt+Shift+F23" };
                    if (!testHost.Apply(hotkey))
                    {
                        Check(testHost.RegistrationError == 5 && !Projects.Settings.RunInTray, "Registration failure and rollback");
                        registration = "SKIP: OS denied RegisterHotKey (Win32 error 5). PASS: settings rollback";
                    }
                    else
                    {
                        Check(!rival.Apply(hotkey), "Reject occupied hotkey");
                        Check(testHost.Apply(new WorkspaceSettings { RunInTray = false }) && rival.Apply(hotkey), "Release hotkey");
                    }
                }
                File.WriteAllText(xml, "<broken");
                Check(new WorkspacesStore(xml).All.Count == 0 && Directory.GetFiles(Path.GetDirectoryName(xml), "*.bad").Length == 1, "Corrupt backup");
                File.WriteAllLines(log, new[] { "PASS: legacy migration, backup, separate roots and tabs, navigation, close, immediate switch, archive, project tabs, list sorting, tree, search, attach, remove, native menu and folder picker", registration, "PASS: switcher Show " + timer.ElapsedMilliseconds + " ms, selection, recent files, debounce", "PASS: workspace persistence, duplicate tabs, missing path, independent windows, search, archive, delete and corrupt XML", "PASS: WPF window and four project tabs", "PASS: directory navigation, native ExplorerBrowser Computer drive click, native folder activation and back/forward",
                    "PASS: settings dialog, toolbar settings and removed bookmarks", "PASS: restart restoration", "PASS: scan, save, reload and search index", "PASS: external folder handoff and tab reuse", "PASS: copy, conflict rejection, move, rename, folder copy" });
                application.Shutdown(0);
                application.Run();
                return 0;
            }
            catch (Exception error)
            {
                File.WriteAllText(log, error.ToString());
                if (Application.Current != null && !Application.Current.Dispatcher.HasShutdownStarted)
                {
                    Application.Current.Shutdown(1);
                    Application.Current.Run();
                }
                return 1;
            }
        }

        private static void PumpUntil(Func<bool> done, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
        {
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (!done())
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("WPF operation did not finish at line " + line);
                Thread.Sleep(20);
                Dispatcher.CurrentDispatcher.Invoke(new Action(delegate { }), DispatcherPriority.Background);
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

    public sealed class SessionData
    {
        public List<string> Paths { get; set; }
        public List<string> Bookmarks { get; set; }
        public int SelectedIndex { get; set; }
        public ManagerPreferences Preferences { get; set; }

        public SessionData()
        {
            Paths = new List<string>();
            Bookmarks = new List<string>();
        }
    }

    internal sealed class SessionStore
    {
        private readonly string path;
        private readonly XmlSerializer serializer = new XmlSerializer(typeof(SessionData));

        private SessionData transient;
        internal SessionStore(SessionData initial) { transient = initial; }
        internal SessionStore(string filePath) { path = filePath; }

        internal SessionData Load()
        {
            if (transient != null) return transient;
            if (!File.Exists(path)) return new SessionData();
            try
            {
                using (var reader = XmlReader.Create(path, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1024 * 1024
                }))
                    return (SessionData)serializer.Deserialize(reader);
            }
            catch (InvalidOperationException) { return new SessionData(); }
            catch (IOException) { return new SessionData(); }
            catch (UnauthorizedAccessException) { return new SessionData(); }
        }

        internal void Save(SessionData data)
        {
            if (transient != null) { transient = data; return; }
            var parent = Path.GetDirectoryName(path);
            Directory.CreateDirectory(parent);
            var temporary = Path.Combine(parent, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var output = File.Create(temporary))
                {
                    serializer.Serialize(output, data);
                    output.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }

    public sealed class FileRow
    {
        public string Name { get; private set; }
        public string Path { get; private set; }
        public bool Folder { get; private set; }
        public string Kind { get; private set; }
        public string ModifiedText { get; private set; }
        public string SizeText { get; private set; }
        internal DateTime ModifiedUtc { get; private set; }
        internal long SizeBytes { get; private set; }

        internal FileRow(FileSystemInfo entry)
        {
            Name = entry.Name;
            Path = entry.FullName;
            Folder = entry is DirectoryInfo;
            var extension = entry.Extension;
            Kind = Folder ? "文件夹" : string.IsNullOrEmpty(extension) ? "文件" : extension.TrimStart('.').ToUpperInvariant();
            ModifiedUtc = entry.LastWriteTimeUtc;
            ModifiedText = ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            if (!Folder)
            {
                SizeBytes = ((FileInfo)entry).Length;
                SizeText = FormatSize(SizeBytes);
            }
        }

        private static string FormatSize(long size)
        {
            if (size < 1024) return size.ToString(CultureInfo.InvariantCulture) + " B";
            var units = new[] { "KB", "MB", "GB", "TB" };
            double amount = size / 1024.0;
            int unit = 0;
            while (amount >= 1024 && unit < units.Length - 1)
            {
                amount /= 1024;
                unit++;
            }
            return amount.ToString("0.#", CultureInfo.InvariantCulture) + " " + units[unit];
        }
    }

    internal sealed class FolderListing
    {
        internal readonly List<FileRow> Items;
        internal readonly int Unreadable;
        internal FolderListing(List<FileRow> items, int unreadable) { Items = items; Unreadable = unreadable; }
    }

    internal static class Files
    {
        internal static string NormalizeFolder(string path)
        {
            var expanded = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
            if (!Path.IsPathRooted(expanded) ||
                (expanded.Length >= 2 && expanded[1] == ':' && (expanded.Length < 3 || (expanded[2] != '\\' && expanded[2] != '/'))) ||
                (expanded.StartsWith("\\") && !expanded.StartsWith(@"\\")) ||
                (expanded.StartsWith("/") && !expanded.StartsWith("//")))
                throw new ArgumentException("请输入完整目录路径，例如 D:\\项目。");
            return Path.GetFullPath(expanded);
        }

        internal static FolderListing ReadFolder(string path, CancellationToken stop)
        {
            var items = new List<FileRow>();
            int unreadable = 0;
            foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
            {
                stop.ThrowIfCancellationRequested();
                try { items.Add(new FileRow(entry)); }
                catch (IOException) { unreadable++; }
                catch (UnauthorizedAccessException) { unreadable++; }
            }
            return new FolderListing(items, unreadable);
        }

        internal static string ValidateName(string value)
        {
            var name = value.Trim();
            if (name.Length == 0 || name == "." || name == ".." || name.EndsWith(".") ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("请输入有效的文件或文件夹名称。");
            return name;
        }

        internal static bool IsInFolder(string source, string destination)
        {
            var parent = Path.GetDirectoryName(NormalizeFolder(source));
            return parent != null && string.Equals(parent.TrimEnd('\\', '/'), destination.TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase);
        }

        internal static string TransferTarget(string source, string destination, bool allowLocalCopy = false)
        {
            var from = NormalizeFolder(source).TrimEnd(Path.DirectorySeparatorChar);
            var to = NormalizeFolder(destination).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var name = Path.GetFileName(from);
            if (name.Length == 0 || !File.Exists(from) && !Directory.Exists(from))
                throw new IOException("找不到源文件或目录。");
            if (to.StartsWith(from + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new IOException("无法把文件夹粘贴到自身或其子目录。");
            var target = Path.Combine(to, name);
            if (allowLocalCopy && IsInFolder(source, to))
            {
                var extension = Directory.Exists(source) ? string.Empty : Path.GetExtension(name);
                var stem = name.Substring(0, name.Length - extension.Length) + " - 副本";
                target = Path.Combine(to, stem + extension);
                for (int suffix = 2; File.Exists(target) || Directory.Exists(target); suffix++)
                    target = Path.Combine(to, stem + " (" + suffix + ")" + extension);
            }
            if (File.Exists(target) || Directory.Exists(target))
                throw new IOException("目标目录已存在同名项目：" + name);
            return target;
        }

        internal static void Transfer(string source, string destination, bool move)
        {
            TransferToTarget(source, TransferTarget(source, destination), move);
        }

        internal static void TransferToTarget(string source, string target, bool move)
        {
            if (File.Exists(target) || Directory.Exists(target))
                throw new IOException("目标目录已存在同名项目：" + Path.GetFileName(target));
            if (Directory.Exists(source))
            {
                if (move) VB.FileSystem.MoveDirectory(source, target, VB.UIOption.AllDialogs, VB.UICancelOption.ThrowException);
                else VB.FileSystem.CopyDirectory(source, target, VB.UIOption.AllDialogs, VB.UICancelOption.ThrowException);
            }
            else
            {
                if (move) VB.FileSystem.MoveFile(source, target, VB.UIOption.AllDialogs, VB.UICancelOption.ThrowException);
                else VB.FileSystem.CopyFile(source, target, VB.UIOption.AllDialogs, VB.UICancelOption.ThrowException);
            }
        }

        internal static void Rename(string path, string proposed)
        {
            var name = ValidateName(proposed);
            if (string.Equals(Path.GetFileName(path), name, StringComparison.Ordinal)) return;
            var target = Path.Combine(Path.GetDirectoryName(path), name);
            if (!string.Equals(path, target, StringComparison.OrdinalIgnoreCase) &&
                (File.Exists(target) || Directory.Exists(target)))
                throw new IOException("已存在同名项目：" + name);
            if (Directory.Exists(path)) VB.FileSystem.RenameDirectory(path, name);
            else VB.FileSystem.RenameFile(path, name);
        }

        internal static void Recycle(string path)
        {
            var normalized = NormalizeFolder(path);
            var fullPath = normalized.TrimEnd('\\', '/');
            var root = Path.GetPathRoot(normalized);
            if (string.Equals(fullPath, root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                throw new IOException("不能删除磁盘根目录。");
            if (root.StartsWith(@"\\") || new DriveInfo(root).DriveType != DriveType.Fixed)
                throw new IOException("此位置不按本地回收站处理，请在 Windows 资源管理器中操作。");
            if (Directory.Exists(fullPath))
                VB.FileSystem.DeleteDirectory(fullPath, VB.UIOption.AllDialogs, VB.RecycleOption.SendToRecycleBin, VB.UICancelOption.ThrowException);
            else
                VB.FileSystem.DeleteFile(fullPath, VB.UIOption.AllDialogs, VB.RecycleOption.SendToRecycleBin, VB.UICancelOption.ThrowException);
        }
    }
}
