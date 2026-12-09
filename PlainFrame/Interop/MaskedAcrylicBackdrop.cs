using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Graphics.DirectX;
using Windows.UI;
using WinRT.Interop;
using Wuc = Windows.UI.Composition;

namespace PlainFrame.Interop;

/// <summary>
/// Official WinUI 3 SystemBackdrop subclass capturing DesktopAcrylicController's always-on
/// blur brush (IsInputActive = true) and masking it to individual floating glass regions
/// (Home, OSC Capsule, Right Sidebar, Settings Card, Context Menu) via CompositionMaskBrush.
///
/// Uses a tight-cropped, resident Direct2D CompositionDrawingSurface (instead of a full-window
/// 4K CompositionVisualSurface) so DWM never evicts or drops mask frames under 4K video load
/// and VRAM usage for the floating OSC capsule drops by ~85x (~380 KB vs 33 MB on 4K).
/// </summary>
public sealed unsafe class MaskedAcrylicBackdrop : Microsoft.UI.Xaml.Media.SystemBackdrop, IDisposable
{
    private static readonly Guid IidICompositorInterop = new("25297D5C-3AD4-4C9C-B5CF-E36A38512330");
    private static readonly Guid IidICompositionDrawingSurfaceInterop = new("FD04E6E3-FE0C-4C3C-AB19-A07601A576EE");
    private static readonly Guid IidICompositionGraphicsDeviceInterop = new("A116FF71-F8BF-4C8A-9C98-70779A32A9C8");
    private static readonly Guid IidIDXGIDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid IidID2D1Factory1 = new("bb12d362-daee-4b9a-aa1d-14ba401cfa1f");
    private static readonly Guid IidID2D1DeviceContext = new("e8f7fe7a-191c-466d-ad95-975678bda998");

    private const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
    private const uint D3D11_SDK_VERSION = 7;
    private const int D3D_DRIVER_TYPE_HARDWARE = 1;
    private const int D3D_DRIVER_TYPE_WARP = 5;
    private const int DXGI_ERROR_DEVICE_REMOVED = unchecked((int)0x887A0005);
    private const int DXGI_ERROR_DEVICE_RESET = unchecked((int)0x887A0007);
    private const int D2DERR_RECREATE_TARGET = unchecked((int)0x8899000C);

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1_COLOR_F { public float r, g, b, a; }

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1_RECT_F { public float left, top, right, bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1_ROUNDED_RECT { public D2D1_RECT_F rect; public float radiusX, radiusY; }

    [StructLayout(LayoutKind.Sequential)]
    private struct D2D1_MATRIX_3X2_F { public float m11, m12, m21, m22, m31, m32; }

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(
        IntPtr pAdapter,
        int driverType,
        IntPtr software,
        uint flags,
        uint* pFeatureLevels,
        uint featureLevels,
        uint sdkVersion,
        out IntPtr ppDevice,
        out uint pFeatureLevel,
        out IntPtr ppImmediateContext);

    [DllImport("d2d1.dll")]
    private static extern int D2D1CreateFactory(
        uint factoryType,
        in Guid riid,
        IntPtr pFactoryOptions,
        out IntPtr ppIFactory);

    private sealed class BrushReceiver : ICompositionSupportsSystemBackdrop
    {
        public Action<Wuc.CompositionBrush?>? OnBrushChanged;
        private Wuc.CompositionBrush? _brush;
        public Wuc.CompositionBrush? SystemBackdrop
        {
            get => _brush;
            set
            {
                _brush = value;
                OnBrushChanged?.Invoke(value);
            }
        }
    }

    private struct DrawnPanel : IEquatable<DrawnPanel>
    {
        public float Lx, Ly, W, H, Radius, Opacity;

        public bool Equals(DrawnPanel o) =>
            MathF.Abs(Lx - o.Lx) < 0.05f &&
            MathF.Abs(Ly - o.Ly) < 0.05f &&
            MathF.Abs(W - o.W) < 0.05f &&
            MathF.Abs(H - o.H) < 0.05f &&
            MathF.Abs(Radius - o.Radius) < 0.05f &&
            MathF.Abs(Opacity - o.Opacity) < 0.003f;
    }

    private IntPtr _hwnd;
    private DispatcherQueue? _dispatcher;
    private DesktopAcrylicController? _controller;
    private SystemBackdropConfiguration? _config;
    private BrushReceiver? _receiver;
    private ICompositionSupportsSystemBackdrop? _windowTarget;

    private Wuc.Compositor? _compositor;
    private Wuc.CompositionGraphicsDevice? _graphicsDevice;
    private Wuc.CompositionDrawingSurface? _drawingSurface;
    private Wuc.CompositionSurfaceBrush? _maskSurfaceBrush;
    private Wuc.CompositionMaskBrush? _maskBrush;
    private Wuc.CompositionBrush? _sourceAcrylicBrush;

    // Native D3D11 / D2D1 resources backing _graphicsDevice
    private IntPtr _d3dDevice;
    private IntPtr _d3dContext;
    private IntPtr _d2dFactory;
    private IntPtr _d2dDevice;

    // Fallback CompositionVisualSurface (used only if Direct2D init ever fails)
    private Wuc.ContainerVisual? _fallbackRoot;
    private Wuc.CompositionVisualSurface? _fallbackSurface;
    private Wuc.SpriteVisual? _fallbackSidebar;
    private Wuc.ShapeVisual? _fallbackOsc;
    private Wuc.CompositionRoundedRectangleGeometry? _fallbackOscGeom;
    private Wuc.ShapeVisual? _fallbackSettings;
    private Wuc.CompositionRoundedRectangleGeometry? _fallbackSettingsGeom;
    private Wuc.ShapeVisual? _fallbackMenu;
    private Wuc.CompositionRoundedRectangleGeometry? _fallbackMenuGeom;
    private bool _usingFallbackVisualSurface;

    private float _winW = 1120f;
    private float _winH = 660f;
    private float _scale = 1f;
    private float _lastAppliedScale = -1f;
    private int _surfW = 4;
    private int _surfH = 4;
    private bool _drawnEmpty = true;
    private readonly DrawnPanel[] _lastDrawn = new DrawnPanel[4];
    private int _lastDrawnCount;
    private readonly DrawnPanel[] _scratchPanels = new DrawnPanel[4];

    private bool _homeVisible = true;
    private int _batchDepth;
    private bool _maskDirty;
    private (bool vis, double x, double y, double w, double h, float opacity) _oscRect;
    private (bool vis, double x, double y, double w, double h, float opacity) _sidebarRect;
    private (bool vis, double x, double y, double w, double h, float opacity) _settingsRect;
    private (bool vis, double x, double y, double w, double h, float opacity) _menuRect;

    private double _frostStrength = 50;
    private bool _usingWindowCapture;
    private bool _disposed;

    public void Attach(Window window, double frostStrength = 50)
    {
        _hwnd = WindowNative.GetWindowHandle(window);
        _dispatcher = window.DispatcherQueue;
        _frostStrength = frostStrength;

        if (_hwnd != IntPtr.Zero)
        {
            uint dpi = Win32Native.GetDpiForWindow(_hwnd);
            if (dpi > 0) _scale = Math.Clamp(dpi / 96f, 1f, 4f);
            if (Win32Native.GetClientRect(_hwnd, out var cr) &&
                cr.Right - cr.Left > 0 && cr.Bottom - cr.Top > 0)
            {
                _winW = (cr.Right - cr.Left) / _scale;
                _winH = (cr.Bottom - cr.Top) / _scale;
            }
        }

        ReapplyDwmTransparency();
        window.SystemBackdrop = this;
        window.Closed += (_, _) => Dispose();
    }

    public void BeginBatch() => _batchDepth++;

    public void EndBatch()
    {
        if (_batchDepth > 0) _batchDepth--;
        if (_batchDepth == 0 && _maskDirty)
        {
            _maskDirty = false;
            RenderMaskNow();
        }
    }

    public void ReapplyDwmTransparency()
    {
        if (_hwnd == IntPtr.Zero) return;

        var margins = new Win32Native.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        Win32Native.DwmExtendFrameIntoClientArea(_hwnd, ref margins);

        IntPtr rgn = Win32Native.CreateRectRgn(-2, -2, -1, -1);
        if (rgn != IntPtr.Zero)
        {
            var bb = new Win32Native.DWM_BLURBEHIND
            {
                dwFlags = Win32Native.DWM_BB_ENABLE | Win32Native.DWM_BB_BLURREGION,
                fEnable = true,
                hRgnBlur = rgn
            };
            Win32Native.DwmEnableBlurBehindWindow(_hwnd, ref bb);
            Win32Native.DeleteObject(rgn);
        }

        // Match DWM drop-shadow weight to Windows' actual Light/Dark desktop theme
        Win32Native.SetDarkMode(_hwnd, Win32Native.IsSystemDarkMode());
    }

    public void ForceRefreshBackdrop()
    {
        if (_disposed) return;
        ReapplyDwmTransparency();
        if (_windowTarget is not null && _maskBrush is not null)
        {
            var target = _homeVisible ? (_sourceAcrylicBrush ?? _maskBrush) : _maskBrush;
            if (!ReferenceEquals(_windowTarget.SystemBackdrop, target))
            {
                _windowTarget.SystemBackdrop = target;
            }
            if (!_homeVisible)
            {
                _lastDrawnCount = -1;
                RenderMaskNow();
            }
        }
        else if (_receiver?.SystemBackdrop is { } lateBrush)
        {
            OnAcrylicBrushProvided(lateBrush);
        }
    }

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);
        if (_disposed || !DesktopAcrylicController.IsSupported()) return;

        _windowTarget = connectedTarget;
        ReapplyDwmTransparency();

        _config = new SystemBackdropConfiguration
        {
            IsInputActive = true,
            Theme = SystemBackdropTheme.Dark
        };

        _controller = CreateController();
        _receiver = new BrushReceiver { OnBrushChanged = OnAcrylicBrushProvided };

        try
        {
            _controller.AddSystemBackdropTarget(_receiver);
            _controller.SetSystemBackdropConfiguration(_config);
        }
        catch
        {
            FallbackToWindowCapture();
        }

        if (_dispatcher is not null)
        {
            var timer = _dispatcher.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(350);
            timer.IsRepeating = false;
            timer.Tick += (_, _) =>
            {
                if (_disposed || _maskBrush is not null) return;
                if (_receiver?.SystemBackdrop is { } lateBrush) OnAcrylicBrushProvided(lateBrush);
                else FallbackToWindowCapture();
            };
            timer.Start();
        }
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        base.OnTargetDisconnected(disconnectedTarget);
        Dispose();
    }

    private DesktopAcrylicController CreateController()
    {
        var ctrl = new DesktopAcrylicController
        {
            Kind = DesktopAcrylicKind.Thin,
            TintColor = Color.FromArgb(255, 18, 18, 20),
            FallbackColor = Color.FromArgb(255, 24, 24, 27)
        };
        ApplyFrostTo(ctrl, _frostStrength);
        return ctrl;
    }

    private void FallbackToWindowCapture()
    {
        if (_disposed || _windowTarget is null || _config is null) return;
        try
        {
            _controller?.Dispose();
            _controller = CreateController();
            _controller.AddSystemBackdropTarget(_windowTarget);
            _controller.SetSystemBackdropConfiguration(_config);
            _usingWindowCapture = true;

            if (_windowTarget.SystemBackdrop is { } immediate)
            {
                OnAcrylicBrushProvided(immediate);
            }
            else if (_dispatcher is not null)
            {
                _dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
                {
                    if (_disposed || _windowTarget is null) return;
                    if (_windowTarget.SystemBackdrop is { } deferred && !ReferenceEquals(deferred, _maskBrush))
                    {
                        OnAcrylicBrushProvided(deferred);
                    }
                });
            }
        }
        catch { /* ignore */ }
    }

    private void OnAcrylicBrushProvided(Wuc.CompositionBrush? acrylicBrush)
    {
        if (acrylicBrush is null || _windowTarget is null || _disposed) return;

        if (_compositor is null)
        {
            _compositor = acrylicBrush.Compositor;
            _sourceAcrylicBrush = acrylicBrush;
            _lastAppliedScale = _scale;

            if (InitializeD2DMaskSurface(_compositor))
            {
                _maskSurfaceBrush = _compositor.CreateSurfaceBrush(_drawingSurface);
            }
            else
            {
                _usingFallbackVisualSurface = true;
                InitializeFallbackVisualSurface(_compositor);
                _maskSurfaceBrush = _compositor.CreateSurfaceBrush(_fallbackSurface);
            }

            // WinUI 3's Window.SystemBackdrop target visual renders in 1:1 physical client pixels
            // (no implicit DPI scale transform). Keep Scale at identity (1, 1) and position our
            // tight-cropped resident mask surface via GPU Offset.
            _maskSurfaceBrush.Stretch = Wuc.CompositionStretch.None;
            _maskSurfaceBrush.HorizontalAlignmentRatio = 0f;
            _maskSurfaceBrush.VerticalAlignmentRatio = 0f;
            _maskSurfaceBrush.BitmapInterpolationMode = Wuc.CompositionBitmapInterpolationMode.Linear;

            _maskBrush = _compositor.CreateMaskBrush();
            _maskBrush.Source = acrylicBrush;
            _maskBrush.Mask = _maskSurfaceBrush;

            _lastDrawnCount = -1;
            RenderMaskNow();

            ReapplyDwmTransparency();
            _windowTarget.SystemBackdrop = _homeVisible ? _sourceAcrylicBrush : _maskBrush;
        }
        else if (_maskBrush is not null && !ReferenceEquals(acrylicBrush, _maskBrush))
        {
            _sourceAcrylicBrush = acrylicBrush;
            _maskBrush.Source = acrylicBrush;
            _windowTarget.SystemBackdrop = _homeVisible ? _sourceAcrylicBrush : _maskBrush;
        }
    }

    // =========================================================================
    // Resident Direct2D CompositionDrawingSurface Setup & Device-Lost Recovery
    // =========================================================================

    private bool CreateD3DAndD2DDevices()
    {
        ReleaseNativeDevices();

        uint* levels = stackalloc uint[] { 0xb100, 0xb000, 0xa100, 0xa000, 0x9300, 0x9200, 0x9100 };
        int hr = D3D11CreateDevice(
            IntPtr.Zero, D3D_DRIVER_TYPE_HARDWARE, IntPtr.Zero,
            D3D11_CREATE_DEVICE_BGRA_SUPPORT, levels, 7, D3D11_SDK_VERSION,
            out _d3dDevice, out _, out _d3dContext);
        if (hr < 0 || _d3dDevice == IntPtr.Zero)
        {
            hr = D3D11CreateDevice(
                IntPtr.Zero, D3D_DRIVER_TYPE_WARP, IntPtr.Zero,
                D3D11_CREATE_DEVICE_BGRA_SUPPORT, levels, 7, D3D11_SDK_VERSION,
                out _d3dDevice, out _, out _d3dContext);
            if (hr < 0 || _d3dDevice == IntPtr.Zero) return false;
        }

        Guid iidDxgi = IidIDXGIDevice;
        if (Marshal.QueryInterface(_d3dDevice, in iidDxgi, out IntPtr dxgiDevice) != 0 || dxgiDevice == IntPtr.Zero)
        {
            ReleaseNativeDevices();
            return false;
        }

        try
        {
            Guid iidFac = IidID2D1Factory1;
            if (D2D1CreateFactory(0, in iidFac, IntPtr.Zero, out _d2dFactory) != 0 || _d2dFactory == IntPtr.Zero)
            {
                ReleaseNativeDevices();
                return false;
            }

            // ID2D1Factory1::CreateDevice = vtable slot 17 (3 IUnknown + 14 ID2D1Factory)
            void** vtbl = *(void***)_d2dFactory;
            var createDev = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)vtbl[17];
            IntPtr d2dDev = IntPtr.Zero;
            if (createDev(_d2dFactory, dxgiDevice, &d2dDev) != 0 || d2dDev == IntPtr.Zero)
            {
                ReleaseNativeDevices();
                return false;
            }
            _d2dDevice = d2dDev;
            return true;
        }
        finally
        {
            Marshal.Release(dxgiDevice);
        }
    }

    private bool InitializeD2DMaskSurface(Wuc.Compositor compositor)
    {
        try
        {
            if (!CreateD3DAndD2DDevices()) return false;

            IntPtr compPtr = WinRT.MarshalInspectable<Wuc.Compositor>.FromManaged(compositor);
            if (compPtr == IntPtr.Zero) return false;
            try
            {
                Guid iidInterop = IidICompositorInterop;
                if (Marshal.QueryInterface(compPtr, in iidInterop, out IntPtr interopPtr) != 0 || interopPtr == IntPtr.Zero)
                    return false;
                try
                {
                    // ICompositorInterop::CreateGraphicsDevice = vtable slot 5
                    void** vtbl = *(void***)interopPtr;
                    var createGfx = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)vtbl[5];
                    IntPtr gfxPtr = IntPtr.Zero;
                    if (createGfx(interopPtr, _d2dDevice, &gfxPtr) != 0 || gfxPtr == IntPtr.Zero)
                        return false;
                    try
                    {
                        _graphicsDevice = WinRT.MarshalInterface<Wuc.CompositionGraphicsDevice>.FromAbi(gfxPtr);
                    }
                    finally
                    {
                        Marshal.Release(gfxPtr);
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

            if (_graphicsDevice is null) return false;
            _graphicsDevice.RenderingDeviceReplaced += OnRenderingDeviceReplaced;

            _surfW = 4;
            _surfH = 4;
            _drawingSurface = _graphicsDevice.CreateDrawingSurface(
                new Size(_surfW, _surfH),
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                DirectXAlphaMode.Premultiplied);

            return _drawingSurface is not null;
        }
        catch
        {
            ReleaseNativeDevices();
            return false;
        }
    }

    private void OnRenderingDeviceReplaced(Wuc.CompositionGraphicsDevice sender, Wuc.RenderingDeviceReplacedEventArgs args)
    {
        if (_disposed) return;
        _dispatcher?.TryEnqueue(() =>
        {
            if (_disposed) return;
            _lastDrawnCount = -1;
            _drawnEmpty = false;
            RenderMaskNow();
        });
    }

    private bool RecoverLostDevice()
    {
        if (_graphicsDevice is null || !CreateD3DAndD2DDevices()) return false;
        IntPtr gfxPtr = WinRT.MarshalInspectable<Wuc.CompositionGraphicsDevice>.FromManaged(_graphicsDevice);
        if (gfxPtr == IntPtr.Zero) return false;
        try
        {
            Guid iid = IidICompositionGraphicsDeviceInterop;
            if (Marshal.QueryInterface(gfxPtr, in iid, out IntPtr interopPtr) != 0 || interopPtr == IntPtr.Zero)
                return false;
            try
            {
                // ICompositionGraphicsDeviceInterop: [3] GetRenderingDevice, [4] SetRenderingDevice
                void** vtbl = *(void***)interopPtr;
                var setDev = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)vtbl[4];
                return setDev(interopPtr, _d2dDevice) == 0;
            }
            finally
            {
                Marshal.Release(interopPtr);
            }
        }
        finally
        {
            Marshal.Release(gfxPtr);
        }
    }

    private void ReleaseNativeDevices()
    {
        if (_d2dDevice != IntPtr.Zero) { Marshal.Release(_d2dDevice); _d2dDevice = IntPtr.Zero; }
        if (_d2dFactory != IntPtr.Zero) { Marshal.Release(_d2dFactory); _d2dFactory = IntPtr.Zero; }
        if (_d3dContext != IntPtr.Zero) { Marshal.Release(_d3dContext); _d3dContext = IntPtr.Zero; }
        if (_d3dDevice != IntPtr.Zero) { Marshal.Release(_d3dDevice); _d3dDevice = IntPtr.Zero; }
    }

    // =========================================================================
    // Tight-Cropped Resident D2D Mask Renderer (zero VisualSurface eviction!)
    // =========================================================================

    private void ScheduleRender()
    {
        if (_batchDepth > 0)
        {
            _maskDirty = true;
            return;
        }
        RenderMaskNow();
    }

    private void RenderMaskNow()
    {
        if (_disposed || _compositor is null || _maskSurfaceBrush is null) return;
        if (_homeVisible) return;

        if (_usingFallbackVisualSurface)
        {
            RenderFallbackVisualSurface();
            return;
        }

        if (_drawingSurface is null) return;

        int count = 0;
        float minX = float.MaxValue, minY = float.MaxValue;
        float maxX = float.MinValue, maxY = float.MinValue;

        void Collect((bool vis, double x, double y, double w, double h, float opacity) r, float radiusDip)
        {
            if (!r.vis || r.w <= 0.5 || r.h <= 0.5 || r.opacity <= 0.004f) return;
            float px = MathF.Round((float)(r.x * _scale));
            float py = MathF.Round((float)(r.y * _scale));
            float pw = MathF.Max(1f, MathF.Round((float)(r.w * _scale)));
            float ph = MathF.Max(1f, MathF.Round((float)(r.h * _scale)));
            float rad = radiusDip > 0f ? MathF.Min(radiusDip * _scale, MathF.Min(pw, ph) * 0.5f) : 0f;
            float op = Math.Clamp(r.opacity, 0f, 1f);

            _scratchPanels[count++] = new DrawnPanel { Lx = px, Ly = py, W = pw, H = ph, Radius = rad, Opacity = op };
            if (px < minX) minX = px;
            if (py < minY) minY = py;
            if (px + pw > maxX) maxX = px + pw;
            if (py + ph > maxY) maxY = py + ph;
        }

        Collect(_sidebarRect, 0f);
        Collect(_oscRect, 12f);
        Collect(_settingsRect, 10f);
        Collect(_menuRect, 10f);

        if (count == 0)
        {
            _maskSurfaceBrush.Offset = Vector2.Zero;
            if (_drawnEmpty && _lastDrawnCount == 0) return;

            if (_surfW != 4 || _surfH != 4)
            {
                _drawingSurface.Resize(new SizeInt32(4, 4));
                _surfW = 4;
                _surfH = 4;
            }
            if (DrawPanelsToSurface(0))
            {
                _drawnEmpty = true;
                _lastDrawnCount = 0;
            }
            return;
        }

        // 2px transparent border around the tight union guarantees clamp-to-edge outside is 0 alpha
        const float Pad = 2f;
        float boxX = minX - Pad;
        float boxY = minY - Pad;
        int boxW = Math.Clamp((int)MathF.Ceiling(maxX - minX + Pad * 2f), 4, 8192);
        int boxH = Math.Clamp((int)MathF.Ceiling(maxY - minY + Pad * 2f), 4, 8192);

        // GPU-only offset update: sliding or repositioning an unchanged panel triggers ZERO D2D redraw!
        _maskSurfaceBrush.Offset = new Vector2(boxX, boxY);

        for (int i = 0; i < count; i++)
        {
            _scratchPanels[i].Lx -= boxX;
            _scratchPanels[i].Ly -= boxY;
        }

        bool same = !_drawnEmpty && _surfW == boxW && _surfH == boxH && _lastDrawnCount == count;
        if (same)
        {
            for (int i = 0; i < count; i++)
            {
                if (!_scratchPanels[i].Equals(_lastDrawn[i]))
                {
                    same = false;
                    break;
                }
            }
        }
        if (same) return;

        if (_surfW != boxW || _surfH != boxH)
        {
            _drawingSurface.Resize(new SizeInt32(boxW, boxH));
            _surfW = boxW;
            _surfH = boxH;
        }

        if (DrawPanelsToSurface(count))
        {
            _drawnEmpty = false;
            _lastDrawnCount = count;
            for (int i = 0; i < count; i++) _lastDrawn[i] = _scratchPanels[i];
        }
    }

    private bool DrawPanelsToSurface(int count, bool allowRetry = true)
    {
        if (_drawingSurface is null) return false;
        IntPtr surfPtr = WinRT.MarshalInspectable<Wuc.CompositionDrawingSurface>.FromManaged(_drawingSurface);
        if (surfPtr == IntPtr.Zero) return false;

        try
        {
            Guid iidSurfInterop = IidICompositionDrawingSurfaceInterop;
            if (Marshal.QueryInterface(surfPtr, in iidSurfInterop, out IntPtr interopPtr) != 0 || interopPtr == IntPtr.Zero)
                return false;

            try
            {
                void** sVtbl = *(void***)interopPtr;
                var beginDraw = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, Win32Native.POINT*, int>)sVtbl[3];
                var endDraw = (delegate* unmanaged[Stdcall]<IntPtr, int>)sVtbl[4];

                Guid iidCtx = IidID2D1DeviceContext;
                IntPtr ctxPtr = IntPtr.Zero;
                Win32Native.POINT offset = default;
                int hr = beginDraw(interopPtr, IntPtr.Zero, &iidCtx, &ctxPtr, &offset);
                if (hr < 0 || ctxPtr == IntPtr.Zero)
                {
                    if (allowRetry && (hr == DXGI_ERROR_DEVICE_REMOVED || hr == DXGI_ERROR_DEVICE_RESET || hr == D2DERR_RECREATE_TARGET))
                    {
                        if (RecoverLostDevice()) return DrawPanelsToSurface(count, allowRetry: false);
                    }
                    return false;
                }

                try
                {
                    void** cVtbl = *(void***)ctxPtr;
                    var setDpi = (delegate* unmanaged[Stdcall]<IntPtr, float, float, void>)cVtbl[51];
                    var setAa = (delegate* unmanaged[Stdcall]<IntPtr, uint, void>)cVtbl[32];
                    var setTransform = (delegate* unmanaged[Stdcall]<IntPtr, D2D1_MATRIX_3X2_F*, void>)cVtbl[30];
                    var clear = (delegate* unmanaged[Stdcall]<IntPtr, D2D1_COLOR_F*, void>)cVtbl[47];

                    setDpi(ctxPtr, 96f, 96f);
                    setAa(ctxPtr, 0); // D2D1_ANTIALIAS_MODE_PER_PRIMITIVE

                    var mat = new D2D1_MATRIX_3X2_F { m11 = 1f, m22 = 1f, m31 = offset.X, m32 = offset.Y };
                    setTransform(ctxPtr, &mat);

                    var transparent = new D2D1_COLOR_F { r = 0f, g = 0f, b = 0f, a = 0f };
                    clear(ctxPtr, &transparent);

                    if (count > 0)
                    {
                        var createBrush = (delegate* unmanaged[Stdcall]<IntPtr, D2D1_COLOR_F*, IntPtr, IntPtr*, int>)cVtbl[8];
                        var fillRect = (delegate* unmanaged[Stdcall]<IntPtr, D2D1_RECT_F*, IntPtr, void>)cVtbl[17];
                        var fillRounded = (delegate* unmanaged[Stdcall]<IntPtr, D2D1_ROUNDED_RECT*, IntPtr, void>)cVtbl[19];

                        var col = new D2D1_COLOR_F { r = 1f, g = 1f, b = 1f, a = 1f };
                        IntPtr brushPtr = IntPtr.Zero;
                        if (createBrush(ctxPtr, &col, IntPtr.Zero, &brushPtr) == 0 && brushPtr != IntPtr.Zero)
                        {
                            try
                            {
                                void** bVtbl = *(void***)brushPtr;
                                // ID2D1SolidColorBrush::SetColor = slot 8 (3 IUnknown + 1 ID2D1Resource + 4 ID2D1Brush)
                                var setColor = (delegate* unmanaged[Stdcall]<IntPtr, D2D1_COLOR_F*, void>)bVtbl[8];

                                for (int i = 0; i < count; i++)
                                {
                                    ref var p = ref _scratchPanels[i];
                                    col.a = p.Opacity;
                                    setColor(brushPtr, &col);

                                    var rc = new D2D1_RECT_F
                                    {
                                        left = p.Lx,
                                        top = p.Ly,
                                        right = p.Lx + p.W,
                                        bottom = p.Ly + p.H
                                    };
                                    if (p.Radius > 0.5f)
                                    {
                                        var rr = new D2D1_ROUNDED_RECT { rect = rc, radiusX = p.Radius, radiusY = p.Radius };
                                        fillRounded(ctxPtr, &rr, brushPtr);
                                    }
                                    else
                                    {
                                        fillRect(ctxPtr, &rc, brushPtr);
                                    }
                                }
                            }
                            finally
                            {
                                Marshal.Release(brushPtr);
                            }
                        }
                    }
                }
                finally
                {
                    Marshal.Release(ctxPtr);
                    endDraw(interopPtr);
                }

                return true;
            }
            finally
            {
                Marshal.Release(interopPtr);
            }
        }
        finally
        {
            Marshal.Release(surfPtr);
        }
    }

    // =========================================================================
    // Fallback CompositionVisualSurface (only if D3D11/D2D1 init fails)
    // =========================================================================

    private void InitializeFallbackVisualSurface(Wuc.Compositor compositor)
    {
        var white = compositor.CreateColorBrush(Color.FromArgb(255, 255, 255, 255));
        float pw = MathF.Max(1f, MathF.Round(_winW * _scale));
        float ph = MathF.Max(1f, MathF.Round(_winH * _scale));

        _fallbackRoot = compositor.CreateContainerVisual();
        _fallbackRoot.Size = new Vector2(pw, ph);

        _fallbackSidebar = compositor.CreateSpriteVisual();
        _fallbackSidebar.Brush = white;
        _fallbackSidebar.IsVisible = false;
        _fallbackRoot.Children.InsertAtTop(_fallbackSidebar);

        (_fallbackOsc, _fallbackOscGeom) = CreateFallbackRounded(compositor, white, 12f);
        (_fallbackSettings, _fallbackSettingsGeom) = CreateFallbackRounded(compositor, white, 10f);
        (_fallbackMenu, _fallbackMenuGeom) = CreateFallbackRounded(compositor, white, 10f);

        _fallbackSurface = compositor.CreateVisualSurface();
        _fallbackSurface.SourceVisual = _fallbackRoot;
        _fallbackSurface.SourceSize = new Vector2(pw, ph);
    }

    private (Wuc.ShapeVisual, Wuc.CompositionRoundedRectangleGeometry) CreateFallbackRounded(
        Wuc.Compositor comp, Wuc.CompositionColorBrush fill, float radiusDip)
    {
        var geom = comp.CreateRoundedRectangleGeometry();
        geom.CornerRadius = new Vector2(radiusDip * _scale, radiusDip * _scale);
        var shape = comp.CreateSpriteShape(geom);
        shape.FillBrush = fill;
        var vis = comp.CreateShapeVisual();
        vis.Shapes.Add(shape);
        vis.IsVisible = false;
        _fallbackRoot!.Children.InsertAtTop(vis);
        return (vis, geom);
    }

    private void RenderFallbackVisualSurface()
    {
        float pw = MathF.Max(1f, MathF.Round(_winW * _scale));
        float ph = MathF.Max(1f, MathF.Round(_winH * _scale));
        if (_fallbackRoot is not null) _fallbackRoot.Size = new Vector2(pw, ph);
        if (_fallbackSurface is not null) _fallbackSurface.SourceSize = new Vector2(pw, ph);
        if (_fallbackOscGeom is not null) _fallbackOscGeom.CornerRadius = new Vector2(12f * _scale, 12f * _scale);
        if (_fallbackSettingsGeom is not null) _fallbackSettingsGeom.CornerRadius = new Vector2(10f * _scale, 10f * _scale);
        if (_fallbackMenuGeom is not null) _fallbackMenuGeom.CornerRadius = new Vector2(10f * _scale, 10f * _scale);

        if (_fallbackSidebar is not null)
        {
            bool show = _sidebarRect.vis && _sidebarRect.w > 0 && _sidebarRect.h > 0 && _sidebarRect.opacity > 0.004f;
            _fallbackSidebar.IsVisible = show;
            if (show)
            {
                _fallbackSidebar.Opacity = Math.Clamp(_sidebarRect.opacity, 0f, 1f);
                _fallbackSidebar.Offset = new Vector3((float)(_sidebarRect.x * _scale), (float)(_sidebarRect.y * _scale), 0f);
                _fallbackSidebar.Size = new Vector2(MathF.Round((float)(_sidebarRect.w * _scale)), MathF.Round((float)(_sidebarRect.h * _scale)));
            }
        }
        UpdateFallbackRounded(_fallbackOsc, _fallbackOscGeom, _oscRect);
        UpdateFallbackRounded(_fallbackSettings, _fallbackSettingsGeom, _settingsRect);
        UpdateFallbackRounded(_fallbackMenu, _fallbackMenuGeom, _menuRect);
    }

    private void UpdateFallbackRounded(
        Wuc.ShapeVisual? vis,
        Wuc.CompositionRoundedRectangleGeometry? geom,
        (bool vis, double x, double y, double w, double h, float opacity) r)
    {
        if (vis is null || geom is null) return;
        bool show = r.vis && r.w > 0 && r.h > 0 && r.opacity > 0.004f;
        vis.IsVisible = show;
        if (show)
        {
            vis.Opacity = Math.Clamp(r.opacity, 0f, 1f);
            float pw = MathF.Round((float)(r.w * _scale));
            float ph = MathF.Round((float)(r.h * _scale));
            vis.Offset = new Vector3((float)(r.x * _scale), (float)(r.y * _scale), 0f);
            vis.Size = new Vector2(pw + 1f, ph + 1f);
            geom.Size = new Vector2(pw, ph);
        }
    }

    // =========================================================================
    // Public Backdrop & Mask Region Controls
    // =========================================================================

    private void EnsureMaskAttached()
    {
        if (!_usingWindowCapture || _windowTarget is null || _maskBrush is null || _disposed) return;
        var current = _windowTarget.SystemBackdrop;
        if (current is not null && !ReferenceEquals(current, _maskBrush) && !ReferenceEquals(current, _sourceAcrylicBrush))
        {
            _sourceAcrylicBrush = current;
            _maskBrush.Source = current;
        }
        var target = _homeVisible ? (_sourceAcrylicBrush ?? _maskBrush) : _maskBrush;
        if (!ReferenceEquals(_windowTarget.SystemBackdrop, target))
        {
            _windowTarget.SystemBackdrop = target;
        }
    }

    private static void ApplyFrostTo(DesktopAcrylicController ctrl, double strength)
    {
        double v = Math.Clamp(strength, 0, 100) / 100.0;
        ctrl.TintOpacity = (float)(0.86 - v * 0.68);
        ctrl.LuminosityOpacity = (float)(0.94 - v * 0.44);
    }

    public void ApplyFrost(double strength)
    {
        _frostStrength = strength;
        if (_controller is null) return;
        ApplyFrostTo(_controller, strength);
        EnsureMaskAttached();
    }

    public void SetWindowSize(double dipW, double dipH, double rasterizationScale = 1.0)
    {
        if (dipW < 1 || dipH < 1) return;
        _winW = (float)dipW;
        _winH = (float)dipH;
        float nextScale = (float)Math.Clamp(rasterizationScale, 1.0, 4.0);
        bool scaleChanged = MathF.Abs(nextScale - _lastAppliedScale) > 0.001f;
        _scale = nextScale;

        if (_homeVisible) return;

        if (scaleChanged || _usingFallbackVisualSurface)
        {
            _lastAppliedScale = nextScale;
            _lastDrawnCount = -1;
            ScheduleRender();
        }
        EnsureMaskAttached();
    }

    public void SetHomeVisible(bool visible)
    {
        _homeVisible = visible;
        if (_windowTarget is not null && _maskBrush is not null && !_disposed)
        {
            var target = visible ? (_sourceAcrylicBrush ?? _maskBrush) : _maskBrush;
            if (!ReferenceEquals(_windowTarget.SystemBackdrop, target))
            {
                _windowTarget.SystemBackdrop = target;
            }
        }
        if (!visible)
        {
            _lastDrawnCount = -1;
            ScheduleRender();
        }
    }

    public void SetOscRect(bool visible, double x, double y, double w, double h, float opacity = 1f)
    {
        _oscRect = (visible, x, y, w, h, opacity);
        ScheduleRender();
    }

    public void SetSidebarRect(bool visible, double x, double y, double w, double h, float opacity = 1f)
    {
        _sidebarRect = (visible, x, y, w, h, opacity);
        ScheduleRender();
    }

    public void SetSettingsRect(bool visible, double x, double y, double w, double h, float opacity = 1f)
    {
        _settingsRect = (visible, x, y, w, h, opacity);
        ScheduleRender();
    }

    public void SetMenuRect(bool visible, double x, double y, double w, double h, float opacity = 1f)
    {
        _menuRect = (visible, x, y, w, h, opacity);
        ScheduleRender();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _controller?.Dispose();
        _controller = null;
        if (_graphicsDevice is not null)
        {
            _graphicsDevice.RenderingDeviceReplaced -= OnRenderingDeviceReplaced;
        }
        _maskBrush?.Dispose();
        _maskSurfaceBrush?.Dispose();
        _drawingSurface?.Dispose();
        _graphicsDevice?.Dispose();
        _fallbackSurface?.Dispose();
        _fallbackRoot?.Dispose();
        ReleaseNativeDevices();
        _config = null;
    }
}
