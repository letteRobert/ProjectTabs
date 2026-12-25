using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace ProjectTabs
{
    internal enum SearchCategory { All, Applications, Documents, Folders, Images, Media, Archives, Drawings }

    public sealed class SearchEntry
    {
        private static readonly Dictionary<string, SearchCategory> Categories = CreateCategories();
        public string Name { get; private set; }
        public string FullPath { get { return Join(Parent, Name); } }
        public bool IsFolder { get; private set; }
        internal SearchCategory Category { get; private set; }
        public string Parent { get; private set; }
        internal static string Join(string parent, string name)
        {
            return parent.EndsWith("\\", StringComparison.Ordinal) ? parent + name : parent + "\\" + name;
        }
        private static string Extension(string name)
        {
            int dot = name.LastIndexOf('.');
            return dot < 0 || dot == name.Length - 1 ? string.Empty : name.Substring(dot);
        }
        public string Kind
        {
            get
            {
                if (IsFolder) return "文件夹";
                var extension = Extension(Name);
                return string.IsNullOrEmpty(extension) ? "文件" : extension.Substring(1).ToUpperInvariant();
            }
        }

        internal SearchEntry(string name, string parent, bool folder)
        {
            Name = name;
            Parent = parent;
            IsFolder = folder;
            SearchCategory category;
            Category = folder ? SearchCategory.Folders :
                Categories.TryGetValue(Extension(Name), out category) ? category : SearchCategory.All;
        }

        private static Dictionary<string, SearchCategory> CreateCategories()
        {
            var categories = new Dictionary<string, SearchCategory>(StringComparer.OrdinalIgnoreCase);
            AddExtensions(categories, SearchCategory.Applications, ".exe .msi .msp .msix .msixbundle .appx .appxbundle .appinstaller .com .bat .cmd");
            AddExtensions(categories, SearchCategory.Documents, ".doc .docx .docm .dotx .wps .xls .xlsx .xlsm .xlsb .et .csv .tsv .ppt .pptx .pptm .dps .pdf .txt .rtf .md .odt .ods .odp .ofd .html .htm");
            AddExtensions(categories, SearchCategory.Images, ".jpg .jpeg .png .bmp .gif .webp .tif .tiff .heic .heif .avif .svg .ico .dng .cr2 .cr3 .nef .arw .psd");
            AddExtensions(categories, SearchCategory.Media, ".mp3 .wav .flac .aac .m4a .ogg .opus .wma .mp4 .mov .mkv .avi .wmv .webm .m4v .mpeg .mpg .flv .m2ts");
            AddExtensions(categories, SearchCategory.Archives, ".zip .zipx .7z .rar .tar .gz .tgz .bz2 .tbz2 .xz .txz .cab .zst");
            AddExtensions(categories, SearchCategory.Drawings, ".dwg .dxf .dwt .dgn .shp .gpkg .geojson .kml .kmz .aprx .mxd .qgz .qgs .gdbtable .sde .lyr .lyrx .gpx");
            return categories;
        }

        private static void AddExtensions(Dictionary<string, SearchCategory> categories, SearchCategory category, string extensions)
        {
            foreach (var extension in extensions.Split(' ')) categories.Add(extension, category);
        }
    }

    internal sealed class SearchMatches
    {
        internal readonly List<SearchEntry> Rows;
        internal readonly int Total;

        internal SearchMatches(List<SearchEntry> rows, int total)
        {
            Rows = rows;
            Total = total;
        }
    }

    internal sealed class SearchIndex
    {
        private const int EntryLimit = 500000;
        private const int ResultLimit = 1000;
        private readonly List<SearchEntry> entries;
        internal IEnumerable<SearchEntry> Entries { get { return entries; } }
        internal int Count { get { return entries.Count; } }
        internal int Skipped { get; private set; }
        internal bool Truncated { get; private set; }
        internal bool FailedDrive { get; private set; }
        internal DateTime? SavedAtUtc { get; set; }
        internal bool LoadedFromDisk { get; set; }
        internal string CacheIssue { get; set; }

        internal SearchIndex(List<SearchEntry> entries, int skipped)
        {
            this.entries = entries;
            Skipped = skipped;
        }

        internal static SearchIndex Build(IEnumerable<string> roots, CancellationToken stop, bool fullDisk,
            IProgress<string> progress = null)
        {
            var index = new SearchIndex(new List<SearchEntry>(), 0);
            
            var folders = new Queue<string>();
            var rootPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in roots)
            {
                var normalized = Path.GetFullPath(root);
                if (normalized.Length > Path.GetPathRoot(normalized).Length)
                    normalized = normalized.TrimEnd(Path.DirectorySeparatorChar);
                if (rootPaths.Add(normalized)) folders.Enqueue(normalized);
            }
            var report = Stopwatch.StartNew();

            while (folders.Count > 0)
            {
                stop.ThrowIfCancellationRequested();
                var folder = folders.Dequeue();
                try
                {
                    foreach (var entry in Enumerate(folder))
                    {
                        stop.ThrowIfCancellationRequested();
                        if (!fullDisk && index.entries.Count >= EntryLimit)
                        {
                            index.Truncated = true;
                            return index;
                        }


                        bool child = (entry.Attributes & FileAttributes.Directory) != 0;
                        index.entries.Add(new SearchEntry(entry.Name, folder, child));
                        if (child && (entry.Attributes & FileAttributes.ReparsePoint) == 0)
                        {
                            var childPath = SearchEntry.Join(folder, entry.Name);
                            if (!rootPaths.Contains(childPath)) folders.Enqueue(childPath);
                        }
                        if (progress != null && (index.Count & 1023) == 0 && report.ElapsedMilliseconds >= 350)
                        {
                            progress.Report(string.Format("正在建立索引 · 已扫描 {0:N0} 项 · {1}", index.Count, folder));
                            report.Restart();
                        }
                    }
                }
                catch (Win32Exception error)
                {
                    index.Skipped++;
                    if (rootPaths.Contains(folder))
                    {
                        index.FailedDrive = true;
                        index.CacheIssue = folder + "（" + error.NativeErrorCode + "）" + error.Message;
                    }
                }
            }
            return index;
        }

        private static IEnumerable<FindData> Enumerate(string folder)
        {
            var pattern = SearchEntry.Join(folder, "*");
            if (!pattern.StartsWith(@"\\?\", StringComparison.Ordinal))
                pattern = pattern.StartsWith(@"\\", StringComparison.Ordinal)
                    ? @"\\?\UNC\" + pattern.Substring(2) : @"\\?\" + pattern;
            FindData entry;
            var handle = FindFirstFileExW(pattern, 1, out entry, 0, IntPtr.Zero, 2);
            if (handle == InvalidFindHandle && Marshal.GetLastWin32Error() == 87)
                handle = FindFirstFileExW(pattern, 1, out entry, 0, IntPtr.Zero, 0);
            if (handle == InvalidFindHandle)
            {
                int error = Marshal.GetLastWin32Error();
                if (error == 2) yield break; // ERROR_FILE_NOT_FOUND for an empty wildcard result.
                throw new Win32Exception(error);
            }

            try
            {
                do
                {
                    if (entry.Name != "." && entry.Name != "..") yield return entry;
                } while (FindNextFileW(handle, out entry));

                int error = Marshal.GetLastWin32Error();
                if (error != 18) throw new Win32Exception(error); // ERROR_NO_MORE_FILES
            }
            finally { FindClose(handle); }
        }

        private static readonly IntPtr InvalidFindHandle = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct FindData
        {
            public FileAttributes Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Modified;
            public uint SizeHigh, SizeLow, Reserved0, Reserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string AlternateName;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr FindFirstFileExW(string pattern, int infoLevel, out FindData data,
            int operation, IntPtr filter, int flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool FindNextFileW(IntPtr handle, out FindData data);
        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern bool FindClose(IntPtr handle);

        private static Func<string, bool> NameMatcher(string pattern)
        {
            if (pattern == "*" || pattern == "*.*") return name => true;
            if (pattern.IndexOf('*') < 0 && pattern.IndexOf('?') < 0)
                return name => name.IndexOf(pattern, StringComparison.OrdinalIgnoreCase) >= 0;
            if (pattern[0] == '*' && pattern.IndexOf('*', 1) < 0 && pattern.IndexOf('?') < 0)
            {
                var suffix = pattern.Substring(1);
                return name => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
            }
            return name => MatchWildcard(name, pattern);
        }

        private static int NextCharacter(string text, int index)
        {
            return index + (char.IsSurrogatePair(text, index) ? 2 : 1);
        }

        private static bool MatchWildcard(string name, string pattern)
        {
            int n = 0, p = 0, afterStar = -1, starEnd = 0;
            while (n < name.Length)
            {
                if (p < pattern.Length && pattern[p] == '*')
                {
                    afterStar = ++p;
                    starEnd = n;
                    continue;
                }
                int next = NextCharacter(name, n);
                if (p < pattern.Length && pattern[p] == '?')
                {
                    n = next;
                    p++;
                    continue;
                }
                int width = next - n;
                if (p + width <= pattern.Length &&
                    string.Compare(name, n, pattern, p, width, StringComparison.OrdinalIgnoreCase) == 0)
                {
                    n = next;
                    p += width;
                    continue;
                }
                if (afterStar < 0 || starEnd == name.Length) return false;
                starEnd = NextCharacter(name, starEnd);
                n = starEnd;
                p = afterStar;
            }
            while (p < pattern.Length && pattern[p] == '*') p++;
            return p == pattern.Length;
        }

        internal SearchMatches Match(string query, SearchCategory category, CancellationToken stop)
        {
            var terms = query.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            Array.Sort(terms, (left, right) => right.Length.CompareTo(left.Length));
            var matchers = terms.Select(NameMatcher).ToArray();
            var exact = new List<SearchEntry>();
            var prefixes = new List<SearchEntry>();
            var others = new List<SearchEntry>();
            int total = 0;
            if (terms.Length == 0 && category == SearchCategory.All) return new SearchMatches(exact, total);
            foreach (var entry in entries)
            {
                stop.ThrowIfCancellationRequested();
                if (category != SearchCategory.All && category != entry.Category) continue;
                var name = entry.Name;
                int term = 0;
                while (term < terms.Length && matchers[term](name)) term++;
                if (term != terms.Length) continue;

                total++;
                var matches = name.Equals(query, StringComparison.OrdinalIgnoreCase) ? exact :
                    name.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? prefixes : others;
                if (matches.Count < ResultLimit) matches.Add(entry);
            }
            return new SearchMatches(exact.Concat(prefixes).Concat(others).Take(ResultLimit).ToList(), total);
        }
    }

    internal sealed class FileSearchWindow
    {
        private const int FullDiskScope = 3;
        private string current;
        private readonly string[] tabs, projectRoots;
        private readonly Action<string> openFolder;
        private readonly ComboBox scope;
        private readonly TextBox query, location;
        private readonly ListBox categories;
        private readonly ListView results;
        private readonly TextBlock empty, status;
        private readonly Button stopButton, revealButton, openFolderButton;
        private SearchIndex index;
        private CancellationTokenSource building, matching;
        private bool closed;
        private bool settingSearch;

        internal Window View { get; private set; }

        internal FileSearchWindow(Window owner, string current, string[] tabs, string[] projectRoots, Action<string> openFolder, Action<string[], bool> clipboard, Action<string[]> delete)
        {
            this.current = current;
            this.tabs = tabs;
            this.projectRoots = projectRoots;
            this.openFolder = openFolder;

            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ProjectTabs.FileSearchWindow.xaml"))
                View = (Window)XamlReader.Load(stream);
            WindowsAppearance.Attach(View);
            View.Owner = owner;
            scope = Find<ComboBox>("Scope");
            query = Find<TextBox>("Query");
            location = Find<TextBox>("Location");
            categories = Find<ListBox>("Categories");
            results = Find<ListView>("Results");
            empty = Find<TextBlock>("EmptyResults");
            status = Find<TextBlock>("SearchStatus");
            stopButton = Find<Button>("CancelSearch");
            revealButton = Find<Button>("RevealResult");
            openFolderButton = Find<Button>("OpenResultFolder");

            Find<Button>("RunSearch").Click += async (s, e) => await Run(false);
            Find<Button>("RebuildIndex").Click += async (s, e) => await Run(true);
            stopButton.Click += (s, e) => Reset("已停止扫描。");
            revealButton.Click += (s, e) => UseSelection(row => MainWindow.LaunchExplorer("/select,\"" + row.FullPath + "\""));
            openFolderButton.Click += (s, e) => UseSelection(row => openFolder(row.IsFolder ? row.FullPath : row.Parent));
            scope.SelectionChanged += (s, e) => ChangeScope();
            query.TextChanged += async (s, e) =>
            {
                if (!settingSearch && index != null) await ShowMatches(true);
            };
            categories.SelectionChanged += async (s, e) =>
            {
                if (!settingSearch) await Run(false);
            };
            var menu = WindowsAppearance.CreateContextMenu();
            Action<string, Action<SearchEntry>> command = (label, action) => {
                var item = new MenuItem { Header = label };
                item.Click += (sender, args) => UseSelection(action);
                menu.Items.Add(item);
            };
            command("打开所在位置", row => MainWindow.LaunchExplorer("/select,\"" + row.FullPath + "\""));
            command("复制", row => clipboard(new[] { row.FullPath }, false));
            command("剪切", row => clipboard(new[] { row.FullPath }, true));
            command("删除", row => {
                delete(new[] { row.FullPath });
                if (!File.Exists(row.FullPath) && !Directory.Exists(row.FullPath)) results.ItemsSource = results.Items.Cast<SearchEntry>().Where(item => item != row).ToList();
            });
            command("属性", row => ShellFileCommands.Properties(row.FullPath));
            results.ContextMenu = menu;
            results.PreviewMouseRightButtonDown += (sender, args) => {
                var hit = ItemsControl.ContainerFromElement(results, args.OriginalSource as DependencyObject) as ListViewItem;
                if (hit != null) hit.IsSelected = true;
                else results.SelectedIndex = -1;
            };
            results.ContextMenuOpening += (sender, args) => args.Handled = results.SelectedItem == null;
            results.SelectionChanged += (s, e) =>
                revealButton.IsEnabled = openFolderButton.IsEnabled = results.SelectedItem != null;
            results.MouseDoubleClick += (s, e) =>
            {
                var hit = e.OriginalSource as DependencyObject;
                while (hit is Visual && !(hit is ListViewItem)) hit = VisualTreeHelper.GetParent(hit);
                if (hit is ListViewItem) OpenSelected();
            };
            results.KeyDown += (s, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                OpenSelected();
            };
            View.PreviewKeyDown += async (s, e) =>
            {
                if (e.Key == Key.F5 || e.Key == Key.Enter && query.IsKeyboardFocused)
                {
                    e.Handled = true;
                    await Run(e.Key == Key.F5);
                }
                else if (e.Key == Key.Escape && building != null)
                {
                    e.Handled = true;
                    Reset("已停止扫描。");
                }
            };
            View.Loaded += (s, e) => query.Focus();
            View.Closed += (s, e) =>
            {
                closed = true;
                if (building != null) building.Cancel();
                if (matching != null) matching.Cancel();
            };
            scope.SelectedIndex = 0;
        }

        internal async void SearchFolder(string path, string text)
        {
            var changed = !string.Equals(current, path, StringComparison.OrdinalIgnoreCase);
            current = path;
            if (scope.SelectedIndex != 0) scope.SelectedIndex = 0;
            else if (changed) ChangeScope();
            settingSearch = true;
            try
            {
                categories.SelectedIndex = 0;
                query.Text = text;
            }
            finally { settingSearch = false; }
            query.Focus();
            query.SelectAll();
            if (text.Length != 0 || index != null) await Run(false);
        }

        private T Find<T>(string name) where T : class { return (T)View.FindName(name); }

        private SearchCategory SelectedCategory
        {
            get
            {
                var item = categories.SelectedItem as ListBoxItem;
                SearchCategory category;
                return item != null && Enum.TryParse(item.Tag as string, out category) ? category : SearchCategory.All;
            }
        }

        private string[] ScopePaths()
        {
            switch (scope.SelectedIndex)
            {
                case 1: return tabs.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                case 2: return projectRoots.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                case FullDiskScope:
                    return DriveInfo.GetDrives()
                        .Where(drive => (drive.DriveType == DriveType.Fixed || drive.DriveType == DriveType.Removable) && drive.IsReady)
                        .Select(drive => drive.Name)
                        .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                default: return new[] { current };
            }
        }

        private void ChangeScope()
        {
            Reset("输入关键词搜索，或点击分类浏览。");
            ResolveScopePaths();
        }

        private string[] ResolveScopePaths()
        {
            string[] paths;
            try { paths = ScopePaths(); }
            catch (IOException error) { Describe("无法获取搜索范围。", error.Message); return null; }
            catch (UnauthorizedAccessException error) { Describe("无法获取搜索范围。", error.Message); return null; }
            location.Text = string.Join("  ·  ", paths);
            location.ToolTip = location.Text;
            if (paths.Length > 0) return paths;
            Describe("此范围没有目录可供搜索。", string.Empty);
            return null;
        }

        private void Reset(string message)
        {
            if (building != null) building.Cancel();
            if (matching != null) matching.Cancel();
            building = null;
            matching = null;
            index = null;
            stopButton.IsEnabled = false;
            results.ItemsSource = null;
            Describe(message, string.Empty);
        }

        private void Describe(string message, string details)
        {
            empty.Text = message;
            empty.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            status.Text = details;
            status.ToolTip = details;
        }

        private async Task Run(bool rebuild)
        {
            if (!rebuild && building != null) return;
            if (!rebuild && index != null)
            {
                await ShowMatches(false);
                return;
            }
            if (!rebuild && SelectedCategory == SearchCategory.All && string.IsNullOrWhiteSpace(query.Text))
            {
                Describe("请输入文件名或关键词。", string.Empty);
                query.Focus();
                return;
            }

            var paths = ResolveScopePaths();
            if (paths == null) return;
            var fullDisk = scope.SelectedIndex == FullDiskScope;

            Reset(fullDisk && !rebuild ? "正在读取本地索引…" : "正在扫描文件和子文件夹…");
            var request = new CancellationTokenSource();
            var token = request.Token;
            building = request;
            stopButton.IsEnabled = true;
            var progress = new Progress<string>(message =>
            {
                if (!closed && building == request) Describe(message, string.Empty);
            });
            try
            {
                var snapshot = await Task.Run(() => fullDisk
                    ? SearchIndexCache.OpenOrBuild(paths, rebuild, progress, token)
                    : SearchIndex.Build(paths, token, false, progress), token);
                if (closed || building != request) return;
                index = snapshot;
                building = null;
                stopButton.IsEnabled = false;
                await ShowMatches(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (!closed && building == request) Describe("无法建立索引。", error.GetBaseException().Message);
            }
            finally
            {
                if (building == request)
                {
                    building = null;
                    stopButton.IsEnabled = false;
                }
                request.Dispose();
            }
        }

        private async Task ShowMatches(bool debounce)
        {
            var snapshot = index;
            var text = query.Text.Trim();
            var category = SelectedCategory;
            if (matching != null) matching.Cancel();
            var request = new CancellationTokenSource();
            var token = request.Token;
            matching = request;
            try
            {
                results.ItemsSource = null;
                var details = string.Format("已索引 {0:N0} 项", snapshot.Count);
                if (snapshot.SavedAtUtc.HasValue)
                {
                    var action = snapshot.LoadedFromDisk ? "本地索引" : "已保存索引";
                    details += string.Format("  ·  {0} {1:yyyy-MM-dd HH:mm}（F5 更新）", action, snapshot.SavedAtUtc.Value.ToLocalTime());
                }
                else if (scope.SelectedIndex == FullDiskScope) details += "  ·  此次索引未保存：" + (snapshot.CacheIssue ?? "磁盘不可读或磁盘标识已变化");
                if (snapshot.Skipped != 0) details += string.Format("  ·  {0:N0} 处无法读取", snapshot.Skipped);
                if (snapshot.Truncated) details += "  ·  已达索引上限，请缩小范围";
                if (text.Length == 0 && category == SearchCategory.All)
                {
                    Describe("请输入文件名或关键词。", details);
                    return;
                }
                Describe("正在匹配…", details);
                if (debounce) await Task.Delay(140, token);
                var found = await Task.Run(() => snapshot.Match(text, category, token), token);
                if (closed || matching != request) return;
                results.ItemsSource = found.Rows;
                var display = string.Format("找到 {0:N0} 项", found.Total);
                if (found.Rows.Count < found.Total) display += string.Format("（显示前 {0:N0} 项）", found.Rows.Count);
                var message = found.Total == 0 ? "当前范围和分类中没有匹配项。" : string.Empty;
                if (snapshot.Count == 0 && snapshot.Skipped != 0) message = "没有可读取的内容，请检查搜索位置和访问权限。";
                Describe(message, display + "  ·  " + details);
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (!closed && matching == request) Describe("搜索失败。", error.Message);
            }
            finally
            {
                if (matching == request) matching = null;
                request.Dispose();
            }
        }

        private void OpenSelected()
        {
            UseSelection(row =>
            {
                if (row.IsFolder) openFolder(row.FullPath);
                else Process.Start(new ProcessStartInfo(row.FullPath) { UseShellExecute = true });
            });
        }

        private void UseSelection(Action<SearchEntry> action)
        {
            var row = results.SelectedItem as SearchEntry;
            if (row == null) return;
            try
            {
                if (row.IsFolder ? !Directory.Exists(row.FullPath) : !File.Exists(row.FullPath))
                    throw new IOException("此项目已移动、删除或暂时无法访问，请刷新索引。");
                action(row);
            }
            catch (Exception error)
            {
                MessageBox.Show(View, error.Message, "无法打开搜索结果", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
