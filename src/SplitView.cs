using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;

namespace ProjectTabs
{
    internal sealed partial class MainWindow
    {
        private sealed class FolderPane
        {
            internal string Root;
            internal Button Zoom = new Button { Padding = new Thickness(8,0,8,0) };
            internal FolderTab Tab;
            internal Border Frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5) };
            internal TextBlock Title = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(7,5,4,5) };
            internal TextBlock Message = Hint("正在读取目录…");
            internal ListView List = new ListView { BorderThickness = new Thickness(0), SelectionMode = SelectionMode.Extended };
            internal FolderListing Data;
            internal CancellationTokenSource Request;
            internal void Cancel() { if (Request != null) Request.Cancel(); }
        }

        private readonly List<FolderPane> panes = new List<FolderPane>();
        private readonly HashSet<string> closedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private PaneLayout layout = new PaneLayout();
        private FolderPane maximized;
        private FolderPane activePane;
        private ScrollViewer splitScroll;
        private Canvas canvas;

        private void SetupSplitView()
        {
            splitScroll = Find<ScrollViewer>("SplitScroll");
            canvas = Find<Canvas>("SplitCanvas");
            splitScroll.SizeChanged += delegate { ArrangePanes(); };
            Button("SingleMode", () => { if (activePane != null) Select(singleTab); });
            var splitButton = Button("SplitMode", () => {
                if (activePane == null) EnterSplit();
                else if (maximized != null) TogglePane(maximized);
            });
            splitButton.ToolTip = "平铺项目文件夹 · 右键恢复默认布局";
            var menu = WindowsAppearance.CreateContextMenu();
            var reset = AddMenu(menu, "恢复全部分窗和默认布局", ResetPanes);
            menu.Opened += delegate { reset.IsEnabled = activePane != null; };
            splitButton.ContextMenu = menu;
            ShowMode(false);
        }

        private void ShowMode(bool split)
        {
            tabScroll.Visibility = split ? Visibility.Collapsed : Visibility.Visible;
            Find<Button>("NewTabButton").Visibility = tabScroll.Visibility;
            StyleProjectTab(Find<Button>("SingleMode"), !split);
            StyleProjectTab(Find<Button>("SplitMode"), split);
            Find<Grid>("FolderHost").Visibility = split ? Visibility.Collapsed : Visibility.Visible;
            splitScroll.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        }

        private void EnterSplit()
        {
            if (activePane != null || singleTab == null) return;
            var project = Program.Projects.Find(CurrentWorkspaceId);
            if (project == null || project.Roots.Count == 0)
            {
                status.Text = "请先打开项目并关联文件夹";
                return;
            }
            if (pending != null) { pending.Cancel(); pending = null; }
            closedRoots.Clear();
            closedRoots.UnionWith(layout.Hidden.Intersect(project.Roots, StringComparer.OrdinalIgnoreCase));
            if (closedRoots.Count == project.Roots.Count) closedRoots.Clear();
            ShowMode(true);
            RebuildPanes(project);
            if (!layout.Split) SavePaneLayout(true);
        }

        private void LeaveSplit()
        {
            if (activePane == null) return;
            foreach (var pane in panes) pane.Cancel();
            maximized = null;
            handles.Clear();
            closedRoots.Clear();
            panes.Clear();
            canvas.Children.Clear();
            activePane = null;
            listing = null;
            SetColumns();
            ShowMode(false);
        }

        private void SyncPanes(Workspace project)
        {
            if (activePane == null) return;
            if (project == null) { Select(singleTab); return; }
            closedRoots.IntersectWith(project.Roots);
            if (project.Layout != null && project.Layout.Order.Count == 0) layout.Order.Clear();
            var visible = OrderedRoots(project).Where(root => !closedRoots.Contains(root));
            if (!visible.Any()) Select(singleTab);
            else if (!panes.Select(p => p.Root).SequenceEqual(visible)) RebuildPanes(project);
        }

        private void RebuildPanes(Workspace project)
        {
            var old = panes.ToDictionary(p => p.Root, StringComparer.OrdinalIgnoreCase);
            panes.Clear();
            canvas.Children.Clear();
            foreach (var root in OrderedRoots(project))
            {
                if (closedRoots.Contains(root)) continue;
                FolderPane pane;
                if (old.TryGetValue(root, out pane)) old.Remove(root);
                else pane = CreatePane(root);
                panes.Add(pane);
                canvas.Children.Add(pane.Frame);
            }
            foreach (var removed in old.Values) removed.Cancel();
            handles.Clear();
            if (!panes.Contains(maximized)) maximized = null;
            ArrangePanes();
            ActivatePane(panes.Contains(activePane) ? activePane :
                panes.FirstOrDefault(p => String.Equals(p.Root, singleTab.Path, StringComparison.OrdinalIgnoreCase)) ?? panes[0]);
            activePane.Frame.BringIntoView();
        }

        private IEnumerable<string> OrderedRoots(Workspace project)
        {
            var comparer = StringComparer.OrdinalIgnoreCase;
            return layout.Order.Intersect(project.Roots, comparer).Union(project.Roots, comparer);
        }

        private void SavePaneLayout(bool split)
        {
            if (CurrentWorkspaceId == null) return;
            layout.Split = split;
            layout.Hidden = closedRoots.ToList();
            try { Program.Projects.SaveLayout(CurrentWorkspaceId, layout); }
            catch (Exception ex) { status.Text = "布局保存失败 · " + ex.Message; }
        }

        private void ResetPanes()
        {
            var project = Program.Projects.Find(CurrentWorkspaceId);
            if (project == null) return;
            layout = new PaneLayout();
            closedRoots.Clear();
            maximized = null;
            RebuildPanes(project);
            SavePaneLayout(true);
        }

        private readonly List<Thumb> handles = new List<Thumb>();

        private static double[] Sizes(List<double> ratios, int count, double total, double minimum)
        {
            if (ratios.Count != count || ratios.Any(x => !(x > 0 && x <= 1)))
                return Enumerable.Repeat(total / count, count).ToArray();
            double sum = ratios.Sum();
            var values = ratios.Select(x => total * x / sum).ToArray();
            if (values.Min() < minimum) return Enumerable.Repeat(total / count, count).ToArray();
            return values;
        }

        private void PositionHandle(int number, bool horizontal, int index, double[] sizes,
            double x, double y, double width, double height)
        {
            Thumb thumb;
            if (number == handles.Count)
            {
                thumb = new Thumb { Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                    Opacity = 0, ToolTip = "拖动调整大小" };
                thumb.MouseEnter += delegate { thumb.Opacity = 0.65; };
                thumb.MouseLeave += delegate { if (!thumb.IsDragging) thumb.Opacity = 0; };
                thumb.SetResourceReference(Control.BackgroundProperty, "Accent");
                thumb.DragDelta += (s,e) => {
                    var parts = (double[])thumb.Tag;
                    int i = thumb.TabIndex;
                    bool row = thumb.Cursor == Cursors.SizeNS;
                    double minimum = row ? 130 : 195;
                    double change = Math.Max(minimum - parts[i], Math.Min(parts[i+1] - minimum,
                        row ? e.VerticalChange : e.HorizontalChange));
                    parts[i] += change;
                    parts[i+1] -= change;
                    double total = parts.Sum();
                    var ratios = parts.Select(v => v / total).ToList();
                    if (row) layout.Heights = ratios;
                    else layout.Widths = ratios;
                    ArrangePanes();
                };
                thumb.DragCompleted += delegate { thumb.Opacity = 0; SavePaneLayout(true); };
                handles.Add(thumb);
                canvas.Children.Add(thumb);
            }
            else thumb = handles[number];
            thumb.Visibility = Visibility.Visible;
            thumb.Tag = sizes;
            thumb.TabIndex = index;
            thumb.Focusable = false;
            thumb.Cursor = horizontal ? Cursors.SizeNS : Cursors.SizeWE;
            Canvas.SetLeft(thumb, x);
            Canvas.SetTop(thumb, y);
            thumb.Width = width;
            thumb.Height = height;
        }

        private void ArrangePanes()
        {
            double w = splitScroll.ActualWidth, h = splitScroll.ActualHeight;
            int n = panes.Count;
            if (w < 1 || h < 1 || n == 0) return;
            int columns = Math.Min(n, Math.Max(1, Math.Min((int)(w / 305),
                (int)Math.Ceiling(Math.Sqrt(n * w / (1.85 * h))))));
            if (n == 4 && w >= 610 && w < 3.5 * h) columns = 2;
            int rows = (n + columns - 1) / columns;
            canvas.Height = maximized == null ? Math.Max(h, 188 * rows) : h;
            if (canvas.Height > h) w -= SystemParameters.VerticalScrollBarWidth;
            var widths = Sizes(layout.Widths, columns, w, 195);
            var heights = Sizes(layout.Heights, rows, canvas.Height, 130);
            double y = 0;
            int used = 0;
            for (int row = 0; row < rows; row++)
            {
                double x = 0;
                int count = Math.Min(columns, n - row * columns);
                for (int col = 0; col < count; col++)
                {
                    var pane = panes[row * columns + col];
                    var frame = pane.Frame;
                    double width = col == count - 1 ? w - x : widths[col];
                    bool full = maximized == pane;
                    pane.Zoom.Content = full ? "❐" : "□";
                    pane.Zoom.ToolTip = full ? "还原窗口" : "放大窗口";
                    frame.Visibility = maximized == null || full ? Visibility.Visible : Visibility.Collapsed;
                    frame.Width = Math.Max(1, (full ? w : width) - 6);
                    frame.Height = Math.Max(1, (full ? h : heights[row]) - 6);
                    Canvas.SetLeft(frame, full ? 3 : x + 3);
                    Canvas.SetTop(frame, full ? 3 : y + 3);
                    x += width;
                }
                y += heights[row];
                if (maximized == null && row < rows - 1)
                    PositionHandle(used++, true, row, heights, 0, y - 3, w, 6);
            }
            double edge = 0;
            for (int i = 0; maximized == null && i < columns - 1; i++)
            {
                edge += widths[i];
                double length = canvas.Height - (n - (rows - 1) * columns <= i + 1 ? heights.Last() : 0);
                PositionHandle(used++, false, i, widths, edge - 3, 0, 6, length);
            }
            for (int i = used; i < handles.Count; i++) handles[i].Visibility = Visibility.Collapsed;
        }

        private void TogglePane(FolderPane pane)
        {
            ActivatePane(pane);
            maximized = maximized == pane ? null : pane;
            ArrangePanes();
            pane.Frame.BringIntoView();
        }

        private void SwapPanes(FolderPane first, FolderPane second)
        {
            var project = Program.Projects.Find(CurrentWorkspaceId);
            if (project == null || first == second || !panes.Contains(first) || !panes.Contains(second)) return;
            var order = OrderedRoots(project).ToList();
            int a = order.IndexOf(first.Root), b = order.IndexOf(second.Root);
            if (a < 0 || b < 0) return;
            order[a] = second.Root;
            order[b] = first.Root;
            layout.Order = order;
            RebuildPanes(project);
            SavePaneLayout(true);
        }

        private void WirePaneGestures(FolderPane p, DockPanel bar)
        {
            bar.Background = Brushes.Transparent;
            bar.Cursor = Cursors.SizeAll;
            bar.ToolTip = "拖动交换位置 · 双击放大或还原";
            Point? titleStart = null, fileStart = null;
            bar.PreviewMouseLeftButtonDown += (s,e) => {
                titleStart = null;
                if (Ancestor<Button>(e.OriginalSource as DependencyObject) != null) return;
                if (e.ClickCount == 2) { titleStart = null; TogglePane(p); e.Handled = true; }
                else titleStart = e.GetPosition(bar);
            };
            bar.PreviewMouseLeftButtonUp += delegate { titleStart = null; };
            bar.MouseMove += (s,e) => {
                if (maximized != null || !ShouldDrag(titleStart, bar, e)) return;
                titleStart = null;
                Do(() => DragDrop.DoDragDrop(bar, new DataObject("ProjectTabs.Pane", p), DragDropEffects.Move));
            };
            p.List.PreviewMouseLeftButtonDown += (s,e) => {
                titleStart = null;
                fileStart = Ancestor<ListViewItem>(e.OriginalSource as DependencyObject) == null
                    ? (Point?)null : e.GetPosition(p.List);
            };
            p.List.PreviewMouseLeftButtonUp += delegate { fileStart = null; };
            p.List.PreviewMouseMove += (s,e) => {
                if (!ShouldDrag(fileStart, p.List, e)) return;
                fileStart = null;
                var paths = p.List.SelectedItems.Cast<FileRow>().Select(item => item.Path).ToArray();
                if (paths.Length == 0) return;
                var data = new DataObject("ProjectTabs.Files", paths);
                data.SetData("ProjectTabs.Source", p);
                Do(() => DragDrop.DoDragDrop(p.List, data, DragDropEffects.Copy | DragDropEffects.Move));
            };
            p.Frame.AllowDrop = true;
            p.Frame.PreviewDragOver += (s,e) => {
                e.Handled = true;
                e.Effects = PaneEffect(p, e);
                if (e.Effects != DragDropEffects.None)
                {
                    p.Frame.SetResourceReference(Border.BorderBrushProperty, "Accent");
                    status.Text = e.Data.GetDataPresent("ProjectTabs.Pane") ? "松开交换窗口位置" :
                        (e.Effects == DragDropEffects.Move ? "移动到 " : "复制到 ") + p.Tab.Path + "  ·  Shift 移动";
                }
            };
            p.Frame.DragLeave += delegate { RestorePaneBorder(p); };
            p.Frame.PreviewDrop += (s,e) => {
                e.Handled = true;
                e.Effects = PaneEffect(p, e);
                RestorePaneBorder(p);
                if (e.Effects == DragDropEffects.None) return;
                var source = e.Data.GetData("ProjectTabs.Pane") as FolderPane;
                if (source != null) Do(() => SwapPanes(source, p));
                else Do(() => TransferBetweenPanes((string[])e.Data.GetData("ProjectTabs.Files"),
                    (FolderPane)e.Data.GetData("ProjectTabs.Source"), p, e.Effects == DragDropEffects.Move));
            };
        }

        private void RestorePaneBorder(FolderPane pane)
        {
            pane.Frame.SetResourceReference(Border.BorderBrushProperty, activePane == pane ? "Accent" : "Line");
            if (listing != null) ShowCount();
        }

        private static bool ShouldDrag(Point? start, UIElement element, MouseEventArgs e)
        {
            if (!start.HasValue || e.LeftButton != MouseButtonState.Pressed) return false;
            var delta = e.GetPosition(element) - start.Value;
            return Math.Abs(delta.X) >= SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(delta.Y) >= SystemParameters.MinimumVerticalDragDistance;
        }

        private DragDropEffects PaneEffect(FolderPane target, DragEventArgs e)
        {
            var pane = e.Data.GetData("ProjectTabs.Pane") as FolderPane;
            if (pane != null) return pane != target && panes.Contains(pane) ? DragDropEffects.Move : DragDropEffects.None;
            var source = e.Data.GetData("ProjectTabs.Source") as FolderPane;
            if (source == null || source == target || !panes.Contains(source) || target.Data == null ||
                !e.Data.GetDataPresent("ProjectTabs.Files") ||
                String.Equals(source.Tab.Path, target.Tab.Path, StringComparison.OrdinalIgnoreCase)) return DragDropEffects.None;
            return (e.KeyStates & DragDropKeyStates.ShiftKey) != 0 ? DragDropEffects.Move : DragDropEffects.Copy;
        }

        private void TransferBetweenPanes(string[] paths, FolderPane source, FolderPane target, bool move)
        {
            var destination = target.Tab.Path;
            var targets = paths.Select(path => Files.TransferTarget(path, destination)).ToArray();
            try
            {
                for (int i = 0; i < paths.Length; i++) Files.TransferToTarget(paths[i], targets[i], move);
            }
            finally
            {
                foreach (var pane in panes.Where(p => p.Request == null &&
                    (p.Tab.Path == destination || (move && p.Tab.Path == source.Tab.Path))))
                    LoadPane(pane, pane.Tab.Path, false, null);
            }
        }
        internal void TestPaneActions(string[] roots)
        {
            var first = panes[0];
            var second = panes[1];
            var divider = handles.First(t => t.Cursor == Cursors.SizeWE);
            double before = first.Frame.Width;
            divider.RaiseEvent(new DragDeltaEventArgs(28, 0) { RoutedEvent = Thumb.DragDeltaEvent });
            divider.RaiseEvent(new DragCompletedEventArgs(28, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
            if (Math.Abs(first.Frame.Width - before - 28) > 1) throw new InvalidOperationException("Divider");
            first.Zoom.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            if (second.Frame.Visibility != Visibility.Collapsed || first.Frame.Width <= before)
                throw new InvalidOperationException("Maximize");
            first.Zoom.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            SwapPanes(first, second);
            if (panes[0] != second || first.Frame.Visibility != Visibility.Visible) throw new InvalidOperationException("Swap");
            var file = System.IO.Path.Combine(roots[0], "地块.txt");
            var copy = System.IO.Path.Combine(roots[1], "地块.txt");
            var moved = System.IO.Path.Combine(roots[2], "地块.txt");
            TransferBetweenPanes(new[] {file}, first, second, false);
            bool rejected = false;
            try { TransferBetweenPanes(new[] {file}, first, second, false); }
            catch (System.IO.IOException) { rejected = true; }
            if (!rejected || !System.IO.File.Exists(copy)) throw new InvalidOperationException("Copy");
            TransferBetweenPanes(new[] {copy}, second, panes[2], true);
            if (System.IO.File.Exists(copy) || !System.IO.File.Exists(moved) || !System.IO.File.Exists(file))
                throw new InvalidOperationException("Move");
            System.IO.File.Delete(moved);
            ClosePane(panes.Last());
        }
        private FolderPane CreatePane(string root)
        {
            var p = new FolderPane { Root = root, Tab = new FolderTab(root) };
            var body = new DockPanel();
            var bar = new DockPanel();
            var upButton = new Button { Content = "↑", ToolTip = "返回上级", Padding = new Thickness(8,0,8,0) };
            var home = new Button { Content = "⌂", ToolTip = "回到关联文件夹 " + root, Padding = upButton.Padding };
            var close = new Button { Content = "×", FontSize = 16, Padding = upButton.Padding,
                ToolTip = "关闭此窗口，保留项目关联" };
            System.Windows.Automation.AutomationProperties.SetName(close, "关闭窗口 " + root);
            close.Click += delegate { Do(() => ClosePane(p)); };
            p.Zoom.Click += delegate { TogglePane(p); };
            foreach (var button in new[] { close, p.Zoom, home, upButton })
            {
                button.Cursor = Cursors.Arrow;
                DockPanel.SetDock(button, Dock.Right);
                bar.Children.Add(button);
            }
            bar.Children.Add(p.Title);
            DockPanel.SetDock(bar, Dock.Top);
            body.Children.Add(bar);
            var content = new Grid();
            content.Children.Add(p.List);
            p.Message.IsHitTestVisible = false;
            content.Children.Add(p.Message);
            body.Children.Add(content);
            p.Frame.Child = body;
            p.Frame.SetResourceReference(Border.BackgroundProperty, "Surface");
            p.Frame.SetResourceReference(Border.BorderBrushProperty, "Line");
            p.List.SetResourceReference(Control.BackgroundProperty, "Surface");
            p.List.SetResourceReference(Control.ForegroundProperty, "Ink");
            p.Title.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            var grid = new GridView();
            foreach (var c in ((GridView)singleFiles.View).Columns)
                grid.Columns.Add(new GridViewColumn { Header = ((string)c.Header).TrimEnd(' ', '▲', '▼'),
                    Width = c.Width, CellTemplate = c.CellTemplate, DisplayMemberBinding = c.DisplayMemberBinding });
            p.List.View = grid;
            p.List.SizeChanged += delegate { grid.Columns[0].Width = Math.Max(170, Math.Min(410, p.List.ActualWidth - 30)); };
            p.Frame.PreviewMouseDown += delegate { ActivatePane(p); };
            p.Frame.PreviewGotKeyboardFocus += delegate { ActivatePane(p); };
            upButton.Click += delegate { ActivatePane(p); Do(Up); };
            home.Click += delegate { ActivatePane(p); Navigate(root); };
            p.List.AddHandler(GridViewColumnHeader.ClickEvent, new RoutedEventHandler(OnFileColumnClick));
            SetupFileMenu(p.List);
            WirePaneGestures(p, bar);
            LoadPane(p, root, false, null);
            return p;
        }

        private void ClosePane(FolderPane pane)
        {
            int index = panes.IndexOf(pane);
            if (index < 0) return;
            if (panes.Count == 1) { closedRoots.Clear(); Select(singleTab); return; }
            maximized = null;
            closedRoots.Add(pane.Root);
            pane.Cancel();
            panes.RemoveAt(index);
            canvas.Children.Remove(pane.Frame);
            SavePaneLayout(true);
            ArrangePanes();
            if (pane == activePane)
            {
                ActivatePane(panes[Math.Min(index, panes.Count - 1)]);
                activePane.Frame.BringIntoView();
            }
        }

        private void OpenMember(string path)
        {
            if (maximized != null) { maximized = null; ArrangePanes(); }
            if (closedRoots.Remove(path))
            {
                SyncPanes(Program.Projects.Find(CurrentWorkspaceId));
                SavePaneLayout(true);
                var restored = panes.FirstOrDefault(p => String.Equals(p.Root, path, StringComparison.OrdinalIgnoreCase));
                if (restored != null)
                {
                    ActivatePane(restored);
                    restored.Frame.BringIntoView();
                    restored.List.Focus();
                }
                return;
            }
            var pane = panes.FirstOrDefault(p => String.Equals(p.Root, path, StringComparison.OrdinalIgnoreCase));
            if (pane == null) { OpenExternalFolder(path); return; }
            ActivatePane(pane);
            pane.Frame.BringIntoView();
            pane.List.Focus();
            Navigate(path);
        }

        private void SetColumns()
        {
            sortColumns = ((GridView)files.View).Columns.Select((column, index) => new { column, index })
                .ToDictionary(item => item.column, item => (FileSortColumn)item.index);
        }

        private void ActivatePane(FolderPane pane)
        {
            if (activePane == pane) return;
            if (activePane != null) activePane.Frame.SetResourceReference(Border.BorderBrushProperty, "Line");
            activePane = pane;
            pane.Frame.SetResourceReference(Border.BorderBrushProperty, "Accent");
            SetColumns();
            CloseAddressEditor();
            search.Text = current.SearchText;
            HighlightFolders();
            UpdatePaneBar(pane);
        }

        private void UpdatePaneBar(FolderPane p)
        {
            if (p != activePane) return;
            listing = p.Data;
            RenderAddress(current.Path);
            UpdateSortHeaders();
            UpdateButtons();
            if (listing == null) status.Text = p.Message.Text;
            else ShowCount();
        }

        private void LoadPane(FolderPane p, string path, bool record, int? historyIndex)
        {
            p.Cancel();
            var request = p.Request = new CancellationTokenSource();
            p.Data = null;
            p.List.ItemsSource = null;
            p.Title.Text = FolderName(p.Root);
            p.Title.ToolTip = path + "\n拖动换位 · 双击放大或还原";
            p.Message.Visibility = Visibility.Visible;
            p.Message.Text = "正在读取目录…";
            UpdatePaneBar(p);
            var token = request.Token;
            Task.Run(() => Files.ReadFolder(path, token), token).ContinueWith(work =>
            {
                var error = work.IsFaulted ? work.Exception.GetBaseException() : null;
                View.Dispatcher.BeginInvoke(new Action(() =>
                {
                    request.Dispose();
                    if (closed || token.IsCancellationRequested || p.Request != request) return;
                    p.Request = null;
                    if (error != null)
                    {
                        p.Message.Text = "无法读取目录 · " + error.Message;
                    }
                    else
                    {
                        if (record) p.Tab.SetHistory(path);
                        if (historyIndex.HasValue) p.Tab.HistoryIndex = historyIndex.Value;
                        p.Tab.Path = path;
                        p.Data = work.Result;
                        p.List.ItemsSource = new ListCollectionView(p.Data.Items) {
                            CustomSort = new FileRowComparer(p.Tab.SortColumn, p.Tab.SortDescending) };
                        p.Message.Text = "此目录为空";
                        if (p.Data.Items.Count > 0) p.Message.Visibility = Visibility.Collapsed;
                    }
                    p.Title.Text = FolderName(p.Root) + (p.Tab.Path == p.Root ? "" : "  ›  " + FolderName(p.Tab.Path));
                    p.Title.ToolTip = p.Tab.Path + "\n拖动换位 · 双击放大或还原";
                    UpdatePaneBar(p);
                    if (p == activePane) HighlightFolders();
                }));
            });
        }
    }
}
