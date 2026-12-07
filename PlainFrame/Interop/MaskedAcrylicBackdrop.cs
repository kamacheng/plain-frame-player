using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Windows.UI;
using WinRT.Interop;
using Wuc = Windows.UI.Composition;

namespace PlainFrame.Interop;

/// <summary>
/// Official WinUI 3 SystemBackdrop subclass capturing DesktopAcrylicController's always-on
/// blur brush (IsInputActive = true) and masking it to individual floating glass regions
/// (Home, OSC Capsule, Right Sidebar, Settings Card, Context Menu) via CompositionMaskBrush.
/// Supports synchronized per-region Opacity so glass panels fade, slide, and scale in 120fps lockstep with XAML.
/// </summary>
public sealed class MaskedAcrylicBackdrop : Microsoft.UI.Xaml.Media.SystemBackdrop, IDisposable
{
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

    private IntPtr _hwnd;
    private DispatcherQueue? _dispatcher;
    private DesktopAcrylicController? _controller;
    private SystemBackdropConfiguration? _config;
    private BrushReceiver? _receiver;
    private ICompositionSupportsSystemBackdrop? _windowTarget;

    private Wuc.Compositor? _compositor;
    private Wuc.ContainerVisual? _maskRoot;
    private Wuc.CompositionVisualSurface? _maskSurface;
    private Wuc.CompositionSurfaceBrush? _maskSurfaceBrush;
    private Wuc.CompositionMaskBrush? _maskBrush;
    private Wuc.CompositionBrush? _sourceAcrylicBrush;
    private bool _maskSizeDirty;

    private Wuc.SpriteVisual? _homeMask;
    private Wuc.SpriteVisual? _sidebarMask;
    private Wuc.ShapeVisual? _oscMask;
    private Wuc.CompositionRoundedRectangleGeometry? _oscGeom;
    private Wuc.ShapeVisual? _settingsMask;
    private Wuc.CompositionRoundedRectangleGeometry? _settingsGeom;
    private Wuc.ShapeVisual? _menuMask;
    private Wuc.CompositionRoundedRectangleGeometry? _menuGeom;

    private float _winW = 1120f;
    private float _winH = 660f;
    private float _scale = 1f;
    private bool _homeVisible = true;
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

        ReapplyDwmTransparency();
        window.SystemBackdrop = this;
        window.Closed += (_, _) => Dispose();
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
            timer.Interval = TimeSpan.FromMilliseconds(500);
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
            var white = _compositor.CreateColorBrush(Color.FromArgb(255, 255, 255, 255));

            float pw = MathF.Max(1f, MathF.Round(_winW * _scale));
            float ph = MathF.Max(1f, MathF.Round(_winH * _scale));

            _maskRoot = _compositor.CreateContainerVisual();
            _maskRoot.Size = new Vector2(pw, ph);

            _homeMask = _compositor.CreateSpriteVisual();
            _homeMask.Brush = white;
            _homeMask.Size = new Vector2(pw, ph);
            _homeMask.IsVisible = _homeVisible;
            _maskRoot.Children.InsertAtTop(_homeMask);

            _sidebarMask = _compositor.CreateSpriteVisual();
            _sidebarMask.Brush = white;
            _sidebarMask.IsVisible = false;
            _maskRoot.Children.InsertAtTop(_sidebarMask);

            (_oscMask, _oscGeom) = CreateRoundedMask(white, 12f);
            (_settingsMask, _settingsGeom) = CreateRoundedMask(white, 10f);
            (_menuMask, _menuGeom) = CreateRoundedMask(white, 10f);

            _maskSurface = _compositor.CreateVisualSurface();
            _maskSurface.SourceVisual = _maskRoot;
            _maskSurface.SourceSize = new Vector2(pw, ph);

            _maskSurfaceBrush = _compositor.CreateSurfaceBrush(_maskSurface);
            _maskSurfaceBrush.Stretch = Wuc.CompositionStretch.None;
            _maskSurfaceBrush.HorizontalAlignmentRatio = 0f;
            _maskSurfaceBrush.VerticalAlignmentRatio = 0f;
            _maskSurfaceBrush.Scale = new Vector2(1f / _scale, 1f / _scale);

            _maskBrush = _compositor.CreateMaskBrush();
            _maskBrush.Source = acrylicBrush;
            _maskBrush.Mask = _maskSurfaceBrush;

            SetOscRect(_oscRect.vis, _oscRect.x, _oscRect.y, _oscRect.w, _oscRect.h, _oscRect.opacity);
            SetSidebarRect(_sidebarRect.vis, _sidebarRect.x, _sidebarRect.y, _sidebarRect.w, _sidebarRect.h, _sidebarRect.opacity);
            SetSettingsRect(_settingsRect.vis, _settingsRect.x, _settingsRect.y, _settingsRect.w, _settingsRect.h, _settingsRect.opacity);
            SetMenuRect(_menuRect.vis, _menuRect.x, _menuRect.y, _menuRect.w, _menuRect.h, _menuRect.opacity);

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

    private (Wuc.ShapeVisual, Wuc.CompositionRoundedRectangleGeometry) CreateRoundedMask(
        Wuc.CompositionColorBrush fill, float radiusDip)
    {
        var geom = _compositor!.CreateRoundedRectangleGeometry();
        geom.CornerRadius = new Vector2(radiusDip * _scale, radiusDip * _scale);
        var shape = _compositor.CreateSpriteShape(geom);
        shape.FillBrush = fill;
        var vis = _compositor.CreateShapeVisual();
        vis.Shapes.Add(shape);
        vis.IsVisible = false;
        _maskRoot!.Children.InsertAtTop(vis);
        return (vis, geom);
    }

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
        _scale = (float)Math.Clamp(rasterizationScale, 1.0, 4.0);

        // On Home screen, the full-window acrylic brush is bound directly so resizing never
        // reallocates the offscreen CompositionVisualSurface GPU mask texture.
        if (_homeVisible)
        {
            _maskSizeDirty = true;
            return;
        }

        ApplyMaskSurfaceSize();
        EnsureMaskAttached();
    }

    private void ApplyMaskSurfaceSize()
    {
        _maskSizeDirty = false;
        float pw = MathF.Max(1f, MathF.Round(_winW * _scale));
        float ph = MathF.Max(1f, MathF.Round(_winH * _scale));

        if (_maskRoot is not null) _maskRoot.Size = new Vector2(pw, ph);
        if (_homeMask is not null) _homeMask.Size = new Vector2(pw, ph);
        if (_maskSurface is not null) _maskSurface.SourceSize = new Vector2(pw, ph);
        if (_maskSurfaceBrush is not null) _maskSurfaceBrush.Scale = new Vector2(1f / _scale, 1f / _scale);
        if (_oscGeom is not null) _oscGeom.CornerRadius = new Vector2(12f * _scale, 12f * _scale);
        if (_settingsGeom is not null) _settingsGeom.CornerRadius = new Vector2(10f * _scale, 10f * _scale);
        if (_menuGeom is not null) _menuGeom.CornerRadius = new Vector2(10f * _scale, 10f * _scale);
    }

    public void SetHomeVisible(bool visible)
    {
        _homeVisible = visible;
        if (_homeMask is not null) _homeMask.IsVisible = visible;
        if (!visible && _maskSizeDirty) ApplyMaskSurfaceSize();
        if (_windowTarget is not null && _maskBrush is not null && !_disposed)
        {
            var target = visible ? (_sourceAcrylicBrush ?? _maskBrush) : _maskBrush;
            if (!ReferenceEquals(_windowTarget.SystemBackdrop, target))
            {
                _windowTarget.SystemBackdrop = target;
            }
        }
    }

    public void SetOscRect(bool visible, double x, double y, double w, double h, float opacity = 1f)
    {
        _oscRect = (visible, x, y, w, h, opacity);
        UpdateRoundedVisual(_oscMask, _oscGeom, visible, x, y, w, h, opacity);
    }

    public void SetSidebarRect(bool visible, double x, double y, double w, double h, float opacity = 1f)
    {
        _sidebarRect = (visible, x, y, w, h, opacity);
        if (_sidebarMask is null) return;
        bool show = visible && w > 0 && h > 0 && opacity > 0.004f;
        _sidebarMask.IsVisible = show;
        if (show)
        {
            _sidebarMask.Opacity = Math.Clamp(opacity, 0f, 1f);
            _sidebarMask.Offset = new Vector3((float)(x * _scale), (float)(y * _scale), 0f);
            _sidebarMask.Size = new Vector2((float)(w * _scale), (float)(h * _scale));
        }
    }

    public void SetSettingsRect(bool visible, double x, double y, double w, double h, float opacity = 1f)
    {
        _settingsRect = (visible, x, y, w, h, opacity);
        UpdateRoundedVisual(_settingsMask, _settingsGeom, visible, x, y, w, h, opacity);
    }

    public void SetMenuRect(bool visible, double x, double y, double w, double h, float opacity = 1f)
    {
        _menuRect = (visible, x, y, w, h, opacity);
        UpdateRoundedVisual(_menuMask, _menuGeom, visible, x, y, w, h, opacity);
    }

    private void UpdateRoundedVisual(
        Wuc.ShapeVisual? vis,
        Wuc.CompositionRoundedRectangleGeometry? geom,
        bool visible, double x, double y, double w, double h, float opacity)
    {
        if (vis is null || geom is null) return;
        bool show = visible && w > 0 && h > 0 && opacity > 0.004f;
        vis.IsVisible = show;
        if (show)
        {
            vis.Opacity = Math.Clamp(opacity, 0f, 1f);
            float px = (float)(x * _scale);
            float py = (float)(y * _scale);
            float pw = (float)(w * _scale);
            float ph = (float)(h * _scale);
            vis.Offset = new Vector3(px, py, 0f);
            vis.Size = new Vector2(MathF.Ceiling(pw) + 1f, MathF.Ceiling(ph) + 1f);
            geom.Size = new Vector2(pw, ph);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _controller?.Dispose();
        _controller = null;
        _maskBrush?.Dispose();
        _maskSurfaceBrush?.Dispose();
        _maskSurface?.Dispose();
        _maskRoot?.Dispose();
        _config = null;
    }
}
