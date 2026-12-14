using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class Setup
{
    private const string Product = "文件夹管理器";
    private const string Version = "3.5";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ProjectTabs";
    private static readonly string InstallFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "ProjectTabs");
    private static readonly string AppPath = Path.Combine(InstallFolder, "ProjectTabs.exe");
    private static readonly string SetupPath = Path.Combine(InstallFolder, "Uninstall.exe");
    private static readonly string Shortcut = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), Product + ".lnk");

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 2 && args[0] == "--self-test")
            {
                WritePayload(args[1]);
                WritePayload(args[1]);
                CreateShortcut(Path.Combine(args[1], Product + ".lnk"),
                    Path.Combine(args[1], "ProjectTabs.exe"));
                return 0;
            }

            if (args.Length == 2 && args[0] == "--remove-after")
            {
                WaitForExit(int.Parse(args[1]));
                var temporaryCopy = Assembly.GetExecutingAssembly().Location;
                if (!string.Equals(Path.GetDirectoryName(temporaryCopy), Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(temporaryCopy).StartsWith("ProjectTabs-Uninstall-", StringComparison.Ordinal))
                    throw new InvalidOperationException("请从 Windows 的已安装应用中启动卸载。");
                ScheduleCleanup(temporaryCopy, Process.GetCurrentProcess().Id);
                Uninstall();
                MessageBox.Show("已卸载文件夹管理器。", Product);
                return 0;
            }

            bool uninstall = args.Length == 1 && args[0] == "--uninstall";
            var prompt = uninstall ? "卸载文件夹管理器？搜索索引和个人设置会保留。" :
                "为当前 Windows 用户安装文件夹管理器 " + Version + "？\n\n安装位置\n" + InstallFolder;
            if (MessageBox.Show(prompt, Product, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return 0;

            if (uninstall)
            {
                var temp = Path.Combine(Path.GetTempPath(), "ProjectTabs-Uninstall-" + Guid.NewGuid().ToString("N") + ".exe");
                File.Copy(Assembly.GetExecutingAssembly().Location, temp);
                Process.Start(temp, "--remove-after " + Process.GetCurrentProcess().Id);
            }
            else
            {
                Install();
                if (MessageBox.Show("安装完成。现在打开文件夹管理器？", Product,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    Process.Start(AppPath);
            }
            return 0;
        }
        catch (Exception error)
        {
            if (args.Length != 0 && args[0] == "--self-test") return 1;
            MessageBox.Show(error.Message, Product, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static void CheckAppClosed()
    {
        foreach (var process in Process.GetProcessesByName("ProjectTabs"))
        using (process)
        {
            try
            {
                if (string.Equals(process.MainModule.FileName, AppPath, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("请右键单击托盘中的文件夹管理器，选择“退出”后重试。");
            }
            catch (System.ComponentModel.Win32Exception) { }
            catch (InvalidOperationException) { }
        }
    }

    private static void Install()
    {
        CheckAppClosed();
        WritePayload(InstallFolder);
        ReplaceFile(SetupPath, path => File.Copy(Assembly.GetExecutingAssembly().Location, path));
        CreateShortcut(Shortcut, AppPath);
        using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", Product);
            key.SetValue("DisplayVersion", Version);
            key.SetValue("InstallLocation", InstallFolder);
            key.SetValue("DisplayIcon", AppPath);
            key.SetValue("UninstallString", "\"" + SetupPath + "\" --uninstall");
            key.SetValue("NoModify", 1);
            key.SetValue("NoRepair", 1);
        }
    }

    private static void WritePayload(string folder)
    {
        Directory.CreateDirectory(folder);
        ReplaceFile(Path.Combine(folder, "ProjectTabs.exe"), path => {
            using (var source = Assembly.GetExecutingAssembly().GetManifestResourceStream("ProjectTabs.exe"))
            using (var target = File.Create(path))
                source.CopyTo(target);
        });
    }

    private static void ReplaceFile(string destination, Action<string> write)
    {
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            write(temp);
            if (File.Exists(destination)) File.Replace(temp, destination, null);
            else File.Move(temp, destination);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static void CreateShortcut(string shortcut, string target)
    {
        UseShortcut(shortcut, link => {
            link.TargetPath = target;
            link.WorkingDirectory = Path.GetDirectoryName(target);
            link.Description = Product;
            link.Save();
        });
    }

    private static void UseShortcut(string path, Action<dynamic> use)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        dynamic link = null;
        try { link = shell.CreateShortcut(path); use(link); }
        finally
        {
            if (link != null) Marshal.ReleaseComObject((object)link);
            Marshal.ReleaseComObject((object)shell);
        }
    }

    private static void WaitForExit(int pid)
    {
        Process process;
        try { process = Process.GetProcessById(pid); }
        catch (ArgumentException) { return; }
        using (process)
            if (!process.WaitForExit(10000)) throw new IOException("卸载程序仍在运行，请重试。");
    }

    private static void Uninstall()
    {
        CheckAppClosed();
        RemoveFolderAssociation();
        foreach (var path in new[] { Shortcut,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Product + ".lnk"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), Product + ".lnk") })
        {
            if (!File.Exists(path)) continue;
            UseShortcut(path, link => {
                if (string.Equals((string)link.TargetPath, AppPath, StringComparison.OrdinalIgnoreCase)) File.Delete(path);
            });
        }
        File.Delete(AppPath);
        File.Delete(SetupPath);
        if (Directory.Exists(InstallFolder) && !Directory.EnumerateFileSystemEntries(InstallFolder).Any())
            Directory.Delete(InstallFolder);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
    }

    private static void RemoveFolderAssociation()
    {
        const string verb = "ProjectTabs.OpenFolder";
        foreach (var type in new[] { "Directory", "Drive" })
        using (var shell = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + type + @"\shell", true))
        {
            if (shell == null) continue;
            string command;
            using (var key = shell.OpenSubKey(verb + @"\command"))
                command = key == null ? null : key.GetValue("") as string;
            if (command == null || !command.StartsWith("\"" + AppPath + "\" ", StringComparison.OrdinalIgnoreCase)) continue;
            ProjectTabs.FolderDefaults.Restore(shell);
            shell.DeleteSubKeyTree(verb, false);
        }
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
    }

    private static void ScheduleCleanup(string temp, int pid)
    {
        // The running temporary uninstaller can only be removed after this process exits.
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            "-NoProfile -NonInteractive -Command \"try { Wait-Process -Id " + pid + " -ErrorAction SilentlyContinue } finally { [IO.File]::Delete([Environment]::GetEnvironmentVariable('PROJECTTABS_UNINSTALL_TEMP')) }\"")
            { UseShellExecute = false, CreateNoWindow = true };
        info.EnvironmentVariables["PROJECTTABS_UNINSTALL_TEMP"] = temp;
        Process.Start(info);
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr first, IntPtr second);
}
