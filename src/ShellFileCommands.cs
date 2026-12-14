using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ProjectTabs
{
    internal static class ShellFileCommands
    {
        internal static void Properties(string path)
        {
            if (!SHObjectProperties(IntPtr.Zero, 2, path, null))
                throw new IOException("无法打开属性。");
        }

        [DllImport("shell32", CharSet=CharSet.Unicode)]
        private static extern bool SHObjectProperties(IntPtr owner, uint type, string name, string page);

        internal static void SelectInExplorer(string path)
        {
            Marshal.ThrowExceptionForHR(CoInitializeEx(IntPtr.Zero, 0));
            IntPtr item = IntPtr.Zero;
            try
            {
                Marshal.ThrowExceptionForHR(SHParseDisplayName(path, IntPtr.Zero, out item, 0, IntPtr.Zero));
                Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(item, 0, IntPtr.Zero, 0));
            }
            finally
            {
                Marshal.FreeCoTaskMem(item);
                CoUninitialize();
            }
        }

        internal static bool CopyToClipboard(Window owner, string[] paths, bool move)
        {
            var hwnd = new WindowInteropHelper(owner).Handle;
            if (!OpenClipboard(hwnd)) return false;
            CloseClipboard();
            var verb = Marshal.StringToHGlobalAnsi(move ? "cut" : "copy");
            try
            {
                return WithMenu(hwnd, paths, context =>
                {
                    Invoke(context, hwnd, verb);
                    return true;
                });
            }
            finally { Marshal.FreeHGlobal(verb); }
        }

        [DllImport("user32")] private static extern IntPtr CreatePopupMenu();
        [DllImport("user32")] private static extern bool DestroyMenu(IntPtr menu);
        [DllImport("user32", CharSet=CharSet.Unicode)] private static extern bool InsertMenu(IntPtr menu, uint pos, uint flags, UIntPtr id, string label);
        [DllImport("user32")] private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr owner, IntPtr parameters);

        // Shell verbs occupy 1..0x6fff. Reserve a separate command for project membership.
        internal static bool FolderMenu(IntPtr hwnd, string[] paths, int x, int y, Action attach, bool verifyOnly = false)
        {
            return WithMenu(hwnd, paths, context => {
                var menu = CreatePopupMenu();
                if (menu == IntPtr.Zero) return false;
                try
                {
                    if (context.QueryContextMenu(menu, 0, 1, 0x6fff, 0) < 0 ||
                        !InsertMenu(menu, 0, 0x400, new UIntPtr(0x7000), "添加到当前项目")) return false;
                    if (verifyOnly) return true;
                    var command = TrackPopupMenuEx(menu, 0x102, x, y, hwnd, IntPtr.Zero);
                    if (command == 0x7000) attach();
                    else if (command > 0) Invoke(context, hwnd, new IntPtr(command - 1));
                    return true;
                }
                finally { DestroyMenu(menu); }
            });
        }

        private static bool WithMenu(IntPtr hwnd, string[] paths, Func<IContextMenu, bool> action)
        {
            var absolute = new IntPtr[paths.Length];
            IShellFolder parent = null;
            object menu = null;
            try
            {
                for (int i = 0; i < paths.Length; i++)
                    Marshal.ThrowExceptionForHR(SHParseDisplayName(paths[i], IntPtr.Zero, out absolute[i], 0, IntPtr.Zero));

                var iidFolder = typeof(IShellFolder).GUID;
                IntPtr firstChild;
                Marshal.ThrowExceptionForHR(SHBindToParent(absolute[0], ref iidFolder, out parent, out firstChild));
                var children = new IntPtr[paths.Length];
                children[0] = firstChild;
                var parentPath = Path.GetDirectoryName(paths[0]);
                for (int i = 1; i < paths.Length; i++)
                {
                    if (!string.Equals(parentPath, Path.GetDirectoryName(paths[i]), StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException("请选择同一文件夹中的项目。");
                    children[i] = ILFindLastID(absolute[i]);
                }
                var iidMenu = typeof(IContextMenu).GUID;
                Marshal.ThrowExceptionForHR(parent.GetUIObjectOf(hwnd, (uint)children.Length, children, ref iidMenu, IntPtr.Zero, out menu));
                return action((IContextMenu)menu);
            }
            finally
            {
                if (menu != null) Marshal.ReleaseComObject(menu);
                if (parent != null) Marshal.ReleaseComObject(parent);
                foreach (var pidl in absolute) Marshal.FreeCoTaskMem(pidl);
            }
        }

        private static void Invoke(IContextMenu context, IntPtr hwnd, IntPtr verb)
        {
            var command = new InvokeCommandInfo
            {
                Size = Marshal.SizeOf(typeof(InvokeCommandInfo)),
                Mask = 0x100, // CMIC_MASK_NOASYNC
                Owner = hwnd,
                Verb = verb,
                Show = 1
            };
            Marshal.ThrowExceptionForHR(context.InvokeCommand(ref command));
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct InvokeCommandInfo
        {
            public int Size;
            public uint Mask;
            public IntPtr Owner, Verb, Parameters, Directory;
            public int Show;
            public uint HotKey;
            public IntPtr Icon;
        }

        [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellFolder
        {
            void ParseDisplayName();
            void EnumObjects();
            void BindToObject();
            void BindToStorage();
            void CompareIDs();
            void CreateViewObject();
            void GetAttributesOf();
            [PreserveSig]
            int GetUIObjectOf(IntPtr owner, uint count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] IntPtr[] children,
                ref Guid iid, IntPtr reserved, [MarshalAs(UnmanagedType.Interface)] out object value);
        }

        [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IContextMenu
        {
            [PreserveSig] int QueryContextMenu(IntPtr menu, uint position, uint first, uint last, uint flags);
            [PreserveSig] int InvokeCommand(ref InvokeCommandInfo command);
            void GetCommandString();
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int SHParseDisplayName(string name, IntPtr bind, out IntPtr result, uint flags, IntPtr attributes);
        [DllImport("shell32.dll", ExactSpelling = true)]
        private static extern int SHOpenFolderAndSelectItems(IntPtr folder, uint count, IntPtr children, uint flags);
        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern int CoInitializeEx(IntPtr reserved, uint flags);
        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern void CoUninitialize();
        [DllImport("shell32.dll", ExactSpelling = true)]
        private static extern int SHBindToParent(IntPtr absolute, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellFolder parent, out IntPtr child);
        [DllImport("shell32.dll", ExactSpelling = true)]
        private static extern IntPtr ILFindLastID(IntPtr pidl);
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern bool CloseClipboard();
    }
}
