// Plain Frame - White film single-page Installer & Uninstaller
// Compiled as 64-bit WPF (.NET Framework 4.8 inbox, zero external runtime dependencies).
// Payload format: [PE stub][ZIP archive][Int64 payloadOffset][ASCII "PFSETUP1"].
// Only the installed Uninstall.exe (stub without payload) enters uninstall mode.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Markup;
using System.Windows.Automation;
#if REVIEW_SETUP
using Registry = PlainFrameSetup.ReviewRegistry;
#endif
using Microsoft.Win32;

[assembly: AssemblyTitle("Plain Frame Setup")]
[assembly: AssemblyDescription("Plain Frame Installer")]
[assembly: AssemblyProduct("Plain Frame")]
[assembly: AssemblyCompany("Plain Frame")]

namespace PlainFrameSetup
{
    internal static class Native
    {
        public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        public const int DWMWA_BORDER_COLOR = 34;
        public const uint DWMWCP_ROUND = 2;

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref uint val, int size);

        [DllImport("shell32.dll")]
        public static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

        public static void NotifyShellAssocChanged()
        {
#if !REVIEW_SETUP
            SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
#endif
        }

        [ComImport]
        [Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink { }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
            void Resolve(IntPtr hwnd, int fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        public static void RemoveShortcut(string path, string expectedTarget)
        {
            if (!File.Exists(path)) return;
            var link = (IShellLinkW)new ShellLink();
            try
            {
                ((IPersistFile)link).Load(path, 0);
                var buffer = new StringBuilder(1024);
                link.GetPath(buffer, buffer.Capacity, IntPtr.Zero, 4);
                if (String.Equals(buffer.ToString(), expectedTarget, StringComparison.OrdinalIgnoreCase))
                    File.Delete(path);
            }
            catch (COMException) { /* Not a link that belongs to us. */ }
            finally { Marshal.FinalReleaseComObject(link); }
        }

        public static void CreateShortcut(string lnkPath, string targetPath, string workingDir, string iconPath, string description)
        {
            string dir = System.IO.Path.GetDirectoryName(lnkPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var link = (IShellLinkW)new ShellLink();
            try
            {
                link.SetPath(targetPath);
                link.SetWorkingDirectory(workingDir);
                if (!string.IsNullOrEmpty(iconPath)) link.SetIconLocation(iconPath, 0);
                if (!string.IsNullOrEmpty(description)) link.SetDescription(description);
                ((IPersistFile)link).Save(lnkPath, false);
            }
            finally { Marshal.FinalReleaseComObject(link); }
        }
    }

    internal sealed class SubStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _offset;
        private readonly long _length;
        private long _pos;

        public SubStream(Stream inner, long offset, long length)
        {
            _inner = inner;
            _offset = offset;
            _length = length;
            _inner.Seek(offset, SeekOrigin.Begin);
        }

        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return true; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { return _length; } }
        public override long Position
        {
            get { return _pos; }
            set { Seek(value, SeekOrigin.Begin); }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            long rem = _length - _pos;
            if (rem <= 0) return 0;
            if (count > rem) count = (int)rem;
            _inner.Seek(_offset + _pos, SeekOrigin.Begin);
            int read = _inner.Read(buffer, offset, count);
            _pos += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long target = origin == SeekOrigin.Begin ? offset
                : origin == SeekOrigin.Current ? _pos + offset
                : _length + offset;
            if (target < 0) target = 0;
            if (target > _length) target = _length;
            _pos = target;
            _inner.Seek(_offset + _pos, SeekOrigin.Begin);
            return _pos;
        }

        public override void Flush() { }
        public override void SetLength(long value) { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
    }

    internal static class SetupEngine
    {
        public const string AppName = "Plain Frame";
        public const string RegAppName = "PlainFrame";
        public const string AppRegKey = @"Software\Plain Frame";
        public const string CapKey = @"Software\Plain Frame\Capabilities";
        public const string UninstKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\PlainFrame";
        public const string ProgId = "PlainFrame.Video";
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("PFSETUP1");

        public static readonly string[] MajorVideoExts = new[]
        {
            ".mp4", ".mkv", ".mov", ".avi", ".webm", ".wmv", ".m4v", ".flv",
            ".ts", ".m2ts", ".mts", ".mpg", ".mpeg", ".rmvb", ".3gp", ".vob", ".ogv"
        };

        public static string GetAppVersion()
        {
            var ver = Assembly.GetExecutingAssembly().GetName().Version;
            return ver.ToString(3);
        }

        public static string GetSelfExePath()
        {
            return Process.GetCurrentProcess().MainModule.FileName;
        }

        public static bool TryFindPayload(string exePath, out long payloadOffset, out long payloadLength)
        {
            payloadOffset = 0;
            payloadLength = 0;
            try
            {
                using (var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (fs.Length < 16) return false;
                    fs.Seek(-16, SeekOrigin.End);
                    byte[] tail = new byte[16];
                    if (fs.Read(tail, 0, 16) != 16) return false;
                    for (int i = 0; i < 8; i++)
                    {
                        if (tail[8 + i] != Magic[i]) return false;
                    }
                    long off = BitConverter.ToInt64(tail, 0);
                    long len = fs.Length - 16 - off;
                    if (off <= 0 || len <= 0) return false;
                    payloadOffset = off;
                    payloadLength = len;
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        public static string GetDefaultInstallDir()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(AppRegKey))
                {
                    if (key != null)
                    {
                        string existing = key.GetValue("InstallDir") as string;
                        if (!string.IsNullOrWhiteSpace(existing)) return existing;
                    }
                }
            }
            catch { }
            return System.IO.Path.Combine(
                SpecialFolder(Environment.SpecialFolder.LocalApplicationData),
                "Programs",
                AppName);
        }

        public static bool IsAlreadyInstalled(string dir)
        {
            return File.Exists(System.IO.Path.Combine(dir, "app", "PlainFrame.exe"));
        }

        public static void StopRunningInstances(string directory)
        {
            string player = System.IO.Path.Combine(directory, "app", "PlainFrame.exe");
            foreach (var process in Process.GetProcessesByName("PlainFrame"))
            using (process)
            {
                string path;
                try { path = process.MainModule.FileName; }
                catch { continue; }
                if (!String.Equals(player, path, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    process.CloseMainWindow();
                    if (!process.WaitForExit(4000))
                        throw new IOException(CultureInfo.CurrentUICulture.Name.StartsWith("zh")
                            ? "请先关闭正在运行的 Plain Frame。" : "Close Plain Frame before continuing.");
                }
                catch (InvalidOperationException) { /* Exited before the close request. */ }
            }
        }

        public static bool VideoFormatsRegistered()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications"))
                return key != null && String.Equals(key.GetValue(RegAppName) as string, CapKey, StringComparison.OrdinalIgnoreCase);
        }

        public static string DesktopLink
        {
            get { return System.IO.Path.Combine(SpecialFolder(Environment.SpecialFolder.DesktopDirectory), AppName + ".lnk"); }
        }

        public static string SpecialFolder(Environment.SpecialFolder name)
        {
#if REVIEW_SETUP
            return SetupReview.Folder(name);
#else
            return Environment.GetFolderPath(name);
#endif
        }

        public static void Install(string targetDir, bool createDesktopShortcut, bool registerVideoFormats,
                                   Action<double, string> reportProgress, bool isZh)
        {
            targetDir = SetupFiles.Normalize(targetDir);
            long total = SetupFiles.Deploy(targetDir, false, reportProgress, isZh);
            string uninstExe = System.IO.Path.Combine(targetDir, "Uninstall.exe");
            string appExe = System.IO.Path.Combine(targetDir, "app", "PlainFrame.exe");
            string iconIco = System.IO.Path.Combine(targetDir, "app", "icon.ico");
            string workDir = System.IO.Path.Combine(targetDir, "app");
            reportProgress(.92, isZh ? "正在创建快捷方式…" : "Creating shortcuts…");
            string smDir = System.IO.Path.Combine(SpecialFolder(Environment.SpecialFolder.Programs), AppName);
            Native.CreateShortcut(System.IO.Path.Combine(smDir, AppName + ".lnk"), appExe, workDir, iconIco, AppName);
            Native.CreateShortcut(System.IO.Path.Combine(smDir, "Uninstall " + AppName + ".lnk"), uninstExe, targetDir, iconIco, "Uninstall " + AppName);
            if (createDesktopShortcut) Native.CreateShortcut(DesktopLink, appExe, workDir, iconIco, AppName);
            else Native.RemoveShortcut(DesktopLink, appExe);

            reportProgress(.97, isZh ? "正在登记应用…" : "Registering application…");
            WriteRegistry(targetDir, appExe, iconIco, uninstExe, total, registerVideoFormats);
            reportProgress(1, isZh ? "安装完成" : "Installed");
        }

        public static void SilentUpdate(string targetDir, int waitPid, bool isPortable, bool relaunch, bool cleanupSelf)
        {
            targetDir = SetupFiles.Normalize(targetDir);
            if (!IsAlreadyInstalled(targetDir)) throw new DirectoryNotFoundException(targetDir);
            if (waitPid > 0)
            {
                try
                {
                    using (var parent = Process.GetProcessById(waitPid))
                        if (!parent.HasExited) parent.WaitForExit(5000);
                }
                catch (ArgumentException) { }
            }
            long total = SetupFiles.Deploy(targetDir, isPortable, delegate { }, false);
            string appExe = System.IO.Path.Combine(targetDir, "app", "PlainFrame.exe");
            if (!isPortable)
            {
                string icon = System.IO.Path.Combine(targetDir, "app", "icon.ico");
                string uninstall = System.IO.Path.Combine(targetDir, "Uninstall.exe");
                WriteRegistry(targetDir, appExe, icon, uninstall, total, VideoFormatsRegistered());
            }
            if (relaunch) Process.Start(new ProcessStartInfo(appExe)
            {
                WorkingDirectory = System.IO.Path.GetDirectoryName(appExe),
                UseShellExecute = true
            });
            if (cleanupSelf) SetupFiles.CleanOwnImageOnExit(false);
        }

        private static void WriteRegistry(string installDir, string appExe, string iconIco, string uninstExe, long sizeBytes, bool registerVideos)
        {
            string version = GetAppVersion();
            int sizeKb = (int)Math.Max(1, sizeBytes / 1024);

            using (var k = Registry.CurrentUser.CreateSubKey(AppRegKey))
            {
                k.SetValue("InstallDir", installDir);
            }

            using (var u = Registry.CurrentUser.CreateSubKey(UninstKey))
            {
                u.SetValue("DisplayName", AppName);
                u.SetValue("DisplayVersion", version);
                u.SetValue("Publisher", AppName);
                u.SetValue("DisplayIcon", iconIco);
                u.SetValue("InstallLocation", installDir);
                u.SetValue("UninstallString", "\"" + uninstExe + "\"");
                u.SetValue("QuietUninstallString", "\"" + uninstExe + "\" /S");
                u.SetValue("NoModify", 1, RegistryValueKind.DWord);
                u.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                u.SetValue("EstimatedSize", sizeKb, RegistryValueKind.DWord);
            }

            if (registerVideos)
            {
                string openCmd = "\"" + appExe + "\" \"%1\"";
                string iconVal = iconIco + ",0";

                using (var p = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ProgId))
                {
                    p.SetValue("", "Plain Frame Video");
                    using (var ic = p.CreateSubKey("DefaultIcon")) ic.SetValue("", iconVal);
                    using (var cm = p.CreateSubKey(@"shell\open\command")) cm.SetValue("", openCmd);
                }

                using (var a = Registry.CurrentUser.CreateSubKey(@"Software\Classes\Applications\PlainFrame.exe"))
                {
                    a.SetValue("FriendlyAppName", AppName);
                    using (var ic = a.CreateSubKey("DefaultIcon")) ic.SetValue("", iconVal);
                    using (var cm = a.CreateSubKey(@"shell\open\command")) cm.SetValue("", openCmd);
                    using (var st = a.CreateSubKey("SupportedTypes"))
                    {
                        foreach (string ext in MajorVideoExts) st.SetValue(ext, "");
                    }
                }

                using (var cap = Registry.CurrentUser.CreateSubKey(CapKey))
                {
                    cap.SetValue("ApplicationName", AppName);
                    cap.SetValue("ApplicationDescription", "Minimal local video player");
                    cap.SetValue("ApplicationIcon", iconVal);
                    using (var fa = cap.CreateSubKey("FileAssociations"))
                    {
                        foreach (string ext in MajorVideoExts)
                        {
                            fa.SetValue(ext, ProgId);
                            using (var owp = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ext + @"\OpenWithProgids"))
                            {
                                owp.SetValue(ProgId, "");
                            }
                        }
                    }
                }

                using (var regApps = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
                {
                    regApps.SetValue(RegAppName, CapKey);
                }

                Native.NotifyShellAssocChanged();
            }
            else if (VideoFormatsRegistered()) RemoveAssociations();
        }

        public static void Uninstall(string installDir, bool removePreferences, Action<double, string> reportProgress, bool isZh)
        {
            installDir = SetupFiles.Normalize(installDir);
            SetupFiles.Remove(installDir, reportProgress, isZh);
            reportProgress(.93, isZh ? "正在移除快捷方式…" : "Removing shortcuts…");
            string appExe = System.IO.Path.Combine(installDir, "app", "PlainFrame.exe");
            string uninst = System.IO.Path.Combine(installDir, "Uninstall.exe");
            string menuDir = System.IO.Path.Combine(SpecialFolder(Environment.SpecialFolder.Programs), AppName);
            Native.RemoveShortcut(DesktopLink, appExe);
            Native.RemoveShortcut(System.IO.Path.Combine(menuDir, AppName + ".lnk"), appExe);
            Native.RemoveShortcut(System.IO.Path.Combine(menuDir, "Uninstall " + AppName + ".lnk"), uninst);
            SetupFiles.RemoveIfEmpty(menuDir);

            if (removePreferences)
            {
                string folder = System.IO.Path.Combine(SpecialFolder(Environment.SpecialFolder.ApplicationData), AppName);
                if (Directory.Exists(folder) && (File.GetAttributes(folder) & FileAttributes.ReparsePoint) == 0)
                {
                    File.Delete(System.IO.Path.Combine(folder, "settings.json"));
                    SetupFiles.RemoveIfEmpty(folder);
                }
            }
            using (var app = Registry.CurrentUser.OpenSubKey(AppRegKey))
            {
                if (app != null && String.Equals(app.GetValue("InstallDir") as string, installDir, StringComparison.OrdinalIgnoreCase))
                {
                    RemoveAssociations();
                    TryDeleteSubKeyTree(UninstKey);
                    TryDeleteSubKeyTree(AppRegKey);
                }
            }
            reportProgress(1, isZh ? "卸载完成" : "Uninstalled");
        }

        private static void RemoveAssociations()
        {
            using (var names = Registry.CurrentUser.OpenSubKey(@"Software\RegisteredApplications", true))
            {
                if (names != null && String.Equals(names.GetValue(RegAppName) as string, CapKey, StringComparison.OrdinalIgnoreCase))
                    names.DeleteValue(RegAppName, false);
            }
            TryDeleteSubKeyTree(CapKey);
            TryDeleteSubKeyTree(@"Software\Classes\" + ProgId);
            TryDeleteSubKeyTree(@"Software\Classes\Applications\PlainFrame.exe");
            foreach (string ext in MajorVideoExts)
            {
                using (var open = Registry.CurrentUser.OpenSubKey(@"Software\Classes\" + ext + @"\OpenWithProgids", true))
                {
                    if (open != null) open.DeleteValue(ProgId, false);
                }
            }
            Native.NotifyShellAssocChanged();
        }

        private static void TryDeleteSubKeyTree(string subKey)
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(subKey, false); } catch { }
        }
    }

    internal sealed class SetupWindow : Window
    {
        private readonly Grid _view;
        private readonly bool _zh;
        private readonly bool _uninstall;
        private string _location;
        private bool _dark;
        private bool _busy;
        private bool _complete;
        private bool _failed;
        private bool _formats;
        private int _percent;

        private string TextFor(string chinese, string english) { return _zh ? chinese : english; }
        internal T Get<T>(string name) where T : FrameworkElement { return (T)_view.FindName(name); }
        private void Text(string name, string value) { Get<TextBlock>(name).Text = value; }
        private void ShowPart(string name, bool show) { Get<FrameworkElement>(name).Visibility = show ? Visibility.Visible : Visibility.Collapsed; }
        private static Color Colour(string value) { return (Color)ColorConverter.ConvertFromString(value); }

        public SetupWindow(bool uninstall)
        {
            _uninstall = uninstall;
            _zh = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            _location = uninstall ? System.IO.Path.GetDirectoryName(SetupEngine.GetSelfExePath()) : SetupEngine.GetDefaultInstallDir();
            Title = uninstall ? TextFor("卸载 Plain Frame", "Uninstall Plain Frame") : TextFor("安装 Plain Frame", "Install Plain Frame");
            Width = 506;
            Height = 430;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Brushes.Transparent;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);
            using (var input = Assembly.GetExecutingAssembly().GetManifestResourceStream("SetupView.xaml"))
                _view = (Grid)XamlReader.Load(input);
            Content = _view;

            SourceInitialized += delegate { SetFrame(); };
            Loaded += delegate
            {
                Enter(Get<Grid>("Body"), 170, 6);
                Enter(Get<Viewbox>("Mark"), 260, 9);
            };
            Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) { e.Cancel = _busy; };
            Closed += delegate
            {
                if (!_uninstall || !_complete) return;
                try { SetupFiles.CleanOwnImageOnExit(true); }
                catch (Exception ex) { Trace.WriteLine(ex); }
            };
            PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (!_busy && e.Key == Key.Escape) Close();
            };
            Get<Grid>("Caption").MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e)
            {
                if (e.ButtonState == MouseButtonState.Pressed) DragMove();
            };
            Get<Button>("Close").Click += delegate { Close(); };
            Get<Button>("Cancel").Click += delegate { Close(); };
            Get<Button>("Tone").Click += delegate
            {
                SetPalette(!_dark);
                Enter(Get<Viewbox>("Mark"), 180, 3);
            };
            Get<Button>("Browse").Click += Browse;
            Get<Button>("Action").Click += ActionClick;
            Get<Button>("Defaults").Click += delegate
            {
                try { Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=" + SetupEngine.RegAppName) { UseShellExecute = true }); }
                catch { try { Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true }); } catch { } }
            };
            Get<Button>("Close").ToolTip = TextFor("关闭", "Close");
            Get<Button>("Tone").ToolTip = TextFor("切换明暗", "Switch appearance");
            AutomationProperties.SetName(Get<Button>("Close"), TextFor("关闭", "Close"));
            AutomationProperties.SetName(Get<Button>("Tone"), TextFor("切换明暗", "Switch appearance"));
            AutomationProperties.SetName(Get<TextBox>("Folder"), TextFor("安装位置", "Installation folder"));
            Get<Button>("Cancel").Content = TextFor("取消", "Cancel");
            Get<Button>("Defaults").Content = TextFor("设置默认播放器  ↗", "Default apps  ↗");
            Text("CaptionText", uninstall ? TextFor("卸载程序", "Uninstall") : TextFor("安装程序", "Setup"));
            Text("Version", "v" + SetupEngine.GetAppVersion() + "     ·     Windows x64");
            Text("Location", TextFor("安装位置", "Install location"));
            Text("BrowseText", TextFor("更改", "Change"));
            Get<CheckBox>("Desktop").Content = TextFor("创建桌面快捷方式", "Create a desktop shortcut");
            Text("Register", String.Format(TextFor("注册 {0} 种视频格式", "Register {0} video formats"), SetupEngine.MajorVideoExts.Length));
            Text("FormatHint", TextFor("可在系统设置中选为默认播放器", "You can choose Plain Frame in Default apps."));
            Text("RemoveQuestion", TextFor("确定卸载 Plain Frame 吗？", "Uninstall Plain Frame?"));
            Text("RemoveDetails", TextFor("将移除程序文件和快捷方式。视频与截图会保留。", "Removes application files and shortcuts. Videos and screenshots stay."));
            Text("RemovePath", _location.Length > 52 ? System.IO.Path.GetPathRoot(_location) + "…\\" +
                System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(_location)) + "\\" + System.IO.Path.GetFileName(_location) : _location);
            Get<TextBlock>("RemovePath").ToolTip = _location;
            Text("PurgeLabel", TextFor("同时删除偏好设置和续播记录", "Also delete settings and the last playback position"));
            Get<CheckBox>("Purge").Checked += delegate { UpdatePurgeHint(); };
            Get<CheckBox>("Purge").Unchecked += delegate { UpdatePurgeHint(); };
            UpdatePurgeHint();
            if (!uninstall)
            {
                long bytes = SetupFiles.PayloadSize();
                Text("DiskSize", TextFor("约 ", "About ") + Math.Ceiling(bytes / 1048576d) + " MB");
                var path = Get<TextBox>("Folder");
                path.Text = _location;
                path.ToolTip = _location;
                path.TextChanged += delegate { _location = path.Text.Trim(); path.ToolTip = _location; UpdateAction(); };
                if (SetupEngine.IsAlreadyInstalled(_location))
                {
                    Get<CheckBox>("Desktop").IsChecked = File.Exists(SetupEngine.DesktopLink);
                    Get<CheckBox>("Formats").IsChecked = SetupEngine.VideoFormatsRegistered();
                }
            }
            else Get<Viewbox>("Mark").Opacity = .72;
            SetPalette(false);
            ShowForm();
        }

        private void SetFrame()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            uint dark = _dark ? 1u : 0u;
            uint round = Native.DWMWCP_ROUND;
            uint border = _dark ? 0x00333635u : 0x00D8DAD7u;
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, 4);
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_BORDER_COLOR, ref border, 4);
        }

        private void SetPalette(bool dark)
        {
            _dark = dark;
            _view.Resources["Ink"] = new SolidColorBrush(Colour(dark ? "#F4F5F1" : "#191D1B"));
            _view.Resources["OnInk"] = new SolidColorBrush(Colour(dark ? "#191D1B" : "#F9F9F6"));
            _view.Resources["Dim"] = new SolidColorBrush(Colour(dark ? "#B8BDB8" : "#606661"));
            _view.Resources["Line"] = new SolidColorBrush(Colour(dark ? "#27FFFFFF" : "#22191D1B"));
            _view.Resources["Soft"] = new SolidColorBrush(Colour(dark ? "#14FFFFFF" : "#0E191D1B"));
            _view.Resources["Rail"] = new SolidColorBrush(Colour(dark ? "#60FFFFFF" : "#47191D1B"));
            _view.Resources["Alert"] = new SolidColorBrush(Colour(dark ? "#EFAE9F" : "#953F32"));
            _view.Resources["Stock"] = new LinearGradientBrush(Colour(dark ? "#262A27" : "#FBFBF8"), Colour(dark ? "#141715" : "#EEEEE9"), 36);
            _view.Resources["Film"] = new LinearGradientBrush(new GradientStopCollection
            {
                new GradientStop(Colour(dark ? "#7E897F" : "#A8B0A9"), 0),
                new GradientStop(Colour(dark ? "#494F4B" : "#DBDED8"), .48),
                new GradientStop(Colour(dark ? "#343935" : "#A4ABA5"), 1)
            }, 72);
            SetFrame();
        }

        private static void Enter(FrameworkElement node, int ms, double offset)
        {
            var motion = new TranslateTransform();
            node.RenderTransform = motion;
            var duration = new Duration(TimeSpan.FromMilliseconds(ms));
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            motion.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(offset, 0, duration) { EasingFunction = ease });
            node.BeginAnimation(OpacityProperty, new DoubleAnimation(.12, node.Opacity, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        }

        private void UpdatePurgeHint()
        {
            bool purge = Get<CheckBox>("Purge").IsChecked == true;
            var hint = Get<TextBlock>("PurgeHint");
            hint.Text = purge ? TextFor("这些设置和播放进度将无法恢复。", "This removes your preferences and playback position permanently.")
                : TextFor("默认保留，重新安装后可继续使用。", "Keep them for the next time you install Plain Frame.");
            hint.SetResourceReference(TextBlock.ForegroundProperty, purge ? "Alert" : "Dim");
        }

        private void ShowForm()
        {
            _busy = _complete = _failed = false;
            ShowPart("InstallPane", !_uninstall);
            ShowPart("RemovePane", _uninstall);
            ShowPart("StatusPane", false);
            ShowPart("Defaults", false);
            ShowPart("Cancel", true);
            ShowPart("Actions", true);
            ShowPart("ActionArrow", !_uninstall);
            Get<Button>("Close").IsEnabled = true;
            Get<Button>("Action").SetResourceReference(Control.BackgroundProperty, _uninstall ? "Alert" : "Ink");
            UpdateAction();
        }

        private void UpdateAction()
        {
            bool update = !_uninstall && !String.IsNullOrWhiteSpace(_location) && SetupEngine.IsAlreadyInstalled(_location);
            Text("ActionLabel", _uninstall ? TextFor("确认卸载", "Uninstall") :
                update ? TextFor("更新安装", "Update") : TextFor("立即安装", "Install"));
            Get<Button>("Action").IsEnabled = !String.IsNullOrWhiteSpace(_location);
        }

        private void Browse(object sender, RoutedEventArgs e)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
            {
                dialog.Description = TextFor("选择 Plain Frame 的安装目录", "Choose the installation folder for Plain Frame");
                if (Directory.Exists(_location)) dialog.SelectedPath = _location;
                if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                string path = dialog.SelectedPath;
                if (!String.Equals(System.IO.Path.GetFileName(path), SetupEngine.AppName, StringComparison.OrdinalIgnoreCase) &&
                    !SetupEngine.IsAlreadyInstalled(path)) path = System.IO.Path.Combine(path, SetupEngine.AppName);
                Get<TextBox>("Folder").Text = path;
            }
        }

        private void Progress(int percent, string label)
        {
            if (!_busy || percent < _percent) return;
            _percent = percent;
            Text("Message", label);
            Text("Percent", percent.ToString(CultureInfo.InvariantCulture) + "%");
            var fill = (ScaleTransform)Get<Border>("ProgressFill").RenderTransform;
            fill.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(percent / 100d, TimeSpan.FromMilliseconds(125))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        }

        private void BeginWork()
        {
            _busy = true;
            _percent = 0;
            Get<Button>("Close").IsEnabled = false;
            Text("State", _uninstall ? TextFor("正在卸载", "Uninstalling") : TextFor("正在安装", "Installing"));
            foreach (var name in new[] { "InstallPane", "RemovePane", "DoneIcon", "Actions" }) ShowPart(name, false);
            foreach (var name in new[] { "StatusPane", "Progress", "Percent" }) ShowPart(name, true);
            var fill = (ScaleTransform)Get<Border>("ProgressFill").RenderTransform;
            fill.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            fill.ScaleX = 0;
            Progress(0, TextFor("正在准备…", "Getting ready…"));
            Enter(Get<Grid>("StatusPane"), 180, 7);
        }

        private void FinishWork(Exception error)
        {
            _busy = false;
            _failed = error != null;
            _complete = !_failed;
            Get<Button>("Close").IsEnabled = true;
            Get<Button>("Action").SetResourceReference(Control.BackgroundProperty, "Ink");
            ShowPart("Actions", true);
            ShowPart("StatusPane", true);
            ShowPart("Percent", false);
            ShowPart("Progress", false);
            ShowPart("DoneIcon", _complete);
            ShowPart("ActionArrow", !_uninstall && _complete);
            ShowPart("Cancel", !_uninstall || !_complete);
            ShowPart("Defaults", _complete && !_uninstall && _formats);
            Get<Button>("Cancel").Content = TextFor("关闭", "Close");
            string details;
            if (_failed)
            {
                Text("State", _uninstall ? TextFor("卸载未完成", "Uninstall incomplete") : TextFor("安装未完成", "Installation incomplete"));
                Text("ActionLabel", TextFor("返回", "Back"));
                details = error.GetBaseException().Message;
            }
            else if (_uninstall)
            {
                Text("State", TextFor("已卸载 Plain Frame", "Plain Frame uninstalled"));
                Text("ActionLabel", TextFor("完成", "Done"));
                details = Get<CheckBox>("Purge").IsChecked == true
                    ? TextFor("偏好设置和续播记录已删除。视频与截图已保留。", "Settings and playback position removed. Videos and screenshots are untouched.")
                    : TextFor("已保留偏好设置和续播记录，重新安装即可继续使用。", "Settings and playback position are saved for your next installation.");
            }
            else
            {
                Text("State", TextFor("安装完成", "Installation complete"));
                Text("ActionLabel", TextFor("启动 Plain Frame", "Launch Plain Frame"));
                details = _formats ? TextFor("现在可以打开视频，或将 Plain Frame 设为默认播放器。", "Open a video or choose Plain Frame as your default player.")
                    : TextFor("打开视频或将文件拖入播放器，即可开始观看。", "Open a video or drag it into the player to start watching.");
            }
            Text("Message", details);
            Get<TextBlock>("Message").ToolTip = details;
            Enter(Get<Grid>("StatusPane"), 180, 7);
            Enter(Get<Grid>("Actions"), 200, 5);
            Get<Button>("Action").Focus();
        }

        private async void ActionClick(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (_complete)
            {
                if (!_uninstall)
                {
                    try
                    {
                        string app = System.IO.Path.Combine(_location, "app");
                        Process.Start(new ProcessStartInfo(System.IO.Path.Combine(app, "PlainFrame.exe"))
                        {
                            WorkingDirectory = app, UseShellExecute = true
                        });
                    }
                    catch (Exception ex)
                    {
                        Text("State", TextFor("启动失败", "Unable to launch"));
                        ShowPart("DoneIcon", false);
                        Text("Message", ex.Message);
                        return;
                    }
                }
                Close();
                return;
            }
            if (_failed)
            {
                Get<Button>("Cancel").Content = TextFor("取消", "Cancel");
                Get<TextBlock>("Message").ToolTip = null;
                ShowForm();
                Enter(Get<Grid>("Body"), 165, 6);
                return;
            }

            bool desktop = Get<CheckBox>("Desktop").IsChecked == true;
            _formats = Get<CheckBox>("Formats").IsChecked == true;
            bool purge = Get<CheckBox>("Purge").IsChecked == true;
            BeginWork();
            try
            {
                _location = SetupFiles.Normalize(_location);
                int previous = -1;
                string lastMessage = null;
                Action<double, string> report = delegate(double fraction, string label)
                {
                    int percent = Math.Max(0, Math.Min(100, (int)Math.Floor(fraction * 100)));
                    if (percent == previous && lastMessage == label) return;
                    previous = percent;
                    lastMessage = label;
                    Dispatcher.BeginInvoke(new Action(delegate { Progress(percent, label); }));
                };
                await Task.Run(delegate
                {
                    if (_uninstall) SetupEngine.Uninstall(_location, purge, report, _zh);
                    else SetupEngine.Install(_location, desktop, _formats, report, _zh);
                });
                await Task.Delay(165);
                FinishWork(null);
            }
            catch (Exception ex) { FinishWork(ex); }
        }
    }



    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            string selfExe = SetupEngine.GetSelfExePath();
            string exeName = System.IO.Path.GetFileName(selfExe) ?? "";
            bool hasUninstallFlag = false;
            bool silent = false;
            bool purgeConfig = false;
            string updateDir = null;
            int waitPid = 0;
            bool isPortable = false;
            bool relaunch = false;
            bool cleanupSelf = false;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.Equals(a, "--uninstall", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a, "/uninstall", StringComparison.OrdinalIgnoreCase)) hasUninstallFlag = true;
                else if (string.Equals(a, "/S", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(a, "--silent", StringComparison.OrdinalIgnoreCase)) silent = true;
                else if (string.Equals(a, "--purge-config", StringComparison.OrdinalIgnoreCase)) purgeConfig = true;
                else if (string.Equals(a, "--portable", StringComparison.OrdinalIgnoreCase)) isPortable = true;
                else if (string.Equals(a, "--relaunch", StringComparison.OrdinalIgnoreCase)) relaunch = true;
                else if (string.Equals(a, "--cleanup-self", StringComparison.OrdinalIgnoreCase)) cleanupSelf = true;
                else if (string.Equals(a, "--update", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    updateDir = args[++i];
                }
                else if (string.Equals(a, "--wait-pid", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    int parsed;
                    if (int.TryParse(args[++i], out parsed)) waitPid = parsed;
                }
            }

            if (!string.IsNullOrWhiteSpace(updateDir))
            {
                try
                {
                    SetupEngine.SilentUpdate(updateDir, waitPid, isPortable, relaunch, cleanupSelf);
                    return 0;
                }
                catch (Exception ex)
                {
                    bool zh = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
                    MessageBox.Show(
                        (zh ? "自动更新失败：" : "Auto-update failed: ") + ex.Message,
                        "Plain Frame",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return 1;
                }
            }

            long pOff, pLen;
            bool hasPayload = SetupEngine.TryFindPayload(selfExe, out pOff, out pLen);
            bool uninstallMode = !hasPayload && String.Equals(exeName, "Uninstall.exe", StringComparison.OrdinalIgnoreCase);
            if ((hasUninstallFlag && !uninstallMode) || (!hasPayload && !uninstallMode))
            {
                if (!silent) MessageBox.Show(CultureInfo.CurrentUICulture.Name.StartsWith("zh")
                    ? "安装包不完整。请重新下载，或从安装目录运行 Uninstall.exe。"
                    : "Download setup again or run Uninstall.exe in the installation folder.", "Plain Frame");
                return 1;
            }

            if (uninstallMode && silent)
            {
                string dir = System.IO.Path.GetDirectoryName(selfExe) ?? SetupEngine.GetDefaultInstallDir();
                try
                {
                    SetupEngine.Uninstall(dir, purgeConfig, delegate { }, false);
                    SetupFiles.CleanOwnImageOnExit(true);
                    return 0;
                }
                catch { return 1; }
            }

            var app = new Application();
            var win = new SetupWindow(uninstallMode);
            app.Run(win);
            return 0;
        }
    }
}
