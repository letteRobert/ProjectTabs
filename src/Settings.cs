using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ProjectTabs
{
    public sealed class ManagerPreferences
    {
        public bool RestoreTabs { get; set; }
        public bool ShowBookmarks { get; set; }
        public bool ShowToolbar { get; set; }
        public bool BookmarkNewTab { get; set; }
        public bool DoubleClose { get; set; }
        public bool DoubleUp { get; set; }
        public string[] Shortcuts { get; set; }
        internal static readonly string[] Defaults = { "Ctrl+N", "Alt+F4", "Ctrl+T", "Ctrl+W", "Ctrl+Shift+Tab", "Ctrl+Tab" };
        internal static readonly string[] Captions = { "新建窗口", "关闭窗口", "新建标签", "关闭标签", "上一个标签", "下一个标签" };
        public ManagerPreferences()
        {
            RestoreTabs = ShowBookmarks = ShowToolbar = true;
            Shortcuts = (string[])Defaults.Clone();
        }
        internal void NormalizeKeys()
        {
            if (Shortcuts == null || Shortcuts.Length != Defaults.Length ||
                Shortcuts.Any(string.IsNullOrEmpty) || Shortcuts.Distinct().Count() != Defaults.Length)
                Shortcuts = (string[])Defaults.Clone();
        }
    }

    internal sealed partial class MainWindow
    {
        private ManagerPreferences preferences;
        private void ApplyLayout()
        {
            SetBar("BookmarkBar", preferences.ShowBookmarks, 37);
            SetBar("CommandBar", preferences.ShowToolbar, 45);
            Find<Button>("NewTabButton").ToolTip = "新建标签（" + preferences.Shortcuts[2] + "）";
        }
        private void SetBar(string name, bool visible, int height)
        {
            var bar = Find<Border>(name);
            ((Grid)bar.Parent).RowDefinitions[Grid.GetRow(bar)].Height = new GridLength(visible ? height : 0);
            bar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }
        private static string Chord(Key key, ModifierKeys mods)
        {
            if (mods == ModifierKeys.None || (mods & ModifierKeys.Windows) != 0 ||
                key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftAlt || key == Key.RightAlt ||
                key == Key.LeftShift || key == Key.RightShift || key == Key.System || key == Key.None) return null;
            return ((mods & ModifierKeys.Control) != 0 ? "Ctrl+" : "") +
                ((mods & ModifierKeys.Alt) != 0 ? "Alt+" : "") +
                ((mods & ModifierKeys.Shift) != 0 ? "Shift+" : "") + key;
        }
        private bool RunConfiguredKey(Key key, ModifierKeys mods)
        {
            if (current == null || !View.IsActive || !View.IsEnabled) return false;
            if (Chord(key, mods) == "Ctrl+Shift+S")
            {
                View.Dispatcher.BeginInvoke(new Action(() => { if (!closed) Do(SaveProject); }));
                return true;
            }
            int index = Array.IndexOf(preferences.Shortcuts, Chord(key, mods));
            if (index < 0) return false;
            View.Dispatcher.BeginInvoke(new Action(() => {
                if (closed) return;
                Do(() => {
                    switch (index)
                    {
                        case 0:
                            var child = new MainWindow(new SessionStore(new SessionData {
                                Paths = new System.Collections.Generic.List<string> { current.Path },
                                Bookmarks = bookmarks.ToList(), Preferences = preferences
                            }));
                            child.View.Show();
                            break;
                        case 1: View.Close(); break;
                        case 2: AddTab(current.Path); break;
                        case 3: CloseTab(current); break;
                        default: Select(tabs[(tabs.IndexOf(current) + tabs.Count + (index == 4 ? -1 : 1)) % tabs.Count]); break;
                    }
                });
            }));
            return true;
        }
        private static CheckBox Option(Panel panel, string text, bool value)
        {
            var box = new CheckBox { Content=text, IsChecked=value, Margin=new Thickness(0,5,0,5) };
            box.SetResourceReference(Control.ForegroundProperty, "Ink");
            panel.Children.Add(box);
            return box;
        }
        private static void Heading(Panel panel, string text)
        {
            panel.Children.Add(new TextBlock { Text=text, FontWeight=FontWeights.SemiBold, Margin=new Thickness(0,12,0,3) });
        }
        private static StackPanel Page(TabControl tabs, string title)
        {
            var panel = new StackPanel { Margin=new Thickness(14,0,14,8) };
            tabs.Items.Add(new TabItem { Header=title, Content=new ScrollViewer { Content=panel, VerticalScrollBarVisibility=ScrollBarVisibility.Auto } });
            return panel;
        }
        private static string ShortcutPath(Environment.SpecialFolder folder)
        {
            return Path.Combine(Environment.GetFolderPath(folder), "文件夹管理器.lnk");
        }
        private static void SetLink(string path, bool enabled)
        {
            string exe = Assembly.GetExecutingAssembly().Location;
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic link = null;
            try
            {
                link = shell.CreateShortcut(path);
                if (File.Exists(path) && !string.Equals((string)link.TargetPath, exe, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("同名快捷方式指向其他程序，请先检查 " + path);
                if (enabled) { link.TargetPath = exe; link.WorkingDirectory = Path.GetDirectoryName(exe); link.Save(); }
                else if (File.Exists(path)) File.Delete(path);
            }
            finally
            {
                if (link != null) Marshal.ReleaseComObject((object)link);
                Marshal.ReleaseComObject((object)shell);
            }
        }
        // SHELLSTATE stores fShowAllObjects and fShowExtensions in bits 0 and 1.
        [StructLayout(LayoutKind.Sequential)]
        private struct ShellState
        {
            internal uint Flags, LegacyFlags, LegacyValue;
            internal int SortColumn, SortDirection;
            internal uint Version, Reserved, ExtraFlags;
        }
        [DllImport("shell32.dll")]
        private static extern void SHGetSetSettings(ref ShellState state, uint mask, bool set);
        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int eventId, uint flags, IntPtr first, IntPtr second);

        internal void OpenSettings()
        {
            var dialog = new Window { Owner=View, Title="文件夹管理器设置", Width=530, Height=500,
                MinWidth=450, MinHeight=390, WindowStartupLocation=WindowStartupLocation.CenterOwner };
            WindowsAppearance.Attach(dialog);
            dialog.SetResourceReference(Window.BackgroundProperty,"Surface");
            dialog.SetResourceReference(Window.ForegroundProperty,"Ink");
            var layout = new DockPanel { Margin=new Thickness(14) };
            dialog.Content=layout;
            var buttons=new StackPanel { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Right };
            DockPanel.SetDock(buttons,Dock.Bottom); layout.Children.Add(buttons);
            var save=new Button { Content="保存", MinWidth=74, Margin=new Thickness(5) };
            buttons.Children.Add(save);
            buttons.Children.Add(new Button { Content="取消", IsCancel=true, MinWidth=74, Margin=new Thickness(5) });
            var tabsControl = new TabControl();
            layout.Children.Add(tabsControl);
            var normal=Page(tabsControl,"常规");
            Heading(normal,"打开文件夹");
            bool wasDefault = FolderAssociation.Enabled;
            var defaultFolders = Option(normal,"设为默认文件夹管理器",wasDefault);
#if PROJECT_PREVIEW
            defaultFolders.IsEnabled = false;
#endif
            defaultFolders.ToolTip = "默认保留系统打开方式。仅在手动勾选并确认后接管文件夹和盘符。取消勾选可恢复之前的设置。";
            Heading(normal,"启动");
            var restore=Option(normal,"启动时恢复上次的标签页",preferences.RestoreTabs);
            var startupPath=ShortcutPath(Environment.SpecialFolder.Startup);
            var desktopPath=ShortcutPath(Environment.SpecialFolder.DesktopDirectory);
            bool hadStartup=File.Exists(startupPath), hadDesktop=File.Exists(desktopPath);
            var startup=Option(normal,"登录 Windows 时启动",hadStartup);
            var desktop=Option(normal,"在桌面创建快捷方式",hadDesktop);
            Heading(normal,"布局和书签");
            var bookmarksBar=Option(normal,"显示书签栏",preferences.ShowBookmarks);
            var toolbar=Option(normal,"显示文件操作工具栏",preferences.ShowToolbar);
            var bookmarkTab=Option(normal,"点击书签时在新标签页打开",preferences.BookmarkNewTab);
            var gestures=Page(tabsControl,"操作");
            Heading(gestures,"鼠标");
            var closeTab=Option(gestures,"双击标签关闭该标签",preferences.DoubleClose);
            var goUp=Option(gestures,"双击文件列表空白处返回上一级",preferences.DoubleUp);
            Heading(gestures,"快捷键");
            var keys=(string[])preferences.Shortcuts.Clone();
            var fields=new TextBox[keys.Length];
            for(int i=0;i<keys.Length;i++)
            {
                int n=i;
                var row=new DockPanel { Margin=new Thickness(0,2,0,2) };
                row.Children.Add(new TextBlock { Text=ManagerPreferences.Captions[i], Width=130 });
                var field=new TextBox { Text=keys[i], IsReadOnly=true, ToolTip="点击后按下新的组合键" };
                fields[i]=field;
                field.PreviewKeyDown+=(s,e)=>{
                    string value=Chord(e.Key==Key.System?e.SystemKey:e.Key,Keyboard.Modifiers);
                    if (value==null) return;
                    e.Handled=true; keys[n]=field.Text=value;
                };
                row.Children.Add(field); gestures.Children.Add(row);
            }
            var reset=new Button { Content="恢复默认快捷键", HorizontalAlignment=HorizontalAlignment.Left };
            reset.Click+=(s,e)=>{ for(int i=0;i<keys.Length;i++) keys[i]=fields[i].Text=ManagerPreferences.Defaults[i]; };
            gestures.Children.Add(reset);
            var folders=Page(tabsControl,"文件显示");
            Heading(folders,"隐藏项目和文件扩展名");
            folders.Children.Add(new TextBlock { Text="以下两项使用当前 Windows 用户的文件夹设置。保存后也会影响系统资源管理器。", TextWrapping=TextWrapping.Wrap });
            var shellState = new ShellState();
            SHGetSetSettings(ref shellState, 3, false);
            var hidden = Option(folders,"显示隐藏的文件和文件夹",(shellState.Flags & 1) != 0);
            var extensions = Option(folders,"显示已知文件类型的扩展名",(shellState.Flags & 2) != 0);
            var options=new Button { Content="打开 Windows 文件夹选项", HorizontalAlignment=HorizontalAlignment.Left, Margin=new Thickness(0,12,0,0) };
            options.Click+=(s,e)=>Do(()=>Process.Start(Path.Combine(Environment.SystemDirectory,"control.exe"),"folders"));
            folders.Children.Add(options);
            var applyProjects = ProjectSettings(tabsControl);
            var about=Page(tabsControl,"关于");
            Heading(about,"文件夹管理器 " + Assembly.GetExecutingAssembly().GetName().Version.ToString(2));
            save.Click+=(s,e)=>{
                try {
                    if (keys.Distinct().Count()!=keys.Length) throw new ArgumentException("两个操作使用了相同的快捷键。");
                    var reserved=new[] { "Ctrl+C","Ctrl+V","Ctrl+X","Ctrl+F","Ctrl+L","Ctrl+D","Ctrl+Shift+F","Ctrl+Shift+S","Alt+Left","Alt+Right","Alt+Up" };
                    if (keys.Intersect(reserved).Any()) throw new ArgumentException("快捷键已用于文件操作或导航。");
                    if (!wasDefault && defaultFolders.IsChecked == true &&
                        MessageBox.Show(dialog, "确定将文件夹和盘符的默认打开方式改为文件夹管理器吗？",
                            "更改系统默认打开方式", MessageBoxButton.YesNo, MessageBoxImage.Question,
                            MessageBoxResult.No) != MessageBoxResult.Yes)
                        defaultFolders.IsChecked = false;
                    applyProjects(keys.Concat(reserved).ToArray());
                    if(startup.IsChecked.Value!=hadStartup) { SetLink(startupPath,startup.IsChecked.Value); hadStartup=startup.IsChecked.Value; }
                    if(desktop.IsChecked.Value!=hadDesktop) { SetLink(desktopPath,desktop.IsChecked.Value); hadDesktop=desktop.IsChecked.Value; }
                    if (defaultFolders.IsChecked.Value != wasDefault)
                    {
                        FolderAssociation.SetDefault(defaultFolders.IsChecked.Value);
                        wasDefault = defaultFolders.IsChecked.Value;
                    }
                    preferences.RestoreTabs=restore.IsChecked.Value;
                    preferences.ShowBookmarks=bookmarksBar.IsChecked.Value;
                    preferences.ShowToolbar=toolbar.IsChecked.Value;
                    preferences.BookmarkNewTab=bookmarkTab.IsChecked.Value;
                    preferences.DoubleClose=closeTab.IsChecked.Value;
                    preferences.DoubleUp=goUp.IsChecked.Value;
                    preferences.Shortcuts=keys;
                    foreach (Window window in Application.Current.Windows)
                    {
                        var manager = window.Tag as MainWindow;
                        if (manager != null)
                        {
                            manager.preferences = preferences;
                            manager.ApplyLayout();
                        }
                    }
                    var global = Program.Session.Load();
                    global.Preferences = preferences;
                    Program.Session.Save(global);
                    uint requestedFlags = (hidden.IsChecked.Value ? 1u : 0u) | (extensions.IsChecked.Value ? 2u : 0u);
                    uint changed = (shellState.Flags ^ requestedFlags) & 3u;
                    if (changed != 0)
                    {
                        shellState.Flags = requestedFlags;
                        SHGetSetSettings(ref shellState, changed, true);
                        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
                        RefreshCurrentFolder();
                    }
                    dialog.DialogResult=true;
                }
                catch(Exception ex) { MessageBox.Show(dialog,ex.Message,"设置保存失败"); }
            };
            dialog.ShowDialog();
        }
    }
}
