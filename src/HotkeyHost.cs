using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace ProjectTabs
{
    internal sealed class HotkeyHost : IDisposable
    {
        [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, int key);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr process);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint from, uint to, bool attach);
        [DllImport("user32.dll")] private static extern bool FlashWindow(IntPtr hwnd, bool invert);

        private readonly HwndSource source;
        private readonly Forms.NotifyIcon icon;
        private readonly Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip();
        private string registered;
        private int activeId;
        private bool exiting;
        internal int RegistrationError { get; private set; }
        internal string RegistrationMessage
        {
            get { return RegistrationError == 5 ? "系统拒绝注册全局热键，请检查运行权限" :
                RegistrationError == 1409 ? "该组合已被占用，请更换" : "无法注册该快捷键，请更换"; }
        }
        internal bool Conflict { get; private set; }

        internal HotkeyHost(Action<string> open)
        {
            source = new HwndSource(new HwndSourceParameters("ProjectTabs.Switcher") {
                ParentWindow = new IntPtr(-3), WindowStyle = 0, Width = 0, Height = 0 });
            source.AddHook(Hook);
            Item("显示主窗口", () => open(null));
            Item("项目切换器", SwitcherWindow.Toggle);
            Item("设置", () => {
                open(null);
                var view = Managers().OrderByDescending(w => w.IsActive).First();
                ((MainWindow)view.Tag).OpenSettings();
            });
            menu.Items.Add(new Forms.ToolStripSeparator());
            Item("退出", Exit);
            icon = new Forms.NotifyIcon { Icon = System.Drawing.SystemIcons.Application,
                Text = "文件夹管理器", ContextMenuStrip = menu };
            icon.DoubleClick += delegate { source.Dispatcher.BeginInvoke(new Action(() => open(null))); };
            var settings = Program.Projects.Settings;
            icon.Visible = settings.RunInTray;
            Conflict = !Register(settings);
            if (Conflict) icon.ShowBalloonTip(4500, "项目切换器快捷键不可用",
                RegistrationMessage, Forms.ToolTipIcon.Warning);
            Application.Current.SessionEnding += delegate { exiting = true; };
        }

        private void Item(string caption, Action action)
        {
            menu.Items.Add(caption, null, delegate { source.Dispatcher.BeginInvoke(action); });
        }

        private static Window[] Managers()
        {
            return Application.Current.Windows.Cast<Window>().Where(w => w.Tag is MainWindow).ToArray();
        }

        private void Exit()
        {
            exiting = true;
            Application.Current.Shutdown();
        }

        internal void WindowClosed()
        {
            if (exiting) return;
            source.Dispatcher.BeginInvoke(new Action(() => {
                if (exiting || Managers().Length != 0) return;
                var settings = Program.Projects.Settings;
                if (!settings.RunInTray) { Exit(); return; }
                if (settings.TrayHintSeen) return;
                icon.ShowBalloonTip(4000, "文件夹管理器已最小化到托盘", "双击托盘图标恢复窗口，右键可退出。", Forms.ToolTipIcon.Info);
                settings.TrayHintSeen = true;
                try { Program.Projects.SaveSettings(settings); }
                catch (Exception error) { MessageBox.Show(error.Message, "无法保存托盘设置"); }
            }));
        }

        internal bool Apply(WorkspaceSettings next)
        {
            var old = Program.Projects.Settings;
            if (!Register(next)) return false;
            try { Program.Projects.SaveSettings(next); }
            catch { Conflict = !Register(old); throw; }
            Conflict = false;
            icon.Visible = next.RunInTray;
            return true;
        }

        private bool Register(WorkspaceSettings settings)
        {
            RegistrationError = 0;
            var chord = settings.RunInTray ? settings.SwitcherHotkey : null;
            if (settings.RunInTray && string.IsNullOrEmpty(chord)) return false;
            if (chord == registered) return true;
            int next = activeId == 1 ? 2 : 1;
            if (chord != null)
            {
                var parts = chord.Split('+');
                Key key;
                if (parts.Length < 2 || !Enum.TryParse(parts.Last(), out key) || !Enum.IsDefined(typeof(Key), key)) return false;
                uint mods = 0x4000;
                foreach (var part in parts.Take(parts.Length - 1))
                {
                    if (part == "Ctrl") mods |= 2;
                    else if (part == "Shift") mods |= 4;
                    else if (part == "Alt") mods |= 1;
                    else return false;
                }
                int vk = KeyInterop.VirtualKeyFromKey(key);
                if (vk == 0 || vk == 91 || vk == 92 || (vk >= 160 && vk <= 165)) return false;
                if (!RegisterHotKey(source.Handle, next, mods, vk))
                {
                    RegistrationError = Marshal.GetLastWin32Error();
                    return false;
                }
            }
            if (registered != null) UnregisterHotKey(source.Handle, activeId);
            registered = chord;
            activeId = next;
            return true;
        }

        private IntPtr Hook(IntPtr hwnd, int message, IntPtr w, IntPtr l, ref bool handled)
        {
            if (message == 0x312 && registered != null && w.ToInt32() == activeId)
            {
                handled = true;
                source.Dispatcher.BeginInvoke(new Action(SwitcherWindow.Toggle));
            }
            return IntPtr.Zero;
        }

        internal static void Bring(Window window)
        {
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
            var handle = new WindowInteropHelper(window).Handle;
            if (GetForegroundWindow() == handle || SetForegroundWindow(handle)) return;
            var other = GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero);
            var self = GetCurrentThreadId();
            if (other != 0 && other != self && AttachThreadInput(self, other, true))
            {
                try { if (SetForegroundWindow(handle)) return; }
                finally { AttachThreadInput(self, other, false); }
            }
            FlashWindow(handle, true);
        }

        public void Dispose()
        {
            if (registered != null) UnregisterHotKey(source.Handle, activeId);
            icon.Visible = false;
            icon.Dispose();
            menu.Dispose();
            source.Dispose();
        }
    }
}
