using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ProjectTabs
{
    internal static class WindowsAppearance
    {
        private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        private const string DwmKey = @"Software\Microsoft\Windows\DWM";
        private const int UseImmersiveDarkMode = 20;
        private const int CaptionColor = 35;
        private const int CaptionTextColor = 36;
        private const int DefaultColor = -1;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        internal static ContextMenu CreateContextMenu()
        {
            var menu = new ContextMenu();
            menu.SetResourceReference(Control.FontFamilyProperty, SystemFonts.MenuFontFamilyKey);
            menu.SetResourceReference(Control.FontSizeProperty, SystemFonts.MenuFontSizeKey);
            menu.SetResourceReference(Control.BackgroundProperty, "Panel");
            menu.SetResourceReference(Control.ForegroundProperty, "Ink");
            menu.SetResourceReference(Control.BorderBrushProperty, "Line");
            return menu;
        }

        internal static void Attach(Window window)
        {
            window.SetResourceReference(Control.FontFamilyProperty, SystemFonts.MessageFontFamilyKey);
            window.SetResourceReference(Control.FontSizeProperty, SystemFonts.MessageFontSizeKey);
            Apply(window, IntPtr.Zero);
            window.SourceInitialized += (sender, args) =>
            {
                var handle = new WindowInteropHelper(window).Handle;
                var source = HwndSource.FromHwnd(handle);
                Apply(window, handle);
                HwndSourceHook hook = (IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                {
                    if (message == 0x001A || message == 0x0015 || message == 0x031A || message == 0x0320)
                        window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => Apply(window, handle)));
                    return IntPtr.Zero;
                };
                if (source != null) source.AddHook(hook);
                window.Activated += (s, e) => Apply(window, handle);
                window.Deactivated += (s, e) => Apply(window, handle);
                window.Closed += (s, e) => { if (source != null && !source.IsDisposed) source.RemoveHook(hook); };
            };
        }

        private static void Apply(Window window, IntPtr handle)
        {
            var contrast = SystemParameters.HighContrast;
            var dark = !contrast && ReadSetting(PersonalizeKey, "AppsUseLightTheme",
                Luminance(SystemColors.WindowColor) < 0.179 ? 0 : 1) == 0;
            var glass = SystemParameters.WindowGlassColor;
            var fallback = glass.R | glass.G << 8 | glass.B << 16;
            var systemAccent = ReadSetting(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentColorMenu", fallback);
            var accent = Color.FromRgb((byte)systemAccent, (byte)(systemAccent >> 8), (byte)(systemAccent >> 16));
            ApplyPalette(window, dark, contrast, accent);

            if (handle == IntPtr.Zero) return;
            var systemDark = ReadSetting(PersonalizeKey, "SystemUsesLightTheme", dark ? 0 : 1) == 0;
            var colorTitle = window.IsActive && ReadSetting(DwmKey, "ColorPrevalence", 0) != 0;
            ApplyTitleBar(window, handle, dark, systemDark, contrast, colorTitle, accent);
        }

        private static void ApplyTitleBar(Window window, IntPtr handle, bool dark, bool systemDark, bool contrast, bool colorTitle, Color accent)
        {
            SetWindowAttribute(handle, UseImmersiveDarkMode, dark ? 1 : 0);
            int caption = DefaultColor;
            int text = DefaultColor;
            if (!contrast && colorTitle)
            {
                caption = ColorRef(accent);
                text = ColorRef(AccentForeground(accent));
            }
            else if (!contrast && dark != systemDark)
            {
                caption = ColorRef(((SolidColorBrush)window.Resources["Chrome"]).Color);
                text = ColorRef(((SolidColorBrush)window.Resources["Ink"]).Color);
            }
            SetWindowAttribute(handle, CaptionColor, caption);
            SetWindowAttribute(handle, CaptionTextColor, text);
        }

        private static void SetWindowAttribute(IntPtr handle, int attribute, int value)
        {
            DwmSetWindowAttribute(handle, attribute, ref value, sizeof(int));
        }

        private static int ColorRef(Color color) { return color.R | color.G << 8 | color.B << 16; }

        private static Color AccentForeground(Color color)
        {
            return Luminance(color) > 0.179 ? Colors.Black : Colors.White;
        }

        private static void ApplyPalette(Window window, bool dark, bool contrast, Color accent)
        {
            var surface = dark ? Rgb(0x202020) : Colors.White;
            var panel = dark ? Rgb(0x272727) : Rgb(0xF9F9F9);
            var chrome = dark ? Rgb(0x2C2C2C) : Rgb(0xF3F3F3);
            var ink = dark ? Rgb(0xF5F5F5) : Rgb(0x1B1B1B);
            var muted = dark ? Rgb(0xCBCBCB) : Rgb(0x565656);
            var line = dark ? Rgb(0x555555) : Rgb(0xD7D7D7);
            var hover = Blend(surface, ink, 0.075);
            var selected = Blend(surface, accent, dark ? 0.30 : 0.14);
            var onAccent = AccentForeground(accent);
            var focus = Blend(accent, ink, 0.45);

            if (contrast)
            {
                surface = panel = chrome = SystemColors.WindowColor;
                ink = muted = line = SystemColors.WindowTextColor;
                hover = surface;
                selected = accent = focus = SystemColors.HighlightColor;
                onAccent = SystemColors.HighlightTextColor;
            }

            // Project navigation uses a warm neutral panel with the Windows selection colour.
            Set(window, "ProjectPaper", contrast ? surface : dark ? Rgb(0x282827) : Rgb(0xF6F5F1));
            Set(window, "ProjectLine", contrast ? line : dark ? Rgb(0x444442) : Rgb(0xE6E5E0));
            Set(window, "ProjectMark", contrast ? ink : dark ? Rgb(0xF5B265) : Rgb(0x9C491B));
            Set(window, "Surface", surface);
            Set(window, "Panel", panel);
            Set(window, "Chrome", chrome);
            Set(window, "Ink", ink);
            Set(window, "Muted", muted);
            Set(window, "Line", line);
            Set(window, "Hover", hover);
            Set(window, "PlaceHover", contrast ? hover : Blend(surface, accent, dark ? 0.22 : 0.11));
            Set(window, "Pressed", selected);
            Set(window, "Selected", selected);
            Set(window, "SelectionText", contrast ? onAccent : ink);
            Set(window, "Accent", accent);
            Set(window, "AccentText", onAccent);
            Set(window, "Focus", focus);
            Set(window, SystemColors.WindowBrushKey, surface);
            Set(window, SystemColors.WindowTextBrushKey, ink);
            Set(window, SystemColors.ControlBrushKey, panel);
            Set(window, SystemColors.ControlTextBrushKey, ink);
            Set(window, SystemColors.MenuBrushKey, panel);
            Set(window, SystemColors.MenuTextBrushKey, ink);
            Set(window, SystemColors.HighlightBrushKey, selected);
            Set(window, SystemColors.HighlightTextBrushKey, contrast ? onAccent : ink);
            Set(window, SystemColors.InactiveSelectionHighlightBrushKey, selected);
            Set(window, SystemColors.InactiveSelectionHighlightTextBrushKey, contrast ? onAccent : ink);
        }

        private static void Set(Window window, object key, Color color)
        {
            var old = window.Resources.Contains(key) ? window.Resources[key] as SolidColorBrush : null;
            if (old != null && old.Color == color) return;
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            window.Resources[key] = brush;
        }

        private static int ReadSetting(string path, string name, int fallback)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(path))
                {
                    var value = key == null ? null : key.GetValue(name);
                    return value is int ? (int)value : fallback;
                }
            }
            catch (IOException) { return fallback; }
            catch (UnauthorizedAccessException) { return fallback; }
            catch (SecurityException) { return fallback; }
        }

        private static Color Rgb(int value) { return Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value); }

        private static Color Blend(Color first, Color second, double amount)
        {
            return Color.FromRgb((byte)(first.R + (second.R - first.R) * amount),
                (byte)(first.G + (second.G - first.G) * amount), (byte)(first.B + (second.B - first.B) * amount));
        }

        private static double Luminance(Color color)
        {
            return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
        }

        private static double Linear(byte channel)
        {
            double value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
    }

    public sealed class ShellIcon : Image
    {
        private static readonly ConcurrentDictionary<string, BitmapSource> Cache =
            new ConcurrentDictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);

        public static readonly DependencyProperty ItemPathProperty = DependencyProperty.Register(
            "ItemPath", typeof(string), typeof(ShellIcon), new PropertyMetadata(null, OnItemChanged));

        public static readonly DependencyProperty IsFolderProperty = DependencyProperty.Register(
            "IsFolder", typeof(bool), typeof(ShellIcon), new PropertyMetadata(true, OnItemChanged));

        public string ItemPath { get { return (string)GetValue(ItemPathProperty); } set { SetValue(ItemPathProperty, value); } }
        public bool IsFolder { get { return (bool)GetValue(IsFolderProperty); } set { SetValue(IsFolderProperty, value); } }

        public ShellIcon()
        {
            Width = Height = 16;
            VerticalAlignment = VerticalAlignment.Center;
            Loaded += (s, e) => LoadIcon();
        }

        private static void OnItemChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
        {
            var icon = (ShellIcon)target;
            if (icon.IsLoaded) icon.LoadIcon();
        }

        private async void LoadIcon()
        {
            string path = ItemPath;
            bool folder = IsFolder;
            var key = folder ? "folder:" + path : "extension:" + Path.GetExtension(path);
            BitmapSource image;
            if (!Cache.TryGetValue(key, out image))
            {
                Source = null;
                var dispatcher = Dispatcher;
                image = await Task.Run(() =>
                {
                    var loaded = folder && !string.IsNullOrEmpty(path) ? ReadShellIcon(path, true, false) : null;
                    loaded = loaded ?? ReadShellIcon(folder ? "folder" : "file" + Path.GetExtension(path), folder, true);
                    if (loaded != null)
                    {
                        if (Cache.Count >= 2048) Cache.Clear();
                        Cache.TryAdd(key, loaded);
                    }
                    return loaded;
                }).ConfigureAwait(false);
                if (!dispatcher.HasShutdownStarted)
                {
                    try { await dispatcher.InvokeAsync(() => SetIcon(path, folder, image), DispatcherPriority.Background).Task.ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                }
                return;
            }
            SetIcon(path, folder, image);
        }

        private void SetIcon(string path, bool folder, BitmapSource image)
        {
            if (IsLoaded && ItemPath == path && IsFolder == folder) Source = image;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ShellFileInfo
        {
            public IntPtr Icon;
            public int IconIndex;
            public uint Attributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr SHGetFileInfoW(string path, uint attributes, out ShellFileInfo info, uint size, uint flags);
        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);
        [DllImport("ole32.dll")]
        private static extern int CoInitializeEx(IntPtr reserved, uint mode);
        [DllImport("ole32.dll")]
        private static extern void CoUninitialize();

        private static BitmapSource ReadShellIcon(string path, bool folder, bool useAttributes)
        {
            const uint iconSmall = 0x101;
            const uint useFileAttributes = 0x10;
            int initialized = CoInitializeEx(IntPtr.Zero, 0);
            try
            {
                ShellFileInfo info;
                var result = SHGetFileInfoW(path, folder ? 0x10u : 0x80u, out info,
                    (uint)Marshal.SizeOf(typeof(ShellFileInfo)), iconSmall | (useAttributes ? useFileAttributes : 0));
                if (info.Icon == IntPtr.Zero) return null;
                try
                {
                    if (result == IntPtr.Zero) return null;
                    var bitmap = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bitmap.Freeze();
                    return bitmap;
                }
                finally { DestroyIcon(info.Icon); }
            }
            catch (ExternalException) { return null; }
            catch (ArgumentException) { return null; }
            finally { if (initialized >= 0) CoUninitialize(); }
        }
    }
}
