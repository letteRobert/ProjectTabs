using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.CSharp.RuntimeBinder;

namespace ProjectTabs
{
    internal enum FileSortColumn { Name, Modified, Kind, Size }

    internal sealed class FileRowComparer : IComparer
    {
        private readonly FileSortColumn column;
        private readonly bool descending;

        internal FileRowComparer(FileSortColumn column, bool descending)
        {
            this.column = column;
            this.descending = descending;
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int StrCmpLogicalW(string left, string right);

        public int Compare(object first, object second)
        {
            var left = (FileRow)first;
            var right = (FileRow)second;
            if (left.Folder != right.Folder) return left.Folder ? -1 : 1;
            return descending ? CompareValues(right, left) : CompareValues(left, right);
        }

        private int CompareValues(FileRow left, FileRow right)
        {
            int order;
            switch (column)
            {
                case FileSortColumn.Modified: order = left.ModifiedUtc.CompareTo(right.ModifiedUtc); break;
                case FileSortColumn.Kind: order = StrCmpLogicalW(left.Kind, right.Kind); break;
                case FileSortColumn.Size: order = left.SizeBytes.CompareTo(right.SizeBytes); break;
                default: order = 0; break;
            }
            return order != 0 ? order : StrCmpLogicalW(left.Name, right.Name);
        }
    }

    internal sealed class FolderTab
    {
        internal string Path;
        internal string SearchText = string.Empty;
        internal FileSortColumn SortColumn;
        internal bool SortDescending;
        internal bool Missing;
        internal readonly List<string> History = new List<string>();
        internal int HistoryIndex;

        internal FolderTab(string path)
        {
            Path = path;
            History.Add(path);
        }

        internal void SetHistory(string path)
        {
            if (string.Equals(Path, path, StringComparison.OrdinalIgnoreCase)) return;
            History.RemoveRange(HistoryIndex + 1, History.Count - HistoryIndex - 1);
            History.Add(path);
            HistoryIndex = History.Count - 1;
        }
    }

    internal sealed class Place
    {
        public string Path { get; private set; }
        public string Label { get; private set; }

        internal Place(string label, string path)
        {
            Label = label;
            Path = path;
        }
    }

    internal sealed partial class MainWindow
    {
        private readonly SessionStore store;
        private readonly List<FolderTab> tabs = new List<FolderTab>();
        private readonly List<string> bookmarks;
        private readonly StackPanel tabStrip;
        private readonly ScrollViewer tabScroll;
        private readonly StackPanel bookmarkStrip, breadcrumbs;
        private readonly ScrollViewer addressScroll;
        private readonly ListView files;
        private readonly Dictionary<GridViewColumn, FileSortColumn> sortColumns;
        private readonly ListBox quickList;
        private readonly ContextMenu placeMenu;
        private readonly ShellPane nativeFiles;
        private bool nativeFailed;
        internal bool NativeActive { get { return !nativeFailed && nativeFiles != null && nativeFiles.Ready; } }
        private readonly TextBox address;
        private readonly TextBox search;
        private readonly TextBlock status;
        private readonly TextBlock empty;
        private readonly Button back, forward, up, refresh, copy, cut, paste, rename, delete, newFolder, bookmark, addToBar, attachProject;
        private Point dragStart;
        private FileRow dragFolder;
        private FolderTab current;
        private FolderListing listing;
        private FileSearchWindow searchWindow;
        private string[] localClipboard;
        private bool localClipboardMove, localClipboardOnly;
        private uint localClipboardRevision;
        private CancellationTokenSource pending;
        private bool readingQuickAccess;
        private bool closed;

        [DllImport("user32.dll")]
        private static extern uint GetClipboardSequenceNumber();

        internal Window View { get; private set; }
        internal string CurrentPath { get { return current.Path; } }
        internal int TabCount { get { return tabs.Count; } }
        internal int CurrentRowCount { get { return NativeActive ? nativeFiles.Count(2) : files.Items.Count; } }
        internal bool IsLoading { get { return pending != null; } }

        internal MainWindow(SessionStore store, Workspace project = null)
        {
            this.store = store;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ProjectTabs.MainWindow.xaml"))
                View = (Window)XamlReader.Load(stream);
            WindowsAppearance.Attach(View);

            tabStrip = Find<StackPanel>("TabStrip");
            tabScroll = Find<ScrollViewer>("TabScroll");
            EnableHorizontalWheel(tabScroll);
            files = Find<ListView>("FileList");
            var columns = ((GridView)files.View).Columns;
            sortColumns = columns.Select((column, index) => new { column, index })
                .ToDictionary(item => item.column, item => (FileSortColumn)item.index);
            files.AddHandler(GridViewColumnHeader.ClickEvent, new RoutedEventHandler(OnFileColumnClick));
            quickList = Find<ListBox>("QuickList");
            placeMenu = WindowsAppearance.CreateContextMenu();
            bookmarkStrip = Find<StackPanel>("BookmarkStrip");
            breadcrumbs = Find<StackPanel>("Breadcrumbs");
            addressScroll = Find<ScrollViewer>("AddressScroll");
            EnableHorizontalWheel(Find<ScrollViewer>("BookmarkScroll"));
            EnableHorizontalWheel(addressScroll);
            address = Find<TextBox>("Address");
            search = Find<TextBox>("Search");
            status = Find<TextBlock>("Status");
            empty = Find<TextBlock>("EmptyText");

            Button("NewTabButton", () => AddTab(current.Path));
            back = Button("BackButton", () => History(-1));
            forward = Button("ForwardButton", () => History(1));
            up = Button("UpButton", Up);
            refresh = Button("RefreshButton", RefreshCurrentFolder);
            copy = Button("CopyButton", () => PutOnClipboard(false));
            cut = Button("CutButton", () => PutOnClipboard(true));
            paste = Button("PasteButton", Paste);
            rename = Button("RenameButton", Rename);
            delete = Button("DeleteButton", DeleteSelected);
            attachProject = Button("AttachProjectButton", () => {
                if (CurrentWorkspaceId == null) return;
                var rows = Selected();
                if (rows.Count == 1 && rows[0].Folder) AttachFolders(new[] {rows[0].Path});
            });
            Button("FileSearchButton", ShowFileSearch);
            Button("SearchCurrentButton", SearchCurrentFolder);
            newFolder = Button("NewFolderButton", NewFolder);
            bookmark = Button("BookmarkButton", AddBookmark);
            addToBar = Button("AddToBarButton", AddBookmark);
            Button("EditAddressButton", EditAddress);
            address.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    var path = address.Text;
                    CloseAddressEditor();
                    Navigate(path);
                }
                else if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    CloseAddressEditor();
                    Find<Button>("EditAddressButton").Focus();
                }
            };
            address.LostKeyboardFocus += (s, e) => CloseAddressEditor();
            search.TextChanged += (s, e) =>
            {
                if (current != null) current.SearchText = search.Text;
            };
            search.KeyDown += (s, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                Do(SearchCurrentFolder);
            };

            SetupFileMenu();
            SetupQuickList();
            SetupBookmarkDrop();
            SetupComputerDrives();
            nativeFiles = new ShellPane(false, Navigate, UseFallbackFiles);
            nativeFiles.FolderContext = () => {
                if (CurrentWorkspaceId == null) return false;
                var selected = nativeFiles.SelectedPaths().ToArray();
                if (selected.Length == 0 || !selected.All(Directory.Exists)) return false;
                var point = System.Windows.Forms.Control.MousePosition;
                var owner = new System.Windows.Interop.WindowInteropHelper(View).Handle;
                return ShellFileCommands.FolderMenu(owner, selected, point.X, point.Y, () => Do(() => AttachFolders(selected)));
            };
            nativeFiles.BlankDoubleClick = Up;
            nativeFiles.ShouldHandleBlankClick = () => preferences != null && preferences.DoubleUp;
            nativeFiles.ConfiguredKey = RunConfiguredKey;
            files.PreviewMouseDoubleClick += (s,e) => {
                if (preferences.DoubleUp && e.ChangedButton == MouseButton.Left &&
                    Ancestor<ListViewItem>(e.OriginalSource as DependencyObject) == null &&
                    Ancestor<GridViewColumnHeader>(e.OriginalSource as DependencyObject) == null) { e.Handled = true; Up(); }
            };
            Find<Grid>("FolderHost").Children.Add(nativeFiles);
            var selectionTimer = new System.Windows.Threading.DispatcherTimer {
                Interval = TimeSpan.FromMilliseconds(250)
            };
            int oldSelected = -1, oldTotal = -1;
            selectionTimer.Tick += (s,e) => {
                if (!NativeActive || current == null || listing == null) return;
                int selected = nativeFiles.Count(1), total = nativeFiles.Count(2);
                UpdateProjectAttach(selected);
                if (selected == oldSelected && total == oldTotal) return;
                oldSelected = selected;
                oldTotal = total;
                UpdateButtons();
                ShowCount();
            };
            View.Loaded += (s,e) => selectionTimer.Start();
            View.Closed += (s,e) => selectionTimer.Stop();

            var saved = store.Load();
            preferences = saved.Preferences ?? new ManagerPreferences();
            View.Tag = this;
            preferences.NormalizeKeys();
            Button("SettingsButton", OpenSettings);
            ApplyLayout();
            bookmarks = DistinctPaths(saved.Bookmarks);
            SetupProjects(project);
            if (project != null)
            {
                foreach (var path in project.Tabs)
                    tabs.Add(new FolderTab(path) { Missing = !Directory.Exists(path) });
                saved.SelectedIndex = project.SelectedIndex;
            }
            else foreach (var path in ValidPaths(preferences.RestoreTabs ? saved.Paths : null))
                tabs.Add(new FolderTab(path));
            if (tabs.Count == 0) tabs.Add(new FolderTab(DefaultFolder()));

            RefreshBookmarks();
            View.PreviewKeyDown += OnShortcut;
            View.Closing += (s, e) =>
            {
                closed = true;
                if (pending != null) pending.Cancel();
                try { Save(); }
                catch (Exception error) { MessageBox.Show(View, error.Message, "会话保存失败"); }
            };
            View.Loaded += (s, e) =>
            {
                if (current == null)
                    Select(tabs[Math.Max(0, Math.Min(saved.SelectedIndex, tabs.Count - 1))]);
            };
        }

        private static IEnumerable<string> ValidPaths(IEnumerable<string> paths)
        {
            foreach (var path in paths ?? Enumerable.Empty<string>())
            {
                string normalized;
                if (string.IsNullOrWhiteSpace(path)) continue;
                try { normalized = Files.NormalizeFolder(path); }
                catch (ArgumentException) { continue; }
                catch (NotSupportedException) { continue; }
                catch (IOException) { continue; }
                yield return normalized;
            }
        }

        private static List<string> DistinctPaths(IEnumerable<string> paths)
        {
            return ValidPaths(paths).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static string DefaultFolder()
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            return Directory.Exists(home) ? home : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        private T Find<T>(string name) where T : class { return (T)View.FindName(name); }

        private static void EnableHorizontalWheel(ScrollViewer viewer)
        {
            viewer.PreviewMouseWheel += (sender, e) =>
            {
                if (viewer.ScrollableWidth <= 0) return;
                viewer.ScrollToHorizontalOffset(viewer.HorizontalOffset - e.Delta * 0.5);
                e.Handled = true;
            };
        }

        private Button Button(string name, Action action)
        {
            var button = Find<Button>(name);
            button.Click += (s, e) => Do(action);
            return button;
        }

        private void SetupFileMenu()
        {
            var menu = WindowsAppearance.CreateContextMenu();
            AddMenu(menu, "打开", OpenSelected);
            AddMenu(menu, "在新标签打开", () => AddTab(Selected()[0].Path));
            menu.Items.Add(new Separator());
            AddMenu(menu, "复制", () => PutOnClipboard(false));
            AddMenu(menu, "剪切", () => PutOnClipboard(true));
            AddMenu(menu, "粘贴到当前目录", Paste);
            AddMenu(menu, "重命名", Rename);
            AddMenu(menu, "新建文件夹", NewFolder);
            menu.Items.Add(new Separator());
            AddMenu(menu, "用 Windows 文件资源管理器查看", OpenInExplorer);
            AddMenu(menu, "收藏此文件夹", () => AddBookmarkPaths(new[] { Selected()[0].Path }));
            var attach = AddMenu(menu, "添加到当前项目", () => AttachFolders(Selected().Select(row => row.Path).ToArray()));
            var deleteItem = AddMenu(menu, "删除", DeleteSelected);
            menu.Opened += (s, e) =>
            {
                var selection = Selected();
                SetMenu(menu, 0, selection.Count == 1);
                SetMenu(menu, 1, selection.Count == 1 && selection[0].Folder);
                SetMenu(menu, 3, selection.Count > 0);
                SetMenu(menu, 4, selection.Count > 0);
                SetMenu(menu, 5, listing != null);
                SetMenu(menu, 6, selection.Count == 1);
                SetMenu(menu, 7, listing != null);
                SetMenu(menu, 10, selection.Count == 1 && selection[0].Folder);
                attach.Visibility = CurrentWorkspaceId != null && selection.Count > 0 && selection.All(row => row.Folder)
                    ? Visibility.Visible : Visibility.Collapsed;
                deleteItem.IsEnabled = selection.Count > 0;
            };
            files.ContextMenu = menu;
            files.PreviewMouseRightButtonDown += (s, e) =>
            {
                var row = Ancestor<ListViewItem>(e.OriginalSource as DependencyObject);
                if (row == null) files.UnselectAll();
                else if (!row.IsSelected)
                {
                    files.UnselectAll();
                    row.IsSelected = true;
                }
            };
            files.MouseDoubleClick += (s, e) =>
            {
                if (Ancestor<ListViewItem>(e.OriginalSource as DependencyObject) != null) Do(OpenSelected);
            };
            files.SelectionChanged += (s, e) =>
            {
                UpdateButtons();
                if (listing != null) ShowCount();
            };
        }

        private void SetupQuickList()
        {
            var places = new List<Place>();
            AddPlace(places, "桌面", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            AddPlace(places, "文档", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            AddPlace(places, "下载", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
            AddPlace(places, "图片", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
            quickList.ItemsSource = places;
            WirePlaces(quickList);
            View.Loaded += (s, e) => RefreshQuickAccess();
            View.Activated += (s, e) => RefreshQuickAccess();
        }

        private void RefreshCurrentFolder()
        {
            RefreshQuickAccess();
            Load(current.Path, false, null);
        }

        private void RefreshQuickAccess()
        {
            if (readingQuickAccess || closed) return;
            readingQuickAccess = true;
            var dispatcher = View.Dispatcher;
            var reader = new Thread(() =>
            {
                var pinned = ReadQuickAccess();
                if (dispatcher.HasShutdownStarted) return;
                dispatcher.BeginInvoke(new Action(() =>
                {
                    readingQuickAccess = false;
                    if (closed || pinned == null) return;
                    var existing = quickList.Items.OfType<Place>().ToArray();
                    if (existing.Length == pinned.Count && existing.Zip(pinned, (left, right) =>
                        left.Label == right.Label && string.Equals(left.Path, right.Path, StringComparison.OrdinalIgnoreCase)).All(equal => equal)) return;
                    quickList.ItemsSource = pinned;
                    SelectCurrentPlace();
                }));
            });
            reader.IsBackground = true;
            reader.SetApartmentState(ApartmentState.STA);
            reader.Start();
        }

        private static List<Place> ReadQuickAccess()
        {
            dynamic shell = null, access = null, items = null;
            try
            {
                var shellType = Type.GetTypeFromProgID("Shell.Application");
                if (shellType == null) return null;
                shell = Activator.CreateInstance(shellType);
                access = shell.NameSpace("shell:::{679f85cb-0220-4080-b29b-5540cc05aab6}");
                if (access == null) return null;
                items = access.Items();
                if (items == null) return null;
                var places = new List<Place>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int count = items.Count;
                for (int i = 0; i < count; i++)
                {
                    dynamic item = null;
                    try
                    {
                        item = items.Item(i);
                        if (item == null || !(bool)item.IsFolder || !(bool)item.IsFileSystem) continue;
                        object pin = item.ExtendedProperty("System.Home.IsPinned");
                        if (!(pin is bool) || !(bool)pin) continue;
                        string path = item.Path;
                        string label = item.Name;
                        if (!string.IsNullOrEmpty(path) && Path.IsPathRooted(path) && seen.Add(path.TrimEnd('\\', '/')))
                            places.Add(new Place(string.IsNullOrEmpty(label) ? FolderName(path) : label, path));
                    }
                    catch (COMException) { }
                    catch (RuntimeBinderException) { }
                    finally { ReleaseShellObject((object)item); }
                }
                return places;
            }
            catch (COMException) { return null; }
            catch (RuntimeBinderException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            finally
            {
                ReleaseShellObject((object)items);
                ReleaseShellObject((object)access);
                ReleaseShellObject((object)shell);
            }
        }

        private static void ReleaseShellObject(object value)
        {
            if (value != null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
        }

        private static void AddPlace(List<Place> places, string label, string path)
        {
            if (!string.IsNullOrWhiteSpace(path)) places.Add(new Place(label, path));
        }

        private void SetupBookmarkDrop()
        {
            var bar = Find<Border>("BookmarkBar");
            bar.PreviewDragOver += (s, e) =>
            {
                e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && (e.AllowedEffects & DragDropEffects.Copy) != 0
                    ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            bar.PreviewDrop += (s, e) =>
            {
                e.Handled = true;
                e.Effects = DragDropEffects.None;
                if ((e.AllowedEffects & DragDropEffects.Copy) == 0) return;
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths == null) return;
                Do(() =>
                {
                    var folders = paths.Where(Directory.Exists).ToArray();
                    if (folders.Length == 0)
                    {
                        status.Text = "快捷栏只接受文件夹。";
                        return;
                    }
                    AddBookmarkPaths(folders);
                    e.Effects = DragDropEffects.Copy;
                });
            };
            files.PreviewMouseLeftButtonDown += (s, e) =>
            {
                var item = Ancestor<ListViewItem>(e.OriginalSource as DependencyObject);
                var row = item == null ? null : item.DataContext as FileRow;
                dragFolder = row != null && row.Folder ? row : null;
                dragStart = e.GetPosition(files);
            };
            files.PreviewMouseMove += (s, e) =>
            {
                if (dragFolder == null || e.LeftButton != MouseButtonState.Pressed) return;
                var travel = e.GetPosition(files) - dragStart;
                if (Math.Abs(travel.X) < SystemParameters.MinimumHorizontalDragDistance &&
                    Math.Abs(travel.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                var path = dragFolder.Path;
                dragFolder = null;
                e.Handled = true;
                Do(() => DragDrop.DoDragDrop(files, new DataObject(DataFormats.FileDrop, new[] { path }), DragDropEffects.Copy));
            };
        }

        private void WirePlaces(ListBox list)
        {
            Place leftPressed = null;
            list.PreviewMouseDown += (s, e) =>
            {
                leftPressed = null;
                if (e.ChangedButton == MouseButton.Left)
                {
                    var item = Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject);
                    leftPressed = item == null ? null : item.DataContext as Place;
                }
                else if (e.ChangedButton == MouseButton.Right) e.Handled = true;
            };
            list.PreviewMouseUp += (s, e) =>
            {
                var item = Ancestor<ListBoxItem>(e.OriginalSource as DependencyObject);
                var place = item == null ? null : item.DataContext as Place;
                var pressed = leftPressed;
                leftPressed = null;
                if (place == null) return;
                if (e.ChangedButton == MouseButton.Left && ReferenceEquals(pressed, place)) OpenPlace(place);
                if (e.ChangedButton != MouseButton.Right) return;
                e.Handled = true;
                ShowPlaceMenu(place, item, false);
            };
            list.KeyDown += (s, e) =>
            {
                var place = list.SelectedItem as Place;
                if (place == null) return;
                if (e.Key == Key.Enter)
                {
                    OpenPlace(place);
                    e.Handled = true;
                }
                else if (e.Key == Key.Apps || e.Key == Key.F10 && (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                {
                    var item = list.ItemContainerGenerator.ContainerFromItem(place) as ListBoxItem;
                    if (item == null) return;
                    e.Handled = true;
                    ShowPlaceMenu(place, item, true);
                }
            };
        }

        private async void LocatePlaceInExplorer(Place place)
        {
            try { await Task.Run(() => ShellFileCommands.SelectInExplorer(place.Path)); }
            catch (Exception error)
            {
                Debug.WriteLine(error);
                if (!closed) status.Text = "无法在资源管理器中定位：" + place.Label;
            }
        }

        private void ShowPlaceMenu(Place place, ListBoxItem item, bool keyboard)
        {
            placeMenu.IsOpen = false;
            placeMenu.Items.Clear();
            AddMenu(placeMenu, "打开", () => Navigate(place.Path));
            AddMenu(placeMenu, "在新标签打开", () => AddTab(place.Path));
            AddMenu(placeMenu, "在资源管理器中定位", () => LocatePlaceInExplorer(place));
            placeMenu.Items.Add(new Separator());
            AddMenu(placeMenu, "粘贴到此文件夹", () => PasteInto(place.Path));
            if (!string.Equals(place.Path.TrimEnd('\\', '/'), Path.GetPathRoot(place.Path).TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase))
            {
                AddMenu(placeMenu, "复制文件夹", () => PutPathsOnClipboard(new[] { place.Path }, false));
                AddMenu(placeMenu, "剪切文件夹", () => PutPathsOnClipboard(new[] { place.Path }, true));
                AddMenu(placeMenu, "删除文件夹…", () => DeletePaths(new[] { place.Path }, true));
            }
            AddMenu(placeMenu, "复制路径", () => Clipboard.SetText(place.Path));
            AddMenu(placeMenu, "添加到书签", () => AddBookmarkPaths(new[] { place.Path }));
            placeMenu.PlacementTarget = item;
            placeMenu.Placement = keyboard ? System.Windows.Controls.Primitives.PlacementMode.Bottom :
                System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            placeMenu.IsOpen = true;
        }

        private void OpenPlace(Place place)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) AddTab(place.Path);
            else Navigate(place.Path);
        }

        private static T Ancestor<T>(DependencyObject node) where T : DependencyObject
        {
            while (node != null)
            {
                var match = node as T;
                if (match != null) return match;
                var content = node as FrameworkContentElement;
                node = content != null ? content.Parent : node is Visual ? VisualTreeHelper.GetParent(node) : null;
            }
            return null;
        }

        private MenuItem AddMenu(ContextMenu menu, string caption, Action action)
        {
            var item = new MenuItem { Header = caption };
            item.Click += (s, e) => Do(action);
            menu.Items.Add(item);
            return item;
        }

        private static void SetMenu(ContextMenu menu, int index, bool enabled)
        {
            ((MenuItem)menu.Items[index]).IsEnabled = enabled;
        }

        internal void OpenExternalFolder(string path)
        {
            if (!string.IsNullOrEmpty(path)) Do(() => {
                var folder = Path.GetFullPath(path);
                var tab = tabs.FirstOrDefault(t => string.Equals(t.Path, folder, StringComparison.OrdinalIgnoreCase));
                if (tab == null) AddTab(folder);
                else if (tab != current) Select(tab);
            });
            if (View.WindowState == WindowState.Minimized) View.WindowState = WindowState.Normal;
            View.Activate();
        }

        private void AddTab(string path)
        {
            var tab = new FolderTab(path);
            tabs.Add(tab);
            Select(tab);
        }

        private void CloseTab(FolderTab tab)
        {
            if (tabs.Count == 1) return;
            int index = tabs.IndexOf(tab);
            tabs.Remove(tab);
            if (current == tab) Select(tabs[Math.Min(index, tabs.Count - 1)]);
            else RenderTabs();
            Save();
        }

        private void Select(FolderTab tab)
        {
            current = tab;
            address.Text = tab.Path;
            search.Text = tab.SearchText;
            UpdateSortHeaders();
            RenderTabs();
            Load(tab.Path, false, null);
        }

        private void RenderTabs()
        {
            HighlightFolders();
            tabStrip.Children.Clear();
            Border activeTab = null;
            foreach (var tab in tabs)
            {
                var item = tab;
                var active = item == current;
                var caption = (item.Missing ? "⚠ " : "") + FolderName(item.Path);
                var panel = new DockPanel { LastChildFill = true };
                var surface = new Border
                {
                    Child = panel, MinWidth = 112, MaxWidth = 204, Height = 39, Margin = new Thickness(0, 0, 5, 0),
                    CornerRadius = new CornerRadius(8, 8, 0, 0), BorderThickness = new Thickness(0, 2, 0, 0)
                };
                surface.SetResourceReference(Border.BackgroundProperty, active ? "Surface" : "Panel");
                surface.SetResourceReference(Border.BorderBrushProperty, active ? "Accent" : "Panel");
                if (tabs.Count > 1)
                {
                    var close = new Button { Content = "×", Padding = new Thickness(3, 0, 3, 1), MinHeight = 23,
                        FontSize = 16, Width = 24, Margin = new Thickness(0, 3, 5, 4), ToolTip = "关闭标签" };
                    close.SetResourceReference(Control.ForegroundProperty, "Muted");
                    AutomationProperties.SetName(close, "关闭标签 " + caption);
                    close.Click += (sender, e) => Do(() => CloseTab(item));
                    DockPanel.SetDock(close, Dock.Right);
                    panel.Children.Add(close);
                }
                var tabLabel = new DockPanel();
                tabLabel.Children.Add(new ShellIcon { ItemPath = item.Path, Margin = new Thickness(0, 0, 7, 0) });
                tabLabel.Children.Add(new TextBlock { Text = caption, TextTrimming = TextTrimming.CharacterEllipsis });
                var title = new Button { Content = tabLabel,
                    ToolTip = item.Path, Padding = new Thickness(9, 3, 8, 4), MinHeight = 27, Margin = new Thickness(3, 3, 0, 4),
                    FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal };
                AutomationProperties.SetName(title, "切换到标签 " + caption);
                title.PreviewMouseLeftButtonDown += (sender, e) => {
                    if (preferences.DoubleClose && e.ClickCount == 2) {
                        e.Handled = true;
                        CloseTab(item);
                    }
                };
                title.Click += (sender, e) => { if (current != item) Select(item); };
                panel.Children.Add(title);
                tabStrip.Children.Add(surface);
                if (active) activeTab = surface;
            }
            if (activeTab == null) return;
            var selected = activeTab;
            View.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
            {
                if (tabStrip.Children.Contains(selected)) selected.BringIntoView();
            }));
        }

        private static string FolderName(string path)
        {
            var name = Path.GetFileName(path.TrimEnd('\\', '/'));
            return string.IsNullOrWhiteSpace(name) || name.EndsWith(":") ? path : name;
        }

        private void Navigate(string value)
        {
            Do(() => Load(Files.NormalizeFolder(value), true, null));
        }

        private void EditAddress()
        {
            addressScroll.Visibility = Visibility.Collapsed;
            address.Visibility = Visibility.Visible;
            address.Focus();
            address.SelectAll();
        }

        private void CloseAddressEditor()
        {
            address.Visibility = Visibility.Collapsed;
            addressScroll.Visibility = Visibility.Visible;
            address.Text = current.Path;
        }

        private void RenderAddress(string path)
        {
            if (!address.IsKeyboardFocusWithin) address.Text = path;
            Find<ShellIcon>("AddressIcon").ItemPath = path;
            breadcrumbs.Children.Clear();
            var root = Path.GetPathRoot(path);
            var segmentPath = root;
            AddBreadcrumb(root.TrimEnd('\\', '/'), root);
            foreach (var segment in path.Substring(root.Length).Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var separator = new TextBlock { Text = "›", VerticalAlignment = VerticalAlignment.Center };
                separator.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                breadcrumbs.Children.Add(separator);
                segmentPath = Path.Combine(segmentPath, segment);
                AddBreadcrumb(segment, segmentPath);
            }
            addressScroll.ScrollToRightEnd();
        }

        private void AddBreadcrumb(string caption, string path)
        {
            var button = new Button { Content = new TextBlock { Text = caption, TextTrimming = TextTrimming.CharacterEllipsis },
                ToolTip = path, MaxWidth = 195, MinHeight = 26, Padding = new Thickness(7, 2, 7, 2) };
            button.Click += (s, e) => Navigate(path);
            breadcrumbs.Children.Add(button);
        }

        private void History(int offset)
        {
            var index = current.HistoryIndex + offset;
            if (index >= 0 && index < current.History.Count)
                Load(current.History[index], false, index);
        }

        private void Up()
        {
            var parent = Directory.GetParent(current.Path);
            if (parent != null) Navigate(parent.FullName);
        }

        private void Load(string path, bool record, int? historyIndex)
        {
            if (pending != null) pending.Cancel();
            var request = new CancellationTokenSource();
            var token = request.Token;
            pending = request;
            var tab = current;
            listing = null;
            files.ItemsSource = null;
            empty.Visibility = Visibility.Visible;
            empty.Text = "正在读取目录…";
            RenderAddress(path);
            status.Text = path;
            UpdateButtons();
            bool useShell = NativeActive;
            nativeFiles.IsEnabled = false;
            Task.Run(() => {
                if (!useShell) return Files.ReadFolder(path, token);
                // The Shell view enumerates and tracks its own items.
                using (var entries = Directory.EnumerateFileSystemEntries(path).GetEnumerator())
                    entries.MoveNext();
                return new FolderListing(new List<FileRow>(), 0);
            }, token).ContinueWith(work =>
            {
                var failure = work.IsFaulted ? work.Exception.GetBaseException() : null;
                View.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (pending == request) pending = null;
                    var relevant = !closed && current == tab && !token.IsCancellationRequested;
                    request.Dispose();
                    if (!relevant) return;
                    nativeFiles.IsEnabled = true;
                    if (failure != null)
                    {
                        if (path == tab.Path)
                        {
                            tab.Missing = !Directory.Exists(path);
                            nativeFiles.Visibility = Visibility.Hidden;
                            files.Visibility = Visibility.Collapsed;
                            RenderTabs();
                        }
                        empty.Text = tab.Missing ? "路径不存在：" + tab.Path : "无法读取目录";
                        status.Text = path + "  ·  " + failure.Message;
                        RenderAddress(tab.Path);
                        UpdateButtons();
                        return;
                    }
                    if (work.IsCanceled) return;

                    if (record) tab.SetHistory(path);
                    if (historyIndex.HasValue) tab.HistoryIndex = historyIndex.Value;
                    tab.Path = path;
                    tab.Missing = false;
                    if (!nativeFailed) nativeFiles.Visibility = Visibility.Visible;
                    else files.Visibility = Visibility.Visible;
                    listing = work.Result;
                    SelectCurrentPlace();
                    RenderTabs();
                    PresentListing();
                    if (NativeActive)
                    {
                        try { nativeFiles.Browse(path); }
                        catch (COMException) { UseFallbackFiles(); }
                    }
                    UpdateButtons();
                    try { Save(); }
                    catch (Exception error) { status.Text = "无法保存当前会话：" + error.Message; }
                }));
            });
        }

        private void UseFallbackFiles()
        {
            nativeFailed = true;
            nativeFiles.Visibility = Visibility.Collapsed;
            files.Visibility = Visibility.Visible;
            if (!closed && current != null) Load(current.Path, false, null);
        }

        private void PresentListing()
        {
            if (NativeActive)
            {
                files.Visibility = empty.Visibility = Visibility.Collapsed;
                ShowCount();
                return;
            }
            var view = new ListCollectionView(listing.Items);
            view.CustomSort = new FileRowComparer(current.SortColumn, current.SortDescending);
            files.ItemsSource = view;
            empty.Visibility = files.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            empty.Text = "此目录为空";
            ShowCount();
        }

        private void OnFileColumnClick(object sender, RoutedEventArgs e)
        {
            var header = e.OriginalSource as GridViewColumnHeader;
            FileSortColumn column;
            if (current == null || header == null || header.Role != GridViewColumnHeaderRole.Normal ||
                header.Column == null || !sortColumns.TryGetValue(header.Column, out column)) return;
            current.SortDescending = current.SortColumn == column ? !current.SortDescending :
                column == FileSortColumn.Modified || column == FileSortColumn.Size;
            current.SortColumn = column;
            UpdateSortHeaders();

            var view = files.ItemsSource as ListCollectionView;
            if (view == null) return;
            var selection = Selected();
            view.CustomSort = new FileRowComparer(column, current.SortDescending);
            foreach (var row in selection)
                if (!files.SelectedItems.Contains(row)) files.SelectedItems.Add(row);
        }

        private void UpdateSortHeaders()
        {
            foreach (var column in sortColumns)
            {
                var title = ((string)column.Key.Header).TrimEnd(' ', '▲', '▼');
                column.Key.Header = column.Value == current.SortColumn
                    ? title + (current.SortDescending ? " ▼" : " ▲") : title;
            }
        }

        private void ShowCount()
        {
            var selected = listing == null ? 0 : NativeActive ? nativeFiles.Count(1) : files.SelectedItems.Count;
            status.Text = string.Format("{0} 项  ·  {1}{2}{3}", CurrentRowCount, current.Path,
                selected == 0 ? "" : "  ·  已选 " + selected + " 项",
                listing.Unreadable == 0 ? "" : "  ·  " + listing.Unreadable + " 项无法读取");
        }

        private void UpdateButtons()
        {
            if (current == null) return;
            var selected = listing == null ? 0 : NativeActive ? nativeFiles.Count(1) : files.SelectedItems.Count;
            back.IsEnabled = current.HistoryIndex > 0;
            forward.IsEnabled = current.HistoryIndex + 1 < current.History.Count;
            up.IsEnabled = Directory.GetParent(current.Path) != null;
            refresh.IsEnabled = pending == null;
            copy.IsEnabled = cut.IsEnabled = delete.IsEnabled = selected > 0;
            paste.IsEnabled = newFolder.IsEnabled = bookmark.IsEnabled = listing != null;
            addToBar.IsEnabled = listing != null;
            rename.IsEnabled = selected == 1;
            UpdateProjectAttach(selected);
            UpdateBookmarkIcon();
        }

        private void UpdateProjectAttach(int selected)
        {
            attachProject.IsEnabled = CurrentWorkspaceId != null && listing != null && selected == 1 &&
                (NativeActive ? nativeFiles.HasSingleSelectedFolder() : files.SelectedItem is FileRow && ((FileRow)files.SelectedItem).Folder);
        }

        private List<FileRow> Selected() { if (listing == null) return new List<FileRow>(); if (!NativeActive) return files.SelectedItems.Cast<FileRow>().ToList();
            return nativeFiles.SelectedPaths().Select(path => new FileRow(Directory.Exists(path)
                ? (FileSystemInfo)new DirectoryInfo(path) : new FileInfo(path))).ToList(); }

        private void OpenSelected()
        {
            var rows = Selected();
            if (rows.Count != 1) return;
            var row = rows[0];
            if (row.Folder) Navigate(row.Path);
            else Process.Start(new ProcessStartInfo(row.Path) { UseShellExecute = true });
        }

        private void OpenInExplorer()
        {
            var rows = Selected();
            var argument = rows.Count == 1 ? "/select,\"" + rows[0].Path + "\"" : "\"" + current.Path + "\"";
            LaunchExplorer(argument);
        }

        internal static void LaunchExplorer(string argument)
        {
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "explorer.exe"), argument) { UseShellExecute = true });
        }

        private void ShowFileSearch()
        {
            if (searchWindow == null)
            {
                searchWindow = new FileSearchWindow(View, current.Path, tabs.Select(tab => tab.Path).ToArray(),
                    bookmarks.ToArray(), AddTab, PutPathsOnClipboard, paths => DeletePaths(paths, false));
                searchWindow.View.Closed += (s, e) => searchWindow = null;
                searchWindow.View.Show();
                return;
            }
            if (searchWindow.View.WindowState == WindowState.Minimized) searchWindow.View.WindowState = WindowState.Normal;
            searchWindow.View.Activate();
        }

        private void SearchCurrentFolder()
        {
            if (current == null) return;
            ShowFileSearch();
            searchWindow.SearchFolder(current.Path, search.Text.Trim());
        }

        private void PutOnClipboard(bool move)
        {
            var selection = Selected();
            if (selection.Count == 0) return;
            PutPathsOnClipboard(selection.Select(row => row.Path).ToArray(), move);
        }

        private void PutPathsOnClipboard(string[] paths, bool move)
        {
            var before = GetClipboardSequenceNumber();
            bool systemClipboard = false;
            try
            {
                systemClipboard = ShellFileCommands.CopyToClipboard(View, paths, move) && GetClipboardSequenceNumber() != before;
            }
            catch (ExternalException) { }
            catch (UnauthorizedAccessException) { }
            localClipboard = paths;
            localClipboardMove = move;
            localClipboardOnly = !systemClipboard;
            localClipboardRevision = GetClipboardSequenceNumber();
            status.Text = (move ? "已剪切 " : "已复制 ") + paths.Length + " 项" +
                (systemClipboard ? string.Empty : "（可在本程序内粘贴）");
        }

        private void Paste()
        {
            if (listing != null) PasteInto(current.Path);
        }

        private void PasteInto(string destination)
        {
            if (!Directory.Exists(destination)) throw new IOException("无法访问粘贴目标文件夹：" + destination);
            var revision = GetClipboardSequenceNumber();
            bool move, fromSystem;
            var sources = ReadClipboardFiles(revision, out move, out fromSystem);
            if (sources == null || sources.Length == 0)
            {
                status.Text = "剪贴板里没有可粘贴的文件或文件夹。";
                return;
            }
            if (move) sources = sources.Where(source => !Files.IsInFolder(source, destination)).ToArray();
            if (sources.Length == 0)
            {
                status.Text = "所选项目已在当前文件夹。";
                return;
            }
            var targets = sources.Select(source => Files.TransferTarget(source, destination, !move)).ToArray();
            if (targets.Distinct(StringComparer.OrdinalIgnoreCase).Count() != targets.Length)
                throw new IOException("所选项目包含同名项，无法粘贴到同一目录。");
            int completed = 0;
            try
            {
                for (int i = 0; i < sources.Length; i++)
                {
                    Files.TransferToTarget(sources[i], targets[i], move);
                    completed++;
                }
            }
            catch (Exception error)
            {
                throw new IOException(string.Format("已完成 {0}/{1} 项。\n{2}", completed, sources.Length, error.Message), error);
            }
            finally { if (string.Equals(current.Path, destination, StringComparison.OrdinalIgnoreCase)) Load(destination, false, null); }
            if (move && localClipboardRevision == revision) localClipboard = null;
            if (move && fromSystem && GetClipboardSequenceNumber() == revision)
            {
                try { Clipboard.Clear(); }
                catch (ExternalException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private void DeleteSelected()
        {
            DeletePaths(Selected().Select(row => row.Path).ToArray(), false);
        }

        private void DeletePaths(string[] paths, bool fromSidebar)
        {
            if (paths.Length == 0) return;
            var message = fromSidebar
                ? "将此文件夹及其内容移到回收站？\n\n" + paths[0]
                : string.Format("将选中的 {0} 项移到回收站？", paths.Length);
            if (MessageBox.Show(View, message, "删除", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;

            bool removedFromSidebar = false;
            try
            {
                foreach (var path in paths) Files.Recycle(path);
                removedFromSidebar = fromSidebar;
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (removedFromSidebar &&
                    (string.Equals(current.Path, paths[0], StringComparison.OrdinalIgnoreCase) ||
                    current.Path.StartsWith(paths[0].TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
                    Navigate(Path.GetDirectoryName(paths[0].TrimEnd('\\')));
                else RefreshCurrentFolder();
            }
        }

        private string[] ReadClipboardFiles(uint revision, out bool move, out bool fromSystem)
        {
            var local = localClipboardRevision == revision ? localClipboard : null;
            move = false;
            fromSystem = false;
            if (local == null || !localClipboardOnly)
            {
                try
                {
                    var payload = Clipboard.GetDataObject();
                    var files = payload == null ? null : payload.GetData(DataFormats.FileDrop) as string[];
                    if (files != null && files.Length > 0)
                    {
                        var effect = payload.GetData("Preferred DropEffect", false);
                        var stream = effect as MemoryStream;
                        var bytes = stream != null ? stream.ToArray() : effect as byte[];
                        move = bytes != null && bytes.Length >= 4 && (BitConverter.ToInt32(bytes, 0) & 2) != 0;
                        fromSystem = true;
                        return files;
                    }
                }
                catch (ExternalException error)
                {
                    if (local == null) throw new IOException("暂时无法访问系统剪贴板。请重新复制文件后再粘贴。", error);
                }
                catch (UnauthorizedAccessException error)
                {
                    if (local == null) throw new IOException("暂时无法访问系统剪贴板。请重新复制文件后再粘贴。", error);
                }
            }
            if (local != null) move = localClipboardMove;
            return local;
        }

        private void Rename()
        {
            var selected = Selected();
            if (selected.Count != 1) return;
            var row = selected[0];
            var value = Prompt("重命名", row.Name);
            if (value == null) return;
            Files.Rename(row.Path, value);
            Load(current.Path, false, null);
        }

        private void NewFolder()
        {
            if (listing == null) return;
            var value = Prompt("新建文件夹", "");
            if (value == null) return;
            var path = Path.Combine(current.Path, Files.ValidateName(value));
            if (File.Exists(path) || Directory.Exists(path)) throw new IOException("已存在同名项目。");
            Directory.CreateDirectory(path);
            Load(current.Path, false, null);
        }

        private string Prompt(string title, string original)
        {
            var dialog = new Window { Title = title, Owner = View, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Width = 365, SizeToContent = SizeToContent.Height };
            var panel = new StackPanel { Margin = new Thickness(16) };
            var field = new TextBox { Text = original, MinHeight = 29 };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0) };
            var confirm = new Button { Content = "确定", IsDefault = true, MinWidth = 65, MinHeight = 27,
                Margin = new Thickness(0, 0, 8, 0) };
            confirm.Click += (s, e) => dialog.DialogResult = true;
            buttons.Children.Add(confirm);
            buttons.Children.Add(new Button { Content = "取消", IsCancel = true, MinWidth = 65 });
            panel.Children.Add(field);
            panel.Children.Add(buttons);
            dialog.Content = panel;
            dialog.SetResourceReference(Window.BackgroundProperty, "Surface");
            dialog.SetResourceReference(Window.ForegroundProperty, "Ink");
            WindowsAppearance.Attach(dialog);
            dialog.Loaded += (s, e) => { field.Focus(); field.SelectAll(); };
            return dialog.ShowDialog() == true ? field.Text : null;
        }

        private void RefreshBookmarks()
        {
            var places = bookmarks.Select(path => new Place(FolderName(path), path)).ToList();
            bookmarkStrip.Children.Clear();
            foreach (var place in places)
            {
                var caption = new DockPanel();
                caption.Children.Add(new ShellIcon { ItemPath = place.Path, Margin = new Thickness(0, 0, 6, 0) });
                caption.Children.Add(new TextBlock { Text = place.Label, TextTrimming = TextTrimming.CharacterEllipsis });
                var button = new Button { Content = caption,
                    ToolTip = place.Path, MaxWidth = 195, MinHeight = 27, Padding = new Thickness(10, 3, 10, 3),
                    Margin = new Thickness(3, 0, 0, 0) };
                button.SetResourceReference(Control.BackgroundProperty, "Selected");
                button.SetResourceReference(Control.ForegroundProperty, "SelectionText");
                button.Click += (s, e) => { if (preferences.BookmarkNewTab) AddTab(place.Path); else OpenPlace(place); };
                var menu = WindowsAppearance.CreateContextMenu();
                AddMenu(menu, "在新标签打开", () => AddTab(place.Path));
                AddMenu(menu, "移除书签", () => RemoveBookmark(place.Path));
                button.ContextMenu = menu;
                bookmarkStrip.Children.Add(button);
            }
            Find<TextBlock>("BookmarkHint").Visibility = places.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateBookmarkIcon();
        }

        private void SelectCurrentPlace()
        {
            quickList.SelectedItem = current == null ? null : quickList.Items.OfType<Place>().FirstOrDefault(place =>
                string.Equals(place.Path, current.Path, StringComparison.OrdinalIgnoreCase));
        }

        private void UpdateBookmarkIcon()
        {
            var icon = (TextBlock)bookmark.Content;
            var isSaved = current != null && bookmarks.Contains(current.Path, StringComparer.OrdinalIgnoreCase);
            icon.Text = isSaved ? "\uE735" : "\uE734";
        }

        private void AddBookmark()
        {
            if (listing == null) return;
            AddBookmarkPaths(new[] { current.Path });
        }

        private void AddBookmarkPaths(IEnumerable<string> paths)
        {
            var additions = DistinctPaths(paths).Except(bookmarks, StringComparer.OrdinalIgnoreCase).ToList();
            if (additions.Count == 0)
            {
                status.Text = "该文件夹已收藏。";
                return;
            }
            bookmarks.AddRange(additions);
            SyncBookmarks();
            status.Text = additions.Count == 1 ? "已收藏  ·  " + additions[0] : "已收藏 " + additions.Count + " 个文件夹";
        }

        private void RemoveBookmark(string path)
        {
            if (!bookmarks.Remove(path)) return;
            SyncBookmarks();
        }

        private void SyncBookmarks()
        {
            foreach (var manager in Application.Current.Windows.Cast<Window>().Select(w => w.Tag).OfType<MainWindow>())
            {
                if (manager != this)
                {
                    manager.bookmarks.Clear();
                    manager.bookmarks.AddRange(bookmarks);
                }
                manager.RefreshBookmarks();
            }
            var global = Program.Session.Load();
            global.Bookmarks = bookmarks.ToList();
            Program.Session.Save(global);
        }

        private void Save()
        {
            if (CurrentWorkspaceId != null)
            {
                if (!closed) { snapshotTimer.Stop(); snapshotTimer.Start(); }
                return;
            }
            store.Save(new SessionData { Paths = tabs.Select(tab => tab.Path).ToList(),
                SelectedIndex = tabs.IndexOf(current), Bookmarks = bookmarks.ToList(), Preferences = preferences });
        }

        private void OnShortcut(object sender, KeyEventArgs e)
        {
            Action action = null;
            var modifiers = Keyboard.Modifiers;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (railSearch.IsKeyboardFocusWithin || (rail.IsKeyboardFocusWithin &&
                (key == Key.Delete || key == Key.F2 || key == Key.Enter || key == Key.Space))) return;
            if (RunConfiguredKey(key, modifiers)) { e.Handled = true; return; }
            if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.F)
                action = ShowFileSearch;
            else if (modifiers == ModifierKeys.Control)
            {
                switch (key)
                {
                    case Key.L: action = EditAddress; break;
                    case Key.F: action = () => { search.Focus(); search.SelectAll(); }; break;
                    case Key.D: action = AddBookmark; break;
                    case Key.C: if (files.IsKeyboardFocusWithin) action = () => PutOnClipboard(false); break;
                    case Key.X: if (files.IsKeyboardFocusWithin) action = () => PutOnClipboard(true); break;
                    case Key.V: if (!(e.OriginalSource is TextBox)) action = Paste; break;
                }
            }
            else if (modifiers == ModifierKeys.Alt)
            {
                if (key == Key.Left) action = () => History(-1);
                if (key == Key.Right) action = () => History(1);
                if (key == Key.Up) action = Up;
            }
            else if (modifiers == ModifierKeys.None)
            {
                if (key == Key.F5) action = RefreshCurrentFolder;
                if (key == Key.F2 && files.IsKeyboardFocusWithin) action = Rename;
                if (key == Key.Delete && files.IsKeyboardFocusWithin) action = DeleteSelected;
                if (key == Key.Enter && files.IsKeyboardFocusWithin) action = OpenSelected;
            }
            if (action == null) return;
            e.Handled = true;
            Do(action);
        }

        private void Do(Action action)
        {
            try { action(); }
            catch (Exception error) { MessageBox.Show(View, error.Message, "无法完成操作", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }

        internal void OpenTestFolders(string[] paths)
        {
            tabs.Clear();
            tabs.AddRange(paths.Select(path => new FolderTab(path)));
            Select(tabs[tabs.Count - 1]);
        }

        internal void CloseOtherForTest() { CloseTab(tabs.Last()); }
        internal void SelectTestTab(int index) { Select(tabs[index]); }
        internal void AddTestBookmark() { AddBookmark(); }
    }
}
