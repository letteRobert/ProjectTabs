using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ProjectTabs
{
    // Windows common file dialog in folder mode, including the editable name field.
    internal static class FolderPicker
    {
        private const uint PickFolders = 0x20, ForceFileSystem = 0x40, PathMustExist = 0x800;
        private const uint NoChangeDirectory = 0x8, DontAddToRecent = 0x02000000;
        private const int Cancelled = unchecked((int)0x800704C7);

        [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        private class OpenDialog { }

        [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(); void SetFileTypeIndex(); void GetFileTypeIndex();
            void Advise(); void Unadvise();
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder();
            void SetFolder(INativeShellItem item);
            void GetFolder(); void GetCurrentSelection();
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string text);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetResult(out INativeShellItem item);
        }

        private static IFileDialog Create(string initial, bool add)
        {
            var dialog = (IFileDialog)new OpenDialog();
            try
            {
                uint options;
                dialog.GetOptions(out options);
                dialog.SetOptions(options | PickFolders | ForceFileSystem | PathMustExist | NoChangeDirectory | DontAddToRecent);
                dialog.SetTitle(add ? "添加文件夹到当前项目" : "新建项目 · 选择文件夹");
                dialog.SetOkButtonLabel(add ? "添加文件夹" : "选择文件夹");
                dialog.SetFileNameLabel("文件夹路径(&P)：");
                if (Directory.Exists(initial))
                {
                    var folder = ShellPane.Parse(initial);
                    try { dialog.SetFolder(folder); }
                    finally { Marshal.ReleaseComObject(folder); }
                }
                return dialog;
            }
            catch
            {
                Marshal.ReleaseComObject(dialog);
                throw;
            }
        }

        internal static string Choose(Window owner, string initial, bool add)
        {
            var dialog = Create(initial, add);
            try
            {
                int hr = dialog.Show(new WindowInteropHelper(owner).Handle);
                if (hr == Cancelled) return null;
                Marshal.ThrowExceptionForHR(hr);
                INativeShellItem item;
                dialog.GetResult(out item);
                try
                {
                    string path;
                    item.GetDisplayName(0x80058000, out path);
                    if (!Directory.Exists(path)) throw new IOException("文件夹不存在或无法访问：" + path);
                    return path;
                }
                finally { Marshal.ReleaseComObject(item); }
            }
            finally { Marshal.ReleaseComObject(dialog); }
        }

        internal static bool TestPathField(string initial, string pasted)
        {
            var dialog = Create(initial, true);
            try
            {
                dialog.SetFileName(pasted);
                string text;
                dialog.GetFileName(out text);
                uint options;
                dialog.GetOptions(out options);
                return text == pasted && (options & PickFolders) != 0;
            }
            finally { Marshal.ReleaseComObject(dialog); }
        }
    }
}
