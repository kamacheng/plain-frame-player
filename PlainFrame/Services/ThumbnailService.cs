using System.Globalization;
using System.Runtime.InteropServices;
using PlainFrame.Interop;

namespace PlainFrame.Services;

/// <summary>
/// Seek-bar hover thumbnail preview powered by a lightweight second in-process libmpv context
/// attached to a rounded, cloaked Win32 popup HWND. Dynamically scales with per-monitor DPI
/// so preview size stays consistent across mixed 1080p / 2K / 4K displays.
/// </summary>
public sealed class ThumbnailService : IDisposable
{
    private const double ThumbWDip = 256.0;
    private const double DefaultVideoHDip = 144.0;
    private const double TimeHDip = 22.0;
    private const double FloatGapDip = 10.0;
    private const int MinSeekMs = 85;

    private static readonly Win32Native.WndProcDelegate StaticWndProc = Win32Native.DefWindowProcW;
    private static bool _classRegistered;
    private const string ClassName = "PlainFrameThumbHostClass";

    private IntPtr _hwnd;
    private LibMpvClient? _mpv;
    private bool _enabled;
    private bool _visible;
    private string? _loadedPath;
    private bool _fileReady;
    private bool _warming;
    private bool _hasFrame;
    private double _videoHDip = DefaultVideoHDip;
    private double _dpiScale = 1.0;
    private double _appliedOsdScale = -1.0;
    private long _lastSeekTicks;
    private double? _queuedT;
    private Timer? _followTimer;
    private bool _disposed;

    private double WinHDip => _videoHDip + TimeHDip;
    private int ThumbW => Math.Max(160, (int)Math.Round(ThumbWDip * _dpiScale));
    private int WinH => Math.Max(100, (int)Math.Round(WinHDip * _dpiScale));

    private void EnsureCreated()
    {
        if (_hwnd != IntPtr.Zero || _disposed) return;

        IntPtr hInst = Win32Native.GetModuleHandleW(null);
        if (!_classRegistered)
        {
            var wc = new Win32Native.WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<Win32Native.WNDCLASSEX>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(StaticWndProc),
                hInstance = hInst,
                hbrBackground = Win32Native.GetStockObject(4),
                lpszClassName = ClassName
            };
            Win32Native.RegisterClassExW(ref wc);
            _classRegistered = true;
        }

        _hwnd = Win32Native.CreateWindowExW(
            Win32Native.WS_EX_TOOLWINDOW | Win32Native.WS_EX_NOACTIVATE | Win32Native.WS_EX_TRANSPARENT | Win32Native.WS_EX_TOPMOST,
            ClassName,
            "",
            Win32Native.WS_POPUP | Win32Native.WS_CLIPSIBLINGS | Win32Native.WS_CLIPCHILDREN,
            -32000, -32000, ThumbW, WinH,
            IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);

        if (_hwnd == IntPtr.Zero) return;
        Win32Native.SetCornerPreference(_hwnd, Win32Native.DWMWCP_ROUND);
        Win32Native.SetBorderColor(_hwnd, 0x00444040); // subtle neutral cool-gray 1px rim for dark scenes
        Win32Native.SetCloaked(_hwnd, true);

        _mpv = new LibMpvClient();
        _mpv.FileLoaded += OnFileLoaded;
        _mpv.VideoReconfig += OnVideoReconfig;
        _mpv.PlaybackRestart += OnPlaybackRestart;
        try
        {
            _mpv.InitializeThumbnail(_hwnd, TimeHDip / WinHDip);
        }
        catch
        {
            _mpv.Dispose();
            _mpv = null;
        }
    }

    private void OnFileLoaded()
    {
        _fileReady = true;
        _hasFrame = false;
        FitAspect();
        if (_visible && _queuedT.HasValue) FlushSeek();
    }

    private void OnVideoReconfig() => FitAspect();

    private void OnPlaybackRestart()
    {
        if (!_warming) return;
        _warming = false;
        _hasFrame = true;
        _mpv?.SetPropertyFlag("pause", true);
        if (_visible && _queuedT.HasValue) FlushSeek();
        else if (!_visible) Hide();
    }

    private void FitAspect()
    {
        if (_mpv is null) return;
        double? ar = _mpv.GetPropertyDouble("video-params/aspect");
        if (ar is null || ar < 0.2 || ar > 6.0) return;
        double hDip = Math.Clamp(Math.Round(ThumbWDip / ar.Value), 84.0, 200.0);
        if (Math.Abs(hDip - _videoHDip) < 0.5) return;
        _videoHDip = hDip;
        _mpv.SetPropertyDouble("video-margin-ratio-bottom", TimeHDip / WinHDip);
    }

    private void SyncDpiFrom(IntPtr mainHwnd)
    {
        uint dpi = Win32Native.GetDpiForWindow(mainHwnd);
        double scale = dpi > 0 ? Math.Clamp(dpi / 96.0, 1.0, 4.0) : 1.0;
        _dpiScale = scale;

        if (_mpv is not null && Math.Abs(scale - _appliedOsdScale) > 0.01)
        {
            _appliedOsdScale = scale;
            _mpv.SetPropertyDouble("osd-font-size", Math.Round(15.5 * scale));
            _mpv.SetPropertyLong("osd-margin-y", (long)Math.Round(4.0 * scale));
        }
    }

    public void SyncFile(string? filePath)
    {
        if (string.IsNullOrEmpty(filePath))
        {
            _enabled = false;
            _loadedPath = null;
            _fileReady = false;
            _hasFrame = false;
            Hide();
            _mpv?.CommandAsync("stop");
            return;
        }

        _enabled = true;
        EnsureCreated();
        if (_mpv is null || string.Equals(_loadedPath, filePath, StringComparison.OrdinalIgnoreCase)) return;

        _loadedPath = filePath;
        _fileReady = false;
        _warming = false;
        _hasFrame = false;
        _mpv.CommandAsync("loadfile", filePath, "replace");
        _mpv.SetPropertyString("sid", "no");
        _mpv.SetPropertyString("aid", "no");
    }

    public void Seek(double seconds, int anchorScreenX, int oscTopScreenY, IntPtr mainHwnd, bool fullscreen)
    {
        if (!_enabled || _mpv is null || _hwnd == IntPtr.Zero) return;

        SyncDpiFrom(mainHwnd);
        ShowAndPlace(anchorScreenX, oscTopScreenY, mainHwnd, fullscreen);
        _queuedT = seconds;

        long now = Environment.TickCount64;
        long wait = MinSeekMs - (now - _lastSeekTicks);
        if (wait <= 0)
        {
            FlushSeek();
        }
        else if (_followTimer is null)
        {
            _followTimer = new Timer(_ =>
            {
                _followTimer?.Dispose();
                _followTimer = null;
                FlushSeek();
            }, null, (int)wait, Timeout.Infinite);
        }
    }

    private void FlushSeek()
    {
        _followTimer?.Dispose();
        _followTimer = null;
        if (!_queuedT.HasValue || _mpv is null || !_fileReady) return;

        double t = _queuedT.Value;
        _lastSeekTicks = Environment.TickCount64;
        string tStr = t.ToString("F3", CultureInfo.InvariantCulture);

        if (!_hasFrame)
        {
            _warming = true;
            _mpv.CommandAsync("seek", tStr, "absolute+keyframes");
            _mpv.SetPropertyFlag("pause", false);
            return;
        }

        _queuedT = null;
        _mpv.SetPropertyFlag("pause", true);
        _mpv.CommandAsync("seek", tStr, "absolute+keyframes");
        _mpv.CommandAsync("show-text", FormatTime(t), "100000");
    }

    private void ShowAndPlace(int anchorScreenX, int oscTopScreenY, IntPtr mainHwnd, bool fullscreen)
    {
        if (_hwnd == IntPtr.Zero) return;
        _visible = true;
        Win32Native.SetCloaked(_hwnd, false);

        Win32Native.GetMonitorRects(mainHwnd, out var monRect, out var workRect);
        var area = fullscreen ? monRect : workRect;

        int w = ThumbW;
        int h = WinH;
        int pad = (int)Math.Round(8.0 * _dpiScale);
        int gap = (int)Math.Round(FloatGapDip * _dpiScale);
        int x = Math.Clamp(anchorScreenX - w / 2, area.Left + pad, Math.Max(area.Left + pad, area.Right - w - pad));
        int y = Math.Clamp(oscTopScreenY - h - gap, area.Top + pad, Math.Max(area.Top + pad, area.Bottom - h - pad));

        Win32Native.SetWindowPos(
            _hwnd, Win32Native.HWND_TOPMOST, x, y, w, h,
            Win32Native.SWP_NOACTIVATE | Win32Native.SWP_SHOWWINDOW);
    }

    public void Hide()
    {
        _visible = false;
        _followTimer?.Dispose();
        _followTimer = null;
        _queuedT = null;
        if (_hwnd != IntPtr.Zero)
        {
            Win32Native.SetCloaked(_hwnd, true);
            Win32Native.SetWindowPos(
                _hwnd, Win32Native.HWND_TOPMOST, -32000, -32000, ThumbW, WinH,
                Win32Native.SWP_NOACTIVATE | Win32Native.SWP_HIDEWINDOW);
        }
    }

    private static string FormatTime(double sec)
    {
        if (!double.IsFinite(sec) || sec < 0) sec = 0;
        var ts = TimeSpan.FromSeconds(sec);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Hide();
        _mpv?.Dispose();
        _mpv = null;
        if (_hwnd != IntPtr.Zero)
        {
            Win32Native.DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
    }
}
