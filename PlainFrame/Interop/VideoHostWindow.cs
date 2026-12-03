using System.Runtime.InteropServices;

namespace PlainFrame.Interop;

/// <summary>
/// Pure Win32 background HWND hosted strictly 1 Z-order slot behind MainWindow
/// for zero-copy native libmpv --wid playback (--vo=gpu-next --gpu-context=d3d11).
/// Never steals focus, never accepts clicks, never appears in Taskbar/Alt+Tab,
/// and tracks MainWindow's client bounds & corner preference with zero redundant Win32 calls.
/// </summary>
public sealed class VideoHostWindow : IDisposable
{
    private static readonly Win32Native.WndProcDelegate StaticWndProc = Win32Native.DefWindowProcW;
    private static bool _classRegistered;
    private const string ClassName = "PlainFrameVideoHostClass";

    public IntPtr Hwnd { get; private set; }
    private bool _active;
    private bool _visible;
    private bool? _lastSquareCorners;
    private int _lastX = int.MinValue;
    private int _lastY = int.MinValue;
    private int _lastW = -1;
    private int _lastH = -1;

    public VideoHostWindow()
    {
        IntPtr hInst = Win32Native.GetModuleHandleW(null);
        if (!_classRegistered)
        {
            var wc = new Win32Native.WNDCLASSEX
            {
                cbSize = (uint)Marshal.SizeOf<Win32Native.WNDCLASSEX>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(StaticWndProc),
                hInstance = hInst,
                hbrBackground = Win32Native.GetStockObject(4), // BLACK_BRUSH
                lpszClassName = ClassName
            };
            Win32Native.RegisterClassExW(ref wc);
            _classRegistered = true;
        }

        Hwnd = Win32Native.CreateWindowExW(
            Win32Native.WS_EX_TOOLWINDOW | Win32Native.WS_EX_NOACTIVATE | Win32Native.WS_EX_TRANSPARENT,
            ClassName,
            "",
            Win32Native.WS_POPUP | Win32Native.WS_CLIPSIBLINGS | Win32Native.WS_CLIPCHILDREN,
            -32000, -32000, 1, 1,
            IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);

        if (Hwnd != IntPtr.Zero)
        {
            Win32Native.SetCornerPreference(Hwnd, Win32Native.DWMWCP_ROUND);
            Win32Native.SetNoBorder(Hwnd);
        }
    }

    public void SetActive(bool active, IntPtr overlayHwnd, bool forceSquareCorners = false)
    {
        _active = active;
        SyncToOverlay(overlayHwnd, forceSquareCorners, forceZOrder: true);
    }

    public void Hide()
    {
        if (Hwnd == IntPtr.Zero || !_visible) return;
        _visible = false;
        Win32Native.SetWindowPos(
            Hwnd, IntPtr.Zero, 0, 0, 0, 0,
            Win32Native.SWP_NOACTIVATE | Win32Native.SWP_HIDEWINDOW | Win32Native.SWP_NOSIZE | Win32Native.SWP_NOMOVE);
    }

    public void SyncToOverlay(IntPtr overlayHwnd, bool forceSquareCorners = false, bool forceZOrder = false)
    {
        if (Hwnd == IntPtr.Zero || overlayHwnd == IntPtr.Zero) return;
        if (!_active || Win32Native.IsIconic(overlayHwnd) || !Win32Native.IsWindowVisible(overlayHwnd))
        {
            Hide();
            return;
        }

        if (!Win32Native.GetClientRect(overlayHwnd, out var rc)) return;
        var pt = new Win32Native.POINT { X = rc.Left, Y = rc.Top };
        Win32Native.ClientToScreen(overlayHwnd, ref pt);
        int w = Math.Max(1, rc.Right - rc.Left);
        int h = Math.Max(1, rc.Bottom - rc.Top);

        bool square = forceSquareCorners || Win32Native.IsZoomed(overlayHwnd);
        if (_lastSquareCorners != square)
        {
            _lastSquareCorners = square;
            Win32Native.SetCornerPreference(Hwnd, square ? Win32Native.DWMWCP_DONOTROUND : Win32Native.DWMWCP_ROUND);
        }

        bool moved = pt.X != _lastX || pt.Y != _lastY;
        bool resized = w != _lastW || h != _lastH;
        bool showing = !_visible;

        if (!moved && !resized && !showing && !forceZOrder) return;

        uint flags = Win32Native.SWP_NOACTIVATE;
        if (showing) flags |= Win32Native.SWP_SHOWWINDOW;
        if (!moved && !showing) flags |= Win32Native.SWP_NOMOVE;
        if (!resized && !showing) flags |= Win32Native.SWP_NOSIZE;
        if (!forceZOrder && !showing && moved && !resized) flags |= Win32Native.SWP_NOZORDER;

        _lastX = pt.X;
        _lastY = pt.Y;
        _lastW = w;
        _lastH = h;
        _visible = true;

        Win32Native.SetWindowPos(Hwnd, overlayHwnd, pt.X, pt.Y, w, h, flags);
    }

    public void Dispose()
    {
        if (Hwnd != IntPtr.Zero)
        {
            Win32Native.DestroyWindow(Hwnd);
            Hwnd = IntPtr.Zero;
        }
    }
}
