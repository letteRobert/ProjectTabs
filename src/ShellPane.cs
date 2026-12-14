using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace ProjectTabs
{
    [StructLayout(LayoutKind.Sequential)] internal struct ShellRect { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] internal struct FolderSettings { internal uint Mode, Flags; }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface INativeShellItem
    {
        void Bind(); void Parent();
        void GetDisplayName(uint format, [MarshalAs(UnmanagedType.LPWStr)] out string path);
        void GetAttributes(uint mask, out uint attributes);
    }
    [ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItems
    {
        void Bind(); void Store(); void Description(); void Attributes();
        void GetCount(out int count); void GetItemAt(int index, out INativeShellItem item);
    }
    [ComImport, Guid("cde725b0-ccc9-4519-917e-325d72fab4ce"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IFolderView
    {
        void Mode(); void SetMode(); void Folder(); void Item();
        void ItemCount(uint flags, out int count);
        void Items(uint flags, ref Guid iid, out IShellItems items);
    }
    [ComImport, Guid("dfd3b6b5-c10c-4be9-85f6-a66969f402f6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IBrowser
    {
        void Initialize(IntPtr parent, ref ShellRect bounds, ref FolderSettings settings);
        void Destroy(); void SetRect(IntPtr deferred, ShellRect bounds);
        void PropertyBag(); void EmptyText(); void Settings();
        void Advise(IBrowserEvents events, out uint cookie); void Unadvise(uint cookie);
        void SetOptions(uint options); void GetOptions(); void BrowseID();
        void BrowseToObject(INativeShellItem item, uint flags);
        void Fill(); void RemoveAll();
        void GetCurrentView(ref Guid iid, out IFolderView view);
    }
    [ComVisible(true), Guid("361bbdc7-e6ee-4e13-be58-58e2240c810f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IBrowserEvents
    {
        [PreserveSig] int OnNavigationPending(IntPtr pidl);
        [PreserveSig] int OnViewCreated(IntPtr view);
        [PreserveSig] int OnNavigationComplete(IntPtr pidl);
        [PreserveSig] int OnNavigationFailed(IntPtr pidl);
    }
    [ComImport, Guid("028212a3-b627-47e9-8856-c14265554e4f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface INamespaceTree
    {
        void Initialize(IntPtr parent, ref ShellRect bounds, uint style);
        void Advise(); void Unadvise();
        void AppendRoot(INativeShellItem root, uint filter, uint style, IntPtr itemFilter);
        void Insert(); void Remove(); void RemoveAllRoots(); void GetRoots();
        void SetState(); void GetState(); void SetCustomState(); void GetCustomState();
        void GetSelectedItems(out IShellItems items);
    }
    [ComImport, Guid("00000114-0000-0000-c000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellWindow { void GetWindow(out IntPtr window); }

    [ComImport, Guid("FC4801A3-2BA9-11CF-A229-00AA003D7352"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellSite
    {
        void SetSite([MarshalAs(UnmanagedType.IUnknown)] object site);
        void GetSite(ref Guid iid, out IntPtr site);
    }

    [ComVisible(true), Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellServiceProvider
    {
        [PreserveSig] int QueryService(ref Guid service, ref Guid iid, out IntPtr result);
    }

    [ComVisible(true), Guid("000214F1-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellDefaultCommand
    {
        [PreserveSig] int OnDefaultCommand(IntPtr view);
        [PreserveSig] int OnStateChange(IntPtr view, uint change);
        [PreserveSig] int IncludeObject(IntPtr view, IntPtr item);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class ShellPane : HwndHost, IBrowserEvents, IShellServiceProvider, IShellDefaultCommand
    {
        private readonly bool sidebar;
        private readonly Action<string> navigate;
        private readonly Action fallback;
        private IBrowser browser;
        private INamespaceTree tree;
        private IFolderView folder;
        private uint cookie;
        private IntPtr host, treeWindow;
        private string requested;
        internal bool Ready { get { return browser != null || tree != null; } }
        internal ShellPane(bool sidebar, Action<string> navigate, Action fallback)
        { this.sidebar = sidebar; this.navigate = navigate; this.fallback = fallback; }

        [DllImport("user32", CharSet=CharSet.Unicode)] private static extern IntPtr CreateWindowEx(int ex, string cls, string title, int style, int x,int y,int w,int h,IntPtr parent,IntPtr menu,IntPtr instance,IntPtr param);
        [DllImport("user32")] private static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32")] private static extern bool GetClientRect(IntPtr hwnd, out ShellRect rect);
        [DllImport("user32")] private static extern bool MoveWindow(IntPtr hwnd,int x,int y,int w,int h,bool redraw);
        [DllImport("user32")] private static extern bool IsChild(IntPtr parent, IntPtr child);
        [DllImport("shell32",CharSet=CharSet.Unicode, PreserveSig=false)] private static extern void SHCreateItemFromParsingName(string path,IntPtr bind,ref Guid iid,out INativeShellItem item);
        [DllImport("shell32", PreserveSig=false)] private static extern void SHGetNameFromIDList(IntPtr pidl,uint format,[MarshalAs(UnmanagedType.LPWStr)]out string path);
        internal static INativeShellItem Parse(string path)
        {
            INativeShellItem item; var iid=typeof(INativeShellItem).GUID;
            SHCreateItemFromParsingName(path,IntPtr.Zero,ref iid,out item); return item;
        }
        private static void Release(object obj) { if(obj != null) Marshal.ReleaseComObject(obj); }
        protected override HandleRef BuildWindowCore(HandleRef parent)
        {
            host=CreateWindowEx(0,"Static","",0x56000000,0,0,1,1,parent.Handle,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
            if(host==IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
            var bounds=new ShellRect { Right=1, Bottom=1 };
            try
            {
                if(sidebar)
                {
                    tree=(INamespaceTree)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("ae054212-3535-4430-83ed-d501aa6680e6")));
                    tree.Initialize(host,ref bounds,0x49); // expand buttons and full-row selection
                    ((IShellWindow)tree).GetWindow(out treeWindow);
                    AppendRoot("shell:::{679f85cb-0220-4080-b29b-5540cc05aab6}");
                    foreach(var drive in System.IO.DriveInfo.GetDrives()) AppendRoot(drive.Name);

                }
                else
                {
                    browser=(IBrowser)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("71f96385-ddd6-48d3-a0c1-ae06e8b055fb")));
                    var settings=new FolderSettings { Mode=4, Flags=0 }; // details view
                    browser.Initialize(host,ref bounds,ref settings);
                    ((IShellSite)browser).SetSite(this);
                    browser.SetOptions(8); // application owns travel history
                    browser.Advise(this,out cookie);
                }
            }
            catch(COMException) { Cleanup(); Dispatcher.BeginInvoke(fallback); }
            ComponentDispatcher.ThreadFilterMessage += OnTreeMessage;
            return new HandleRef(this,host);
        }
        private void AppendRoot(string path)
        {
            var item=Parse(path);
            try { tree.AppendRoot(item,0x20, path.StartsWith("shell:") ? 2u : 0u,IntPtr.Zero); }
            finally { Release(item); }
        }
        internal Func<bool> FolderContext;
        internal Action BlankDoubleClick;
        internal Func<bool> ShouldHandleBlankClick;
        internal Func<System.Windows.Input.Key,System.Windows.Input.ModifierKeys,bool> ConfiguredKey;
        private void OnTreeMessage(ref MSG msg, ref bool handled)
        {
            if (handled || !IsChild(host, msg.hwnd)) return;
            if ((msg.message == 0x100 || msg.message == 0x104) && ConfiguredKey != null &&
                ConfiguredKey(System.Windows.Input.KeyInterop.KeyFromVirtualKey(msg.wParam.ToInt32()), System.Windows.Input.Keyboard.Modifiers))
            { handled = true; return; }
            if (!sidebar && msg.message == 0x205 && FolderContext != null && Count(1) > 0)
            {
                try { if (FolderContext()) { handled = true; return; } }
                catch (COMException) { } // fall through to the shell menu
            }
            if (!sidebar && msg.message == 0x203 && BlankDoubleClick != null && ShouldHandleBlankClick() && Count(1) == 0)
            {
                var position = System.Windows.Forms.Control.MousePosition;
                try
                {
                    var element = System.Windows.Automation.AutomationElement.FromPoint(new Point(position.X,position.Y));
                    var type = element.Current.ControlType;
                    if(type == System.Windows.Automation.ControlType.List || type == System.Windows.Automation.ControlType.DataGrid)
                        Dispatcher.BeginInvoke(BlankDoubleClick);
                }
                catch(System.Windows.Automation.ElementNotAvailableException) { }
            }
            if (!sidebar) return;
            if(handled || !(msg.message==0x202 || (msg.message==0x100 && msg.wParam.ToInt32()==13))) return;
            if(msg.hwnd!=treeWindow && !IsChild(treeWindow,msg.hwnd)) return;
            if(msg.message==0x202)
            {
                var hit=new TreeHit { X=(short)msg.lParam.ToInt64(), Y=(short)(msg.lParam.ToInt64()>>16) };
                SendMessage(msg.hwnd,0x1111,IntPtr.Zero,ref hit); // TVM_HITTEST
                if((hit.Flags & 0x46)==0) return;
            }
            try
            {
                IShellItems items; tree.GetSelectedItems(out items);
                var paths=Paths(items); if(paths.Count==1) navigate(paths[0]);
            }
            catch(COMException) { }
        }
        [StructLayout(LayoutKind.Sequential)] private struct TreeHit { internal int X,Y,Flags; internal IntPtr Item; }
        [DllImport("user32")] private static extern IntPtr SendMessage(IntPtr hwnd,int message,IntPtr param,ref TreeHit hit);
        protected override IntPtr WndProc(IntPtr hwnd,int msg,IntPtr w,IntPtr l,ref bool handled)
        {
            if(msg==5)
            {
                ShellRect bounds; GetClientRect(hwnd,out bounds);
                if(browser!=null) browser.SetRect(IntPtr.Zero,bounds);
                if(treeWindow!=IntPtr.Zero) MoveWindow(treeWindow,0,0,bounds.Right,bounds.Bottom,true);
            }
            return base.WndProc(hwnd,msg,w,l,ref handled);
        }
        internal void Browse(string path)
        {
            requested=path;
            var item=Parse(path);
            try { browser.BrowseToObject(item,0); } finally { Release(item); }
        }
        public int OnNavigationPending(IntPtr pidl)
        {
            try
            {
                string path;
                SHGetNameFromIDList(pidl, 0x80058000, out path);
                if (requested != null && String.Equals(path.TrimEnd('\\'), requested.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return 0;
                Dispatcher.BeginInvoke(new Action(() => navigate(path)));
            }
            catch (COMException) { }
            return unchecked((int)0x80070005);
        }
        public int OnViewCreated(IntPtr view) { return 0; }
        public int OnNavigationFailed(IntPtr pidl)
        {
            try
            {
                string path; SHGetNameFromIDList(pidl,0x80058000,out path);
                if (String.Equals(path,requested,StringComparison.OrdinalIgnoreCase))
                    Dispatcher.BeginInvoke(new Action(() => {
                        if (Ready && String.Equals(path,requested,StringComparison.OrdinalIgnoreCase)) fallback();
                    }));
            }
            catch(COMException) { }
            return 0;
        }
        public int OnNavigationComplete(IntPtr pidl)
        {
            Release(folder); folder=null;
            var iid=typeof(IFolderView).GUID;
            browser.GetCurrentView(ref iid,out folder);
            return 0;
        }
        public int QueryService(ref Guid service, ref Guid iid, out IntPtr result)
        {
            result = IntPtr.Zero;
            if (service != typeof(IShellDefaultCommand).GUID ||
                (iid != service && iid != new Guid("00000000-0000-0000-C000-000000000046")))
                return unchecked((int)0x80004002);
            result = Marshal.GetComInterfaceForObject(this, typeof(IShellDefaultCommand));
            return 0;
        }

        public int OnDefaultCommand(IntPtr view)
        {
            try
            {
                var paths = SelectedPaths();
                if (paths.Count != 1 || !System.IO.Directory.Exists(paths[0])) return 1;
                Dispatcher.BeginInvoke(new Action(() => {
                    if (Ready && IsVisible) navigate(paths[0]);
                }));
                return 0;
            }
            catch (COMException) { return 1; }
        }

        public int OnStateChange(IntPtr view, uint change) { return 0; }
        public int IncludeObject(IntPtr view, IntPtr item) { return 0; }

        internal int Count(uint flags)
        {
            int count=0;
            try { if(folder!=null) folder.ItemCount(flags,out count); } catch(COMException) { }
            return count;
        }
        internal bool HasSingleSelectedFolder()
        {
            if (folder == null) return false;
            IShellItems items = null;
            INativeShellItem item = null;
            try
            {
                var iid = typeof(IShellItems).GUID;
                folder.Items(1, ref iid, out items);
                if (items == null) return false;
                int count;
                items.GetCount(out count);
                if (count != 1) return false;
                items.GetItemAt(0, out item);
                const uint fileSystemFolder = 0x60000000;
                uint attributes;
                item.GetAttributes(fileSystemFolder, out attributes);
                return (attributes & fileSystemFolder) == fileSystemFolder;
            }
            catch (COMException) { return false; }
            finally { Release(item); Release(items); }
        }

        internal List<string> SelectedPaths()
        {
            if(folder==null || Count(1)==0) return new List<string>();
            var iid=typeof(IShellItems).GUID;
            IShellItems items; folder.Items(1,ref iid,out items); return Paths(items);
        }
        private static List<string> Paths(IShellItems items)
        {
            var result=new List<string>();
            try {
                int count; items.GetCount(out count);
                for(int i=0;i<count;i++) {
                    INativeShellItem item; items.GetItemAt(i,out item);
                    try { string path; item.GetDisplayName(0x80058000,out path); result.Add(path); }
                    finally { Release(item); }
                }
            } finally { Release(items); }
            return result;
        }
        private void Cleanup()
        {
            ComponentDispatcher.ThreadFilterMessage -= OnTreeMessage;
            Release(folder); folder=null;
            if(browser!=null) {
                try { if(cookie!=0) browser.Unadvise(cookie); browser.Destroy(); } catch(COMException) { }
                try { ((IShellSite)browser).SetSite(null); } catch (COMException) { }
                Release(browser); browser=null;
            }
            Release(tree); tree=null; treeWindow=IntPtr.Zero;
        }
        protected override void DestroyWindowCore(HandleRef hwnd) { Cleanup(); DestroyWindow(hwnd.Handle); }
    }
}
