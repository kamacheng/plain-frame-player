// Compiled only by VerifySetup.ps1. Map the registry to memory and all shell folders to a unique test directory.
#if REVIEW_SETUP
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace PlainFrameSetup
{
    internal sealed class ReviewRegistry : IDisposable
    {
        private readonly Dictionary<string, object> _values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ReviewRegistry> _keys = new Dictionary<string, ReviewRegistry>(StringComparer.OrdinalIgnoreCase);
        public static readonly ReviewRegistry CurrentUser = new ReviewRegistry();
        public ReviewRegistry CreateSubKey(string name)
        {
            var key = this;
            foreach (string piece in name.Split('\\'))
            {
                if (!key._keys.ContainsKey(piece)) key._keys[piece] = new ReviewRegistry();
                key = key._keys[piece];
            }
            return key;
        }
        public ReviewRegistry OpenSubKey(string name, bool write = false)
        {
            var key = this;
            foreach (string piece in name.Split('\\'))
                if (!key._keys.TryGetValue(piece, out key)) return null;
            return key;
        }
        public void DeleteSubKeyTree(string name, bool throwOnMissing)
        {
            int split = name.LastIndexOf('\\');
            var parent = split < 0 ? this : OpenSubKey(name.Substring(0, split));
            if (parent != null) parent._keys.Remove(name.Substring(split + 1));
        }
        public void SetValue(string name, object value, params RegistryValueKind[] type) { _values[name] = value; }
        public object GetValue(string name) { object value; return _values.TryGetValue(name, out value) ? value : null; }
        public void DeleteValue(string name, bool throwOnMissing) { _values.Remove(name); }
        public void Dispose() { }
    }

    internal static class SetupReview
    {
        private static string _lab;
        private static string _renders;
        private static string _phase;
        private static bool _english;
        private static string _target;
        private static SetupWindow _window;
        private static readonly string Self = SetupEngine.GetSelfExePath();

        internal static string Folder(Environment.SpecialFolder folder) { return Path.Combine(_lab, "shell", folder.ToString()); }
        private static void Log(string line) { File.AppendAllText(Path.Combine(_lab, "result.log"), _phase + " " + line + Environment.NewLine); }
        private static void Check(bool condition, string detail)
        {
            if (!condition) throw new InvalidOperationException(detail);
            Log("OK " + detail);
        }
        private static void Click(string control)
        {
            var button = _window.Get<Button>(control);
            if (!button.IsVisible || !button.IsEnabled) throw new InvalidOperationException("Inactive " + control);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        private static async Task Shot(string name)
        {
            await Task.Delay(295);
            _window.UpdateLayout();
            var view = (Grid)_window.Content;
            var image = new RenderTargetBitmap((int)Math.Round(view.ActualWidth), (int)Math.Round(view.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            image.Render(view);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using (var output = File.Create(Path.Combine(_renders, name + ".png"))) png.Save(output);
        }
        private static async Task Act(bool expectFailure, string capture)
        {
            Click("Action");
            if (capture != null) await Shot(capture + "-progress");
            var watch = Stopwatch.StartNew();
            while (!_window.Get<Button>("Close").IsEnabled && watch.Elapsed.TotalSeconds < 110) await Task.Delay(50);
            Check(_window.Get<Button>("Close").IsEnabled, "Operation returned");
            Check(_window.Get<Viewbox>("DoneIcon").IsVisible == !expectFailure,
                _window.Get<TextBlock>("State").Text + " " + _window.Get<TextBlock>("Message").Text);
            if (capture != null) await Shot(capture + "-result");
        }

        private static async Task ReviewAsync(bool remove, bool purge)
        {
            var registry = ReviewRegistry.CurrentUser;
            var desktop = SetupEngine.DesktopLink;
            var player = Path.Combine(_target, "app", "PlainFrame.exe");
            var uninstaller = Path.Combine(_target, "Uninstall.exe");
            var config = Path.Combine(Folder(Environment.SpecialFolder.ApplicationData), SetupEngine.AppName, "settings.json");
            var start = Path.Combine(Folder(Environment.SpecialFolder.Programs), SetupEngine.AppName, "Plain Frame.lnk");
            var other = Path.Combine(_target, "app", "independent.mp4");
            var modified = Path.Combine(_target, "app", "icon.ico");
            var alt = Path.Combine(Path.GetDirectoryName(config), "unrelated.txt");
            if (remove)
            {
                Check(String.Equals(Self, uninstaller, StringComparison.OrdinalIgnoreCase), "Testing only the fixture uninstaller");
                registry.CreateSubKey(SetupEngine.AppRegKey).SetValue("InstallDir", _target);
                registry.CreateSubKey(SetupEngine.UninstKey).SetValue("DisplayName", "Plain Frame");
                registry.CreateSubKey(@"Software\RegisteredApplications").SetValue(SetupEngine.RegAppName, SetupEngine.CapKey);
            }
            _window = new SetupWindow(remove)
            {
                ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -25000, Top = -23000
            };
            _window.Show();
            if (remove)
            {
                var box = _window.Get<CheckBox>("Purge");
                Check(box.IsChecked == false, "Keep preferences by default");
                string shot = _english ? "en-uninstall" : "uninstall";
                await Shot(shot);
                Click("Tone");
                box.IsChecked = true;
                await Shot(shot + "-purge-dark");
                box.IsChecked = purge;
                Click("Tone");
                await Act(false, shot);
                Check(!File.Exists(player) && !File.Exists(Path.Combine(_target, "PlainFrame.exe")), "Removed installed application files");
                Check(!File.Exists(start) && !File.Exists(desktop), "Removed only installation shortcuts");
                Check(!SetupEngine.VideoFormatsRegistered() && registry.OpenSubKey(SetupEngine.UninstKey) == null, "Removed application registration");
                Check(File.Exists(config) == !purge && File.Exists(alt), "Delete only the requested preferences");
                if (!purge)
                    Check(File.ReadAllText(other) == "my video" && File.ReadAllText(modified) == "custom", "Kept unrelated and modified files");
            }
            else
            {
                string shot = _english ? "en-setup" : "setup";
                var folder = _window.Get<TextBox>("Folder");
                Check(!SetupEngine.IsAlreadyInstalled(_target), "Clean target");
                // Demonstrate a manually entered destination. Only _target below is used for I/O.
                folder.Text = @"C:\Apps\Plain Frame";
                await Shot(shot);
                Click("Tone");
                _window.Get<CheckBox>("Formats").IsChecked = false;
                await Shot(shot + "-dark");
                Click("Tone");
                _window.Get<CheckBox>("Formats").IsChecked = !purge;
                folder.Text = _target;
                if (!purge)
                {
                    folder.Text = "relative";
                    await Act(true, null);
                    await Shot(shot + "-error");
                    Click("Action");
                    folder.Text = _target;
                }
                await Act(false, shot);
                Check(File.Exists(player) && File.Exists(uninstaller), "Installed player and stub");
                Check(File.Exists(desktop) && File.Exists(start), "Created fixture shortcuts");
                Check(SetupEngine.VideoFormatsRegistered() == !purge, "Registration switch works");
                Check(SetupEngine.GetDefaultInstallDir() == _target, "Registered install location");
                if (!purge)
                {
                    var types = registry.OpenSubKey(SetupEngine.CapKey + @"\FileAssociations");
                    Check(SetupEngine.MajorVideoExts.All(ext => (string)types.GetValue(ext) == SetupEngine.ProgId), "Registered all video extensions");
                }
                Directory.CreateDirectory(Path.GetDirectoryName(config));
                File.WriteAllText(config, "single resume point");
                File.WriteAllText(alt, "keep");
                if (!purge)
                {
                    File.WriteAllText(other, "my video");
                    _window.Close();
                    _window = new SetupWindow(false)
                    {
                        ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -25000, Top = -23000
                    };
                    _window.Show();
                    Check(_window.Get<TextBlock>("ActionLabel").Text == "更新安装", "Upgrade offered");
                    await Shot("setup-update");
                    using (File.Open(uninstaller, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        await Act(true, null);
                        Check(File.Exists(player) && File.Exists(uninstaller) && File.Exists(Path.Combine(_target, "PlainFrame.exe")),
                            "File lock during upgrade rolled back");
                        Click("Action");
                    }
                    await Act(false, null);
                    Check(File.ReadAllText(other) == "my video" && File.ReadAllText(config) == "single resume point", "Upgrade preserves data");
                    Check(!Directory.GetDirectories(_target, ".pf-stage-*").Any(), "No temporary stages left");
                    File.WriteAllText(modified, "custom");
                }
            }
            _window.Close();
        }

        [STAThread]
        public static int Main(string[] args)
        {
            _lab = Path.GetFullPath(Environment.GetEnvironmentVariable("PF_LAB"));
            _phase = args[0];
            _english = _phase.EndsWith("-en");
            if (!Path.GetFileName(_lab).StartsWith("setup-lab-") ||
                !Self.StartsWith(_lab + "\\", StringComparison.OrdinalIgnoreCase)) return 3;
            _renders = Path.Combine(Directory.GetParent(_lab).FullName, "renders");
            Directory.CreateDirectory(_renders);
            _target = Path.Combine(_lab, _english ? "English" : "中文 [test]", "Plain Frame");
            var culture = new CultureInfo(_english ? "en-US" : "zh-CN");
            Thread.CurrentThread.CurrentCulture = Thread.CurrentThread.CurrentUICulture = culture;
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Startup += async delegate
            {
                try
                {
                    await ReviewAsync(_phase.StartsWith("remove"), _english);
                    Log("PASS");
                    app.Shutdown(0);
                }
                catch (Exception ex)
                {
                    Log(ex.ToString());
                    app.Shutdown(1);
                }
            };
            return app.Run();
        }
    }
}
#endif
