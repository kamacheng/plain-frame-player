using System.Numerics;
using System.Runtime.InteropServices;
using Windows.UI;
using Wuc = Windows.UI.Composition;
using Wucd = Windows.UI.Composition.Desktop;

namespace PlainFrame.Interop;

/// <summary>
/// Windows.UI.Composition-powered Win32 background HWND hosted strictly 1 Z-order slot behind MainWindow
/// for zero-copy libmpv D3D11 composition swapchain playback (--vo=gpu-next --gpu-context=d3d11
/// --d3d11-output-mode=composition).
///
/// Key advantages over raw IDCompositionVisual::SetTransform:
/// - CompositionSurfaceBrush (Stretch = Uniform, Linear) lets DWM itself read the live DXGI backbuffer
///   dimensions atomically on every VSync — ZERO manual ScaleX/ScaleY math and ZERO 1-frame 2x/0.5x
///   size pop when libmpv executes ResizeBuffers on mouse release, maximize, or fullscreen!
/// - Solid-black SpriteVisual behind the video provides instant, undistorted hardware letterbox bars
///   during Shift-unlocked free resizing and non-monitor-ratio fullscreen.
/// - Hardware anti-aliased CompositionRoundedRectangleGeometry clip matches MainWindow's 1px DWM border.
/// - DesktopAcrylicController on MainWindow still blurs the live 60fps video behind it seamlessly.
/// </summary>
public sealed unsafe class VideoHostWindow : IDisposable
{
    private static readonly Guid IidICompositorDesktopInterop = new("29E691FA-4567-4DCA-B319-D0F207EB6807");
    private static readonly Guid IidICompositorInterop = new("25297D5C-3AD4-4C9C-B5CF-E36A38512330");
    private static readonly Win32Native.WndProcDelegate StaticWndProc = HostWndProc;
    private static bool _classRegistered;
    private const string HostClassName = "PlainFrameVideoHostClass";

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions
    {
        public int dwSize;
        public int threadType;
        public int apartmentType;
    }

    [DllImport("CoreMessaging.dll")]
    private static extern int CreateDispatcherQueueController(
        DispatcherQueueOptions options,
        out IntPtr dispatcherQueueController);

    public IntPtr Hwnd { get; private set; }
    public (int W, int H) LastSyncedSize => (_lastW, _lastH);
    public Action<int, int>? CompositionSizeRequested { get; set; }

    private IntPtr _dispatcherQueueController;
    private Wuc.Compositor? _compositor;
    private Wucd.DesktopWindowTarget? _windowTarget;
    private Wuc.SpriteVisual? _rootVisual;
    private Wuc.SpriteVisual? _videoVisual;
    private Wuc.CompositionSurfaceBrush? _surfaceBrush;
    private Wuc.ICompositionSurface? _surface;
    private Wuc.CompositionRoundedRectangleGeometry? _clipGeom;
    private Wuc.CompositionGeometricClip? _roundClip;
    private IntPtr _currentSwapChainPtr;

    private bool _active;
    private bool _visible;
    private bool _liveResizing;

    private int _requestedSwapW = -1;
    private int _requestedSwapH = -1;

    // Monitor-pinned bounds of our stationary click-through DirectComposition host HWND.
    // Pinning strictly to MainWindow's current monitor (falling back to the virtual screen only
    // while straddling two monitors) keeps VideoHostWindow on the exact same monitor, DPI, refresh
    // rate, and DWM/MPO output target as MainWindow while staying 100% stationary during drag-resize
    // (zero left/top-edge jitter).
    private int _hostX;
    private int _hostY;
    private int _hostW;
    private int _hostH;

    private int _lastX = int.MinValue;
    private int _lastY = int.MinValue;
    private int _lastW = -1;
    private int _lastH = -1;
    private float _lastClipRadius = -1f;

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
                hbrBackground = IntPtr.Zero,
                lpszClassName = HostClassName
            };
            Win32Native.RegisterClassExW(ref wc);
            _classRegistered = true;
        }

        ReadVirtualScreenBounds(out _hostX, out _hostY, out _hostW, out _hostH);

        const uint exStyle = Win32Native.WS_EX_NOREDIRECTIONBITMAP |
                             Win32Native.WS_EX_LAYERED |
                             Win32Native.WS_EX_TRANSPARENT |
                             Win32Native.WS_EX_TOOLWINDOW |
                             Win32Native.WS_EX_NOACTIVATE;
        const uint style = Win32Native.WS_POPUP | Win32Native.WS_CLIPSIBLINGS | Win32Native.WS_CLIPCHILDREN;

        Hwnd = Win32Native.CreateWindowExW(
            exStyle, HostClassName, "", style,
            _hostX, _hostY, _hostW, _hostH,
            IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);

        if (Hwnd != IntPtr.Zero)
        {
            Win32Native.SetLayeredWindowAttributes(Hwnd, 0, 255, Win32Native.LWA_ALPHA);
            Win32Native.DisableNcRendering(Hwnd);
            Win32Native.DisableTransitions(Hwnd);
            InitializeComposition();
        }
    }

    private static void ReadVirtualScreenBounds(out int x, out int y, out int w, out int h)
    {
        x = Win32Native.GetSystemMetrics(Win32Native.SM_XVIRTUALSCREEN);
        y = Win32Native.GetSystemMetrics(Win32Native.SM_YVIRTUALSCREEN);
        w = Win32Native.GetSystemMetrics(Win32Native.SM_CXVIRTUALSCREEN);
        h = Win32Native.GetSystemMetrics(Win32Native.SM_CYVIRTUALSCREEN);
        if (w <= 0 || h <= 0)
        {
            x = 0;
            y = 0;
            w = 1920;
            h = 1080;
        }
    }

    private void InitializeComposition()
    {
        try
        {
            if (Windows.System.DispatcherQueue.GetForCurrentThread() is null)
            {
                var opts = new DispatcherQueueOptions
                {
                    dwSize = Marshal.SizeOf<DispatcherQueueOptions>(),
                    threadType = 2,    // DQTYPE_THREAD_CURRENT
                    apartmentType = 0  // DQTAT_COM_NONE
                };
                CreateDispatcherQueueController(opts, out _dispatcherQueueController);
            }

            _compositor = new Wuc.Compositor();
            _windowTarget = CreateDesktopWindowTarget(_compositor, Hwnd);
            if (_windowTarget is null) return;

            _clipGeom = _compositor.CreateRoundedRectangleGeometry();
            _roundClip = _compositor.CreateGeometricClip(_clipGeom);

            // Solid black root visual clipped to anti-aliased rounded corners (clean letterbox bars!)
            _rootVisual = _compositor.CreateSpriteVisual();
            _rootVisual.Brush = _compositor.CreateColorBrush(Color.FromArgb(255, 0, 0, 0));
            _rootVisual.BorderMode = Wuc.CompositionBorderMode.Soft;
            _rootVisual.Clip = _roundClip;

            // Uniform-stretched surface brush tracks live swapchain dimensions atomically in DWM (zero pop!)
            _surfaceBrush = _compositor.CreateSurfaceBrush();
            _surfaceBrush.Stretch = Wuc.CompositionStretch.Uniform;
            _surfaceBrush.HorizontalAlignmentRatio = 0.5f;
            _surfaceBrush.VerticalAlignmentRatio = 0.5f;
            _surfaceBrush.BitmapInterpolationMode = Wuc.CompositionBitmapInterpolationMode.Linear;

            _videoVisual = _compositor.CreateSpriteVisual();
            _videoVisual.Brush = _surfaceBrush;
            _videoVisual.BorderMode = Wuc.CompositionBorderMode.Soft;

            _rootVisual.Children.InsertAtTop(_videoVisual);
            _windowTarget.Root = _rootVisual;
        }
        catch { /* composition fallback guard */ }
    }

    private static Wucd.DesktopWindowTarget? CreateDesktopWindowTarget(Wuc.Compositor compositor, IntPtr hwnd)
    {
        IntPtr compPtr = WinRT.MarshalInspectable<Wuc.Compositor>.FromManaged(compositor);
        if (compPtr == IntPtr.Zero) return null;
        try
        {
            Guid iid = IidICompositorDesktopInterop;
            if (Marshal.QueryInterface(compPtr, in iid, out IntPtr interopPtr) != 0 || interopPtr == IntPtr.Zero)
                return null;
            try
            {
                // ICompositorDesktopInterop::CreateDesktopWindowTarget = vtable slot 3
                void** vtbl = *(void***)interopPtr;
                var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, IntPtr*, int>)vtbl[3];
                IntPtr targetPtr = IntPtr.Zero;
                if (fn(interopPtr, hwnd, 1, &targetPtr) != 0 || targetPtr == IntPtr.Zero)
                    return null;
                try
                {
                    return WinRT.MarshalInterface<Wucd.DesktopWindowTarget>.FromAbi(targetPtr);
                }
                finally
                {
                    Marshal.Release(targetPtr);
                }
            }
            finally
            {
                Marshal.Release(interopPtr);
            }
        }
        finally
        {
            Marshal.Release(compPtr);
        }
    }

    private static Wuc.ICompositionSurface? CreateSurfaceForSwapChain(Wuc.Compositor compositor, IntPtr swapChainPtr)
    {
        IntPtr compPtr = WinRT.MarshalInspectable<Wuc.Compositor>.FromManaged(compositor);
        if (compPtr == IntPtr.Zero) return null;
        try
        {
            Guid iid = IidICompositorInterop;
            if (Marshal.QueryInterface(compPtr, in iid, out IntPtr interopPtr) != 0 || interopPtr == IntPtr.Zero)
                return null;
            try
            {
                // ICompositorInterop: [3] CreateCompositionSurfaceForHandle, [4] CreateCompositionSurfaceForSwapChain
                void** vtbl = *(void***)interopPtr;
                var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)vtbl[4];
                IntPtr surfacePtr = IntPtr.Zero;
                if (fn(interopPtr, swapChainPtr, &surfacePtr) != 0 || surfacePtr == IntPtr.Zero)
                    return null;
                try
                {
                    return WinRT.MarshalInterface<Wuc.ICompositionSurface>.FromAbi(surfacePtr);
                }
                finally
                {
                    Marshal.Release(surfacePtr);
                }
            }
            finally
            {
                Marshal.Release(interopPtr);
            }
        }
        finally
        {
            Marshal.Release(compPtr);
        }
    }

    private static IntPtr HostWndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        return msg switch
        {
            Win32Native.WM_NCHITTEST => (IntPtr)Win32Native.HTTRANSPARENT,
            Win32Native.WM_MOUSEACTIVATE => (IntPtr)Win32Native.MA_NOACTIVATE,
            Win32Native.WM_ERASEBKGND => (IntPtr)1,
            _ => Win32Native.DefWindowProcW(hWnd, msg, wParam, lParam)
        };
    }

    /// <summary>Must be called on the UI thread.</summary>
    public void SetSwapChain(IntPtr swapChainPtr)
    {
        if (swapChainPtr == IntPtr.Zero || swapChainPtr == _currentSwapChainPtr) return;
        if (_compositor is null || _surfaceBrush is null) return;

        var nextSurface = CreateSurfaceForSwapChain(_compositor, swapChainPtr);
        if (nextSurface is null) return;

        _currentSwapChainPtr = swapChainPtr;
        var prev = _surface;
        _surface = nextSurface;
        _surfaceBrush.Surface = nextSurface;
        (prev as IDisposable)?.Dispose();
    }

    /// <summary>Must be called on the UI thread before mpv teardown.</summary>
    public void ClearSwapChain()
    {
        _currentSwapChainPtr = IntPtr.Zero;
        if (_surfaceBrush is not null) _surfaceBrush.Surface = null;
        (_surface as IDisposable)?.Dispose();
        _surface = null;
    }

    public void SetActive(bool active, IntPtr overlayHwnd, bool forceSquareCorners = false)
    {
        _active = active;
        SyncToOverlay(overlayHwnd, forceSquareCorners, forceZOrder: true);
    }

    public void SetLiveResizing(bool resizing)
    {
        if (_liveResizing == resizing) return;
        _liveResizing = resizing;
        if (!resizing && _active && _lastW > 0 && _lastH > 0 &&
            (_lastW != _requestedSwapW || _lastH != _requestedSwapH))
        {
            _requestedSwapW = _lastW;
            _requestedSwapH = _lastH;
            CompositionSizeRequested?.Invoke(_lastW, _lastH);
        }
    }

    public void Hide()
    {
        _liveResizing = false;
        if (Hwnd == IntPtr.Zero || !_visible) return;
        _visible = false;
        Win32Native.SetWindowPos(
            Hwnd, IntPtr.Zero, 0, 0, 0, 0,
            Win32Native.SWP_NOACTIVATE | Win32Native.SWP_HIDEWINDOW |
            Win32Native.SWP_NOSIZE | Win32Native.SWP_NOMOVE | Win32Native.SWP_NOZORDER);
    }

    private static void ResolveHostBounds(
        IntPtr overlayHwnd, int clientX, int clientY, int clientW, int clientH,
        out int hx, out int hy, out int hw, out int hh)
    {
        IntPtr mainMon = Win32Native.MonitorFromWindow(overlayHwnd, Win32Native.MONITOR_DEFAULTTONEAREST);
        var mi = new Win32Native.MONITORINFO { cbSize = (uint)Marshal.SizeOf<Win32Native.MONITORINFO>() };
        if (mainMon != IntPtr.Zero && Win32Native.GetMonitorInfoW(mainMon, ref mi))
        {
            var mon = mi.rcMonitor;
            bool fitsInMonitor = clientX >= mon.Left && clientY >= mon.Top &&
                                 clientX + clientW <= mon.Right && clientY + clientH <= mon.Bottom;
            if (fitsInMonitor || !StraddlesAnotherMonitor(mainMon, clientX, clientY, clientW, clientH))
            {
                hx = mon.Left;
                hy = mon.Top;
                hw = Math.Max(1, mon.Right - mon.Left);
                hh = Math.Max(1, mon.Bottom - mon.Top);
                return;
            }
        }

        ReadVirtualScreenBounds(out hx, out hy, out hw, out hh);
    }

    private static bool StraddlesAnotherMonitor(IntPtr mainMon, int x, int y, int w, int h)
    {
        int r = x + Math.Max(0, w - 1);
        int b = y + Math.Max(0, h - 1);
        int mx = x + w / 2;
        int my = y + h / 2;
        return IsOtherMonitor(mainMon, x, y) ||
               IsOtherMonitor(mainMon, r, y) ||
               IsOtherMonitor(mainMon, x, b) ||
               IsOtherMonitor(mainMon, r, b) ||
               IsOtherMonitor(mainMon, mx, y) ||
               IsOtherMonitor(mainMon, mx, b) ||
               IsOtherMonitor(mainMon, x, my) ||
               IsOtherMonitor(mainMon, r, my);
    }

    private static bool IsOtherMonitor(IntPtr mainMon, int x, int y)
    {
        IntPtr m = Win32Native.MonitorFromPoint(new Win32Native.POINT { X = x, Y = y }, Win32Native.MONITOR_DEFAULTTONULL);
        return m != IntPtr.Zero && m != mainMon;
    }

    public void RefreshVirtualScreenBounds(IntPtr overlayHwnd, bool forceSquareCorners = false)
    {
        if (Hwnd == IntPtr.Zero) return;
        // Invalidate cached host & visual geometry so SyncToOverlay re-pins to the updated display layout
        _hostW = -1;
        _hostH = -1;
        _lastX = int.MinValue;
        _lastY = int.MinValue;
        SyncToOverlay(overlayHwnd, forceSquareCorners, forceZOrder: true);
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

        bool hostBoundsChanged = false;
        ResolveHostBounds(overlayHwnd, pt.X, pt.Y, w, h, out int tx, out int ty, out int tw, out int th);
        if (_liveResizing)
        {
            bool exceededHost = pt.X < _hostX || pt.Y < _hostY ||
                                pt.X + w > _hostX + _hostW || pt.Y + h > _hostY + _hostH;
            if (exceededHost && (tx != _hostX || ty != _hostY || tw != _hostW || th != _hostH))
            {
                _hostX = tx;
                _hostY = ty;
                _hostW = tw;
                _hostH = th;
                hostBoundsChanged = true;
            }
        }
        else if (tx != _hostX || ty != _hostY || tw != _hostW || th != _hostH)
        {
            _hostX = tx;
            _hostY = ty;
            _hostW = tw;
            _hostH = th;
            hostBoundsChanged = true;
        }

        bool square = forceSquareCorners || Win32Native.IsZoomed(overlayHwnd);
        uint dpi = Win32Native.GetDpiForWindow(overlayHwnd);
        float dpiScale = dpi > 0 ? dpi / 96.0f : 1.0f;
        // 7.5 DIP hardware anti-aliased corner radius kisses the inner rim of MainWindow's 1px DWM border
        float radius = square ? 0f : 7.5f * dpiScale;

        bool moved = pt.X != _lastX || pt.Y != _lastY;
        bool resized = w != _lastW || h != _lastH;
        bool showing = !_visible;
        bool radiusChanged = MathF.Abs(radius - _lastClipRadius) > 0.05f;

        if (!moved && !resized && !showing && !forceZOrder && !radiusChanged && !hostBoundsChanged) return;

        _lastX = pt.X;
        _lastY = pt.Y;
        _lastW = w;
        _lastH = h;
        _visible = true;

        // Atomic DWM visual update: Offset + Size + Clip all commit in ONE single transaction
        // while the host HWND remains completely stationary on the active monitor (0 SetWindowPos during drag!).
        if (moved || showing || hostBoundsChanged)
        {
            if (_rootVisual is not null)
                _rootVisual.Offset = new Vector3(pt.X - _hostX, pt.Y - _hostY, 0f);
        }
        if (resized || showing)
        {
            var sz = new Vector2(w, h);
            if (_rootVisual is not null) _rootVisual.Size = sz;
            if (_videoVisual is not null) _videoVisual.Size = sz;
            if (_clipGeom is not null) _clipGeom.Size = sz;
        }
        if (radiusChanged || showing)
        {
            _lastClipRadius = radius;
            if (_clipGeom is not null) _clipGeom.CornerRadius = new Vector2(radius, radius);
        }

        if (showing || forceZOrder || hostBoundsChanged)
        {
            uint flags = Win32Native.SWP_NOACTIVATE | Win32Native.SWP_NOOWNERZORDER;
            if (showing) flags |= Win32Native.SWP_SHOWWINDOW;
            if (!hostBoundsChanged) flags |= Win32Native.SWP_NOMOVE | Win32Native.SWP_NOSIZE;
            if (!forceZOrder && !showing && !hostBoundsChanged) flags |= Win32Native.SWP_NOZORDER;
            Win32Native.SetWindowPos(Hwnd, overlayHwnd, _hostX, _hostY, _hostW, _hostH, flags);
        }

        if (!_liveResizing && (w != _requestedSwapW || h != _requestedSwapH))
        {
            _requestedSwapW = w;
            _requestedSwapH = h;
            CompositionSizeRequested?.Invoke(w, h);
        }
    }

    public void Dispose()
    {
        ClearSwapChain();
        _windowTarget?.Dispose();
        _windowTarget = null;
        _videoVisual?.Dispose();
        _videoVisual = null;
        _rootVisual?.Dispose();
        _rootVisual = null;
        _surfaceBrush?.Dispose();
        _surfaceBrush = null;
        _roundClip?.Dispose();
        _roundClip = null;
        _clipGeom?.Dispose();
        _clipGeom = null;
        _compositor?.Dispose();
        _compositor = null;

        if (_dispatcherQueueController != IntPtr.Zero)
        {
            Marshal.Release(_dispatcherQueueController);
            _dispatcherQueueController = IntPtr.Zero;
        }

        if (Hwnd != IntPtr.Zero)
        {
            Win32Native.DestroyWindow(Hwnd);
            Hwnd = IntPtr.Zero;
        }
    }
}
