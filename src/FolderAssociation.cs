using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace ProjectTabs
{
    internal static class FolderAssociation
    {
        private const string ManagerVerb = "ProjectTabs.OpenFolder";

        private static readonly string[] Classes = { "Directory", "Drive" };
        internal static bool Enabled
        {
            get
            {
                using (var classes = Registry.CurrentUser.OpenSubKey(@"Software\Classes"))
                {
                    if (classes == null) return false;
                    foreach (var name in Classes)
                        using (var shell = classes.OpenSubKey(name + @"\shell"))
                            if (shell == null || !Equals(shell.GetValue(""), ManagerVerb)) return false;
                    return true;
                }
            }
        }

        internal static void SetDefault(bool enabled)
        {
            using (var classes = Registry.CurrentUser.CreateSubKey(@"Software\Classes"))
                Apply(classes, enabled);
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
        }

        internal static void Apply(RegistryKey classes, bool enabled)
        {
            var executable = Assembly.GetExecutingAssembly().Location;
            var command = "\"" + executable + "\" --open-folder \"%1\\.\"";
            var previous = new object[Classes.Length];
            int committed = 0;
            try
            {
                foreach (var name in Classes)
                {
                    using (var shell = enabled ? classes.CreateSubKey(name + @"\shell") :
                        classes.OpenSubKey(name + @"\shell", true))
                    {
                        if (shell != null)
                        {
                            previous[committed] = shell.GetValue("");
                            if (enabled)
                            {
                                using (var action = shell.CreateSubKey(ManagerVerb))
                                using (var handler = action.CreateSubKey("command"))
                                {
                                    if (!Equals(previous[committed], ManagerVerb))
                                        FolderDefaults.Remember(action, previous[committed] as string);
                                    action.SetValue("", "使用文件夹管理器打开");
                                    handler.SetValue("", command);
                                }
                                shell.SetValue("", ManagerVerb);
                            }
                            else if (Equals(previous[committed], ManagerVerb)) FolderDefaults.Restore(shell);
                        }
                        committed++;
                    }
                }
            }
            catch
            {
                while (committed > 0)
                {
                    int i = --committed;
                    using (var shell = classes.OpenSubKey(Classes[i] + @"\shell", true))
                    {
                        if (shell == null || (enabled ? !Equals(shell.GetValue(""), ManagerVerb) : !Equals(previous[i], ManagerVerb))) continue;
                        if (previous[i] == null) shell.DeleteValue("", false);
                        else shell.SetValue("", previous[i]);
                    }
                }
                throw;
            }
        }
        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int eventId,uint flags,IntPtr first,IntPtr second);
    }

    internal sealed class FolderReceiver : IDisposable
    {
        private const int CopyData = 0x004A;
        private static readonly string Title = "ProjectTabs.FolderReceiver." + WindowsIdentity.GetCurrent().User.Value;
        private readonly HwndSource source;
        private readonly Action<string> open;
        [StructLayout(LayoutKind.Sequential)]
        private struct Payload { internal IntPtr Tag; internal int Bytes; internal IntPtr Text; }
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string cls,string title);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeout(IntPtr window,int message,IntPtr sender,ref Payload data,uint flags,uint timeout,out IntPtr result);

        internal FolderReceiver(Action<string> openFolder, string suffix = "")
        {
            open = openFolder;
            source = new HwndSource(new HwndSourceParameters(Title + suffix) { ParentWindow = new IntPtr(-3), WindowStyle=0 });
            source.AddHook(Receive);
        }

        internal static bool Forward(string path, string suffix = "")
        {
            var timer = Stopwatch.StartNew();
            IntPtr target;
            while ((target = FindWindowEx(new IntPtr(-3),IntPtr.Zero,null,Title + suffix)) == IntPtr.Zero)
            {
                if (timer.ElapsedMilliseconds > 4000) return false;
                Thread.Sleep(50);
            }
            var text = path ?? string.Empty;
            var data = new Payload { Tag=new IntPtr(1), Bytes=(text.Length+1)*2, Text=Marshal.StringToHGlobalUni(text) };
            try
            {
                IntPtr result;
                return SendMessageTimeout(target,CopyData,IntPtr.Zero,ref data,2,3000,out result)!=IntPtr.Zero && result!=IntPtr.Zero;
            }
            finally { Marshal.FreeHGlobal(data.Text); }
        }

        private IntPtr Receive(IntPtr hwnd,int message,IntPtr w,IntPtr l,ref bool handled)
        {
            if (message != CopyData || l == IntPtr.Zero) return IntPtr.Zero;
            handled=true;
            var data=(Payload)Marshal.PtrToStructure(l,typeof(Payload));
            if (data.Tag!=new IntPtr(1) || data.Text==IntPtr.Zero || data.Bytes<2 || data.Bytes>65536 || data.Bytes%2!=0)
                return IntPtr.Zero;
            var path=Marshal.PtrToStringUni(data.Text,data.Bytes/2-1);
            source.Dispatcher.BeginInvoke(new Action(()=>open(path)));
            return new IntPtr(1);
        }
        public void Dispose() { source.Dispose(); }
    }
}
