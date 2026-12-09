using System.Numerics;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PlainFrame.Interop;
using PlainFrame.Models;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI;

namespace PlainFrame.Views;

public sealed partial class MainWindow
{
    private const double TopHotzonePx = 56;
    private const double OscMinW = 328;
    private const double OscBaseW = 500;
    private const double OscMaxW = 680;
    private const double OscHeight = 84;
    private const int OscIdleHideMs = 1000;
    private const int OscLeaveHideMs = 350;
    private const int OscOpenPeekMs = 1600;
    private const int TitleHideMs = 450;
    private const int TitleOpenPeekMs = 1600;

    // 120fps CompositionGeometricClip cutout on UnderFloatingLayer
    private Visual? _underFloatingVisual;
    private CompositionPathGeometry? _cutoutPathGeom;
    private CompositionGeometricClip? _cutoutClip;

    // Auto-hide timers
    private DispatcherQueueTimer _oscHideTimer = null!;
    private DispatcherQueueTimer _titleHideTimer = null!;
    private DispatcherQueueTimer _titlePeekTimer = null!;
    private DispatcherQueueTimer _volNumTimer = null!;
    private DispatcherQueueTimer _osdTimer = null!;
    private DispatcherQueueTimer _frameOsdTimer = null!;
    private DispatcherQueueTimer _sortMenuHideTimer = null!;
    private DispatcherQueueTimer _thumbSyncTimer = null!;

    // Hotzone & hover states
    private bool _oscShown;
    private bool _oscInZone;
    private bool _oscHovered;
    private bool _oscScrubbing;
    private bool _titleVisible = true;
    private bool _titleInZone;
    private bool _titleHovered;
    private bool _titlePeeking;
    private long _suppressRevealUntil;
    private long _lastDismissedAt;

    // Native Win11 DWM Non-Client Caption drag controller
    private InputNonClientPointerSource? _nonClientSource;
    private bool _hasPopulatedHomePassthrough;
    private bool _xamlRootSubscribed;
    private bool _trackingNcLeave;
    private bool _nativeDragOver;
    private bool _xamlDragOver;

    // Sidebar left-edge resize state
    private bool _resizingSidebar;
    private double _resizeStartX;
    private double _resizeStartWidth;

    // Settings card move & 8-edge resize state
    private bool _settingsPositioned;
    private bool _draggingSettings;
    private Point _settingsDragStart;
    private double _settingsDragOrigLeft;
    private double _settingsDragOrigTop;
    private string? _settingsResizeEdge;
    private Point _settingsResizeStart;
    private double _settingsOrigLeft;
    private double _settingsOrigTop;
    private double _settingsOrigW;
    private double _settingsOrigH;

    // Mask diff cache to keep LayoutUpdated zero-overhead
    private (double w, double h, double scale) _lastWinMetrics;
    private (bool vis, double x, double y, double w, double h, float op) _lastOsc;
    private (bool vis, double x, double y, double w, double h, float op) _lastSidebar;
    private (bool vis, double x, double y, double w, double h, float op) _lastSettings;
    private (bool vis, double x, double y, double w, double h, float op) _lastMenu;

    private void InitializeTimers()
    {
        _oscHideTimer = DispatcherQueue.CreateTimer();
        _oscHideTimer.IsRepeating = false;
        _oscHideTimer.Tick += (_, _) =>
        {
            if (_oscScrubbing || _eofReached || _menuOpen || _oscHovered) return;
            HideOsc();
        };

        _titleHideTimer = DispatcherQueue.CreateTimer();
        _titleHideTimer.IsRepeating = false;
        _titleHideTimer.Tick += (_, _) =>
        {
            if (IsCursorInTopBand())
            {
                _titleHideTimer.Interval = TimeSpan.FromMilliseconds(350);
                _titleHideTimer.Start();
                return;
            }
            if (!ShouldHoldTitleBar()) SetTitleBarVisible(false);
        };

        _titlePeekTimer = DispatcherQueue.CreateTimer();
        _titlePeekTimer.IsRepeating = false;
        _titlePeekTimer.Tick += (_, _) =>
        {
            _titlePeeking = false;
            if (!ShouldHoldTitleBar()) SetTitleBarVisible(false, immediate: false);
        };

        _volNumTimer = DispatcherQueue.CreateTimer();
        _volNumTimer.Interval = TimeSpan.FromMilliseconds(900);
        _volNumTimer.IsRepeating = false;
        _volNumTimer.Tick += (_, _) => VolNumText.Opacity = 0;

        _osdTimer = DispatcherQueue.CreateTimer();
        _osdTimer.IsRepeating = false;
        _osdTimer.Tick += (_, _) =>
        {
            if (!_boostActive && !_frameOsdActive) HideOsdBadgeAnimated();
        };

        _frameOsdTimer = DispatcherQueue.CreateTimer();
        _frameOsdTimer.Interval = TimeSpan.FromMilliseconds(1500);
        _frameOsdTimer.IsRepeating = false;
        _frameOsdTimer.Tick += (_, _) =>
        {
            _frameOsdActive = false;
            if (!_boostActive) HideOsdBadgeAnimated();
        };

        _sortMenuHideTimer = DispatcherQueue.CreateTimer();
        _sortMenuHideTimer.Interval = TimeSpan.FromMilliseconds(180);
        _sortMenuHideTimer.IsRepeating = false;
        _sortMenuHideTimer.Tick += (_, _) =>
        {
            if (!_sortBtnHovered && !_sortPopoverHovered)
            {
                CloseSortPopover();
            }
        };

        _thumbSyncTimer = DispatcherQueue.CreateTimer();
        _thumbSyncTimer.Interval = TimeSpan.FromMilliseconds(1200);
        _thumbSyncTimer.IsRepeating = false;
        _thumbSyncTimer.Tick += (_, _) => FlushPendingThumbSync();

        InitializeShortcutTimers();
    }

    // =========================================================================
    // Masked Acrylic + Win2D Inverse Cutout Sync
    // =========================================================================

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Zero-overhead fast path during interactive drag-resize (both playback & Home screen)
        // whenever no floating card/menu is open: WM_WINDOWPOSCHANGED already moved VideoHostWindow
        // synchronously at 0ms lag, Home binds full-window acrylic directly, and all adaptive layout /
        // WinRT titlebar IPC / mask surface updates flush once cleanly on WM_EXITSIZEMOVE.
        if (_hideSidebarForResize && !_settingsOpen && !_menuOpen)
        {
            return;
        }

        UpdateAdaptiveSidebarWidth();
        UpdateAdaptiveOscLayout();
        UpdateAdaptiveHomeCentering();
        ClampSettingsCardIntoView();
        if (!_hideSidebarForResize)
        {
            UpdateNativeTitleBarDragRegion();
        }
        _videoHost.SyncToOverlay(_mainHwnd, _isFullscreen);
        SyncBackdropMasks(force: true);
    }

    private void UpdateAdaptiveSidebarWidth()
    {
        if (_resizingSidebar) return;
        double winW = RootGrid.ActualWidth;
        if (winW < 100) return;

        // Preserve user's custom width on normal windows; cap cleanly (~52%, min 212px) on narrow portrait windows
        double narrowCap = Math.Clamp(Math.Round(winW * 0.52), RightPanelMinW, RightPanelMaxW);
        double effectiveW = Math.Min(_rightPanelCustomW, narrowCap);
        if (Math.Abs(SidebarPanel.Width - effectiveW) > 0.5)
        {
            SidebarPanel.Width = effectiveW;
        }
    }

    private void RootGrid_LayoutUpdated(object? sender, object e)
    {
        if (_hideSidebarForResize && !_settingsOpen && !_menuOpen) return;
        SyncBackdropMasks(force: false);
    }

    private static void ComputeOscMetrics(
        double winW, double winH, double rightInset,
        out double freeW, out double oscW, out double bottomGap, out double effectiveRightInset)
    {
        effectiveRightInset = (winW - rightInset >= OscMinW + 24) ? rightInset : 0;
        freeW = Math.Max(1.0, winW - effectiveRightInset);
        double maxFit = Math.Max(316.0, freeW - 24.0);
        double targetW = Math.Clamp(freeW * 0.36, OscBaseW, OscMaxW);
        oscW = Math.Round(Math.Clamp(targetW, Math.Min(OscMinW, maxFit), maxFit));
        bottomGap = Math.Round(Math.Clamp((winH - 260) * 0.072, 24, 92));
    }

    private void UpdateAdaptiveOscLayout()
    {
        double winW = RootGrid.ActualWidth;
        double winH = RootGrid.ActualHeight;
        if (winW < 100 || winH < 100) return;

        double rightInset = _animSidebar.Current * SidebarPanel.Width;
        ComputeOscMetrics(winW, winH, rightInset, out _, out double w, out double bottomGap, out double effectiveRightInset);

        if (Math.Abs(OscCapsule.Width - w) > 0.25)
        {
            OscCapsule.Width = w;
        }
        var curMargin = OscHost.Margin;
        if (Math.Abs(curMargin.Right - effectiveRightInset) > 0.25 || Math.Abs(curMargin.Bottom - bottomGap) > 0.25)
        {
            OscHost.Margin = new Thickness(0, 0, effectiveRightInset, bottomGap);
        }

        double targetVolW = w < 388 ? 48.0 : 76.0;
        if (Math.Abs(VolumeWrap.Width - targetVolW) > 0.5)
        {
            VolumeWrap.Width = targetVolW;
            UpdateVolumeUi();
        }
    }

    private bool CanFitHomeBesideSidebar()
    {
        double winW = RootGrid.ActualWidth;
        if (winW < 100) return true;
        double neededW = HomeLastDirBtn.Visibility == Visibility.Visible ? 380.0 : 240.0;
        return (winW - SidebarPanel.Width) >= neededW;
    }

    private void UpdateAdaptiveHomeCentering()
    {
        if (_hasMedia)
        {
            if (EmptyStatePanel.Margin.Right > 0.5) EmptyStatePanel.Margin = new Thickness(0);
            return;
        }
        double winW = RootGrid.ActualWidth;
        if (winW < 100) return;
        double rightInset = _hideSidebarForResize ? 0.0 : _animSidebar.Current * SidebarPanel.Width;
        double effectiveRight = CanFitHomeBesideSidebar() ? rightInset : 0.0;
        if (Math.Abs(EmptyStatePanel.Margin.Right - effectiveRight) > 0.25)
        {
            EmptyStatePanel.Margin = new Thickness(0, 0, effectiveRight, 0);
        }
    }

    private double GetEffectiveDpiScale()
    {
        double xamlScale = RootGrid.XamlRoot?.RasterizationScale ?? 0.0;
        if (xamlScale > 0.1) return xamlScale;
        uint dpi = Win32Native.GetDpiForWindow(_mainHwnd);
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    private void XamlRoot_Changed(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        if (_shutdownStarted) return;
        double scale = sender.RasterizationScale;
        if (Math.Abs(scale - _lastWinMetrics.scale) > 0.001)
        {
            UpdateAdaptiveSidebarWidth();
            UpdateAdaptiveOscLayout();
            UpdateAdaptiveHomeCentering();
            ClampSettingsCardIntoView();
            UpdateNativeTitleBarDragRegion();
            _videoHost.SyncToOverlay(_mainHwnd, _isFullscreen, forceZOrder: true);
            SyncBackdropMasks(force: true);
        }
    }

    private void SyncBackdropMasks(bool force = false)
    {
        double winW = RootGrid.ActualWidth;
        double winH = RootGrid.ActualHeight;
        if (winW < 1 || winH < 1) return;

        bool needDragRegionUpdate = false;
        _backdrop.BeginBatch();
        try
        {
            double scale = GetEffectiveDpiScale();
            bool metricsChanged = Math.Abs(winW - _lastWinMetrics.w) > 0.25 ||
                                  Math.Abs(winH - _lastWinMetrics.h) > 0.25 ||
                                  Math.Abs(scale - _lastWinMetrics.scale) > 0.001;
            if (force || metricsChanged)
            {
                _lastWinMetrics = (winW, winH, scale);
                _backdrop.SetWindowSize(winW, winH, scale);
                if (metricsChanged) force = true;
            }

            float oscOp = (float)_animOsc.Current;
            bool oscVis = OscHost.Visibility == Visibility.Visible && oscOp > 0.005f;
            (bool vis, double x, double y, double w, double h, float op) osc;
            if (oscVis)
            {
                double rightInset = _animSidebar.Current * SidebarPanel.Width;
                ComputeOscMetrics(winW, winH, rightInset, out double freeW, out double oscW, out double bottomGap, out _);
                double oscX = (freeW - oscW) * 0.5;
                double oscY = winH - bottomGap - OscHeight + OscCapsuleTranslate.Y;
                osc = (true, oscX, oscY, oscW, OscHeight, oscOp);
            }
            else
            {
                osc = (false, 0d, 0d, 0d, 0d, 0f);
            }
            if (force || !RectEq(osc, _lastOsc))
            {
                bool visChanged = osc.vis != _lastOsc.vis;
                bool geomChanged = Math.Abs(osc.x - _lastOsc.x) > 0.5 || Math.Abs(osc.y - _lastOsc.y) > 0.5 ||
                                   Math.Abs(osc.w - _lastOsc.w) > 0.5 || Math.Abs(osc.h - _lastOsc.h) > 0.5;
                _lastOsc = osc;
                _backdrop.SetOscRect(osc.vis, osc.x, osc.y, osc.w, osc.h, osc.op);
                if (visChanged || (!_animOsc.Active && geomChanged))
                {
                    needDragRegionUpdate = true;
                }
            }

            float sideOp = (float)_animSidebar.Current;
            bool sideVis = !_hideSidebarForResize && SidebarPanel.Visibility == Visibility.Visible && sideOp > 0.005f;
            double sideW = SidebarPanel.Width;
            double sideX = Math.Max(0.0, winW - sideW) + SidebarTranslate.X;
            (bool vis, double x, double y, double w, double h, float op) side = sideVis
                ? (true, sideX, 0d, sideW, winH, sideOp)
                : (false, 0d, 0d, 0d, 0d, 0f);
            bool sideChanged = force || !RectEq(side, _lastSidebar);
            if (sideChanged)
            {
                _lastSidebar = side;
                _backdrop.SetSidebarRect(side.vis, side.x, side.y, side.w, side.h, side.op);
            }

            float setOp = (float)_animSettings.Current;
            bool setVis = SettingsLayer.Visibility == Visibility.Visible && setOp > 0.005f;
            (bool vis, double x, double y, double w, double h, float op) setRect;
            if (setVis)
            {
                double rawW = double.IsNaN(SettingsCard.Width) ? SettingsCard.ActualWidth : SettingsCard.Width;
                double rawH = double.IsNaN(SettingsCard.Height) ? SettingsCard.ActualHeight : SettingsCard.Height;
                double s = 0.96 + 0.04 * _animSettings.Current;
                double sw = rawW * s;
                double sh = rawH * s;
                double sx = Canvas.GetLeft(SettingsCard) + (rawW - sw) * 0.5;
                double sy = Canvas.GetTop(SettingsCard) + (rawH - sh) * 0.5;
                setRect = (true, sx, sy, sw, sh, setOp);
            }
            else
            {
                setRect = (false, 0d, 0d, 0d, 0d, 0f);
            }

            float menuOp = (float)_animMenu.Current;
            bool menuVis = ContextMenuBackdrop.Visibility == Visibility.Visible && menuOp > 0.005f;
            (bool vis, double x, double y, double w, double h, float op) menuRect;
            if (menuVis)
            {
                double mw = ContextMenuCard.ActualWidth > 1 ? ContextMenuCard.ActualWidth : ContextMenuCard.DesiredSize.Width;
                double mh = ContextMenuCard.ActualHeight > 1 ? ContextMenuCard.ActualHeight : ContextMenuCard.DesiredSize.Height;
                menuRect = (true, Canvas.GetLeft(ContextMenuCard), Canvas.GetTop(ContextMenuCard) + ContextMenuTranslate.Y, mw, mh, menuOp);
            }
            else
            {
                menuRect = (false, 0d, 0d, 0d, 0d, 0f);
            }

            bool floatingChanged = force || !RectEq(setRect, _lastSettings) || !RectEq(menuRect, _lastMenu);
            if (force || !RectEq(setRect, _lastSettings))
            {
                _lastSettings = setRect;
                _backdrop.SetSettingsRect(setRect.vis, setRect.x, setRect.y, setRect.w, setRect.h, setRect.op);
            }
            if (force || !RectEq(menuRect, _lastMenu))
            {
                _lastMenu = menuRect;
                _backdrop.SetMenuRect(menuRect.vis, menuRect.x, menuRect.y, menuRect.w, menuRect.h, menuRect.op);
            }

            if (floatingChanged || (!_hasMedia && sideChanged))
            {
                UpdateUnderFloatingCutout(setRect, menuRect);
            }

            if (force || needDragRegionUpdate || (!_hasMedia && !_hasPopulatedHomePassthrough && HomeOpenBtn.ActualWidth > 0))
            {
                if (!_hasMedia && HomeOpenBtn.ActualWidth > 0) _hasPopulatedHomePassthrough = true;
                UpdateNativeTitleBarDragRegion();
            }
        }
        finally
        {
            _backdrop.EndBatch();
        }
    }

    private void UpdateUnderFloatingCutout(
        (bool vis, double x, double y, double w, double h, float op) setRect,
        (bool vis, double x, double y, double w, double h, float op) menuRect)
    {
        if (!_hasMedia)
        {
            double homeOp = Math.Clamp(1.0 - _animSettings.Current, 0.0, 1.0);
            bool narrowWithSidebar = !CanFitHomeBesideSidebar();
            double sideFade = _hideSidebarForResize ? 1.0 : Math.Clamp(1.0 - _animSidebar.Current * 1.4, 0.0, 1.0);
            EmptyStatePanel.Opacity = narrowWithSidebar ? homeOp * sideFade : homeOp;
            EmptyStatePanel.IsHitTestVisible = !_settingsOpen && !(narrowWithSidebar && _rightOpen);
            HomeSettingsBtn.Opacity = homeOp * sideFade;
            HomeSettingsBtn.IsHitTestVisible = !_settingsOpen && !_rightOpen;
        }

        _underFloatingVisual ??= ElementCompositionPreview.GetElementVisual(UnderFloatingLayer);
        bool cutSet = setRect.vis && setRect.op > 0.08f && setRect.w > 1 && setRect.h > 1;
        bool cutMenu = menuRect.vis && menuRect.op > 0.08f && menuRect.w > 1 && menuRect.h > 1;

        if ((!cutSet && !cutMenu) || RootGrid.ActualWidth < 1 || RootGrid.ActualHeight < 1)
        {
            _underFloatingVisual.Clip = null;
            return;
        }

        try
        {
            if (_cutoutPathGeom is null || _cutoutClip is null)
            {
                var comp = _underFloatingVisual.Compositor;
                _cutoutPathGeom = comp.CreatePathGeometry();
                _cutoutClip = comp.CreateGeometricClip(_cutoutPathGeom);
            }

            CanvasGeometry current = CanvasGeometry.CreateRectangle(
                null, 0f, 0f, (float)RootGrid.ActualWidth, (float)RootGrid.ActualHeight);

            if (cutSet)
            {
                using var inner = CanvasGeometry.CreateRoundedRectangle(
                    null, (float)setRect.x, (float)setRect.y, (float)setRect.w, (float)setRect.h, 10f, 10f);
                var next = current.CombineWith(inner, Matrix3x2.Identity, CanvasGeometryCombine.Exclude);
                current.Dispose();
                current = next;
            }

            if (cutMenu)
            {
                using var inner = CanvasGeometry.CreateRoundedRectangle(
                    null, (float)menuRect.x, (float)menuRect.y, (float)menuRect.w, (float)menuRect.h, 10f, 10f);
                var next = current.CombineWith(inner, Matrix3x2.Identity, CanvasGeometryCombine.Exclude);
                current.Dispose();
                current = next;
            }

            using (current)
            {
                _cutoutPathGeom.Path = new CompositionPath(current);
            }
            _underFloatingVisual.Clip = _cutoutClip;
        }
        catch { /* ignore geometry edge cases during window minimize */ }
    }

    private (bool vis, double x, double y, double w, double h) GetMaskRect(bool visible, FrameworkElement el)
    {
        if (!visible || el.ActualWidth < 1 || el.ActualHeight < 1) return (false, 0, 0, 0, 0);
        try
        {
            var pt = el.TransformToVisual(RootGrid).TransformPoint(new Point(0, 0));
            return (true, pt.X, pt.Y, el.ActualWidth, el.ActualHeight);
        }
        catch { return (false, 0, 0, 0, 0); }
    }

    private static bool RectEq(
        (bool vis, double x, double y, double w, double h, float op) a,
        (bool vis, double x, double y, double w, double h, float op) b)
    {
        if (a.vis != b.vis) return false;
        if (!a.vis) return true;
        return Math.Abs(a.x - b.x) < 0.25 && Math.Abs(a.y - b.y) < 0.25 &&
               Math.Abs(a.w - b.w) < 0.25 && Math.Abs(a.h - b.h) < 0.25 &&
               Math.Abs(a.op - b.op) < 0.005f;
    }

    // =========================================================================
    // Auto-Hiding Titlebar & Adaptive Floating OSC Capsule
    // =========================================================================

    private bool ShouldHoldTitleBar()
    {
        if (_rightOpen) return false;
        if (!_hasMedia) return true;
        return _titlePeeking || _titleInZone || _titleHovered;
    }

    private void SetTitleBarVisible(bool visible, bool immediate = false)
    {
        _titleVisible = visible;
        TitleScrim.Visibility = _hasMedia ? Visibility.Visible : Visibility.Collapsed;

        if (immediate)
        {
            double target = visible ? 1.0 : 0.0;
            _animTitle.SetImmediate(target);
            TitleBarGrid.Opacity = target;
            TitleBarGrid.IsHitTestVisible = visible;
            TitleBarGrid.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            OsdTranslate.Y = target * 30.0;
            UpdateNativeTitleBarDragRegion();
            return;
        }

        if (visible)
        {
            TitleBarGrid.Visibility = Visibility.Visible;
            TitleBarGrid.IsHitTestVisible = true;
            UpdateNativeTitleBarDragRegion();
        }
        _animTitle.AnimateTo(visible ? 1.0 : 0.0, visible ? 150 : 170, easeOut: visible);
        EnsureMotionLoop();
    }

    private Point ScreenLParamToClientDip(IntPtr hWnd, IntPtr lParam)
    {
        var pt = new Win32Native.POINT
        {
            X = unchecked((short)(lParam.ToInt64() & 0xFFFF)),
            Y = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF))
        };
        Win32Native.ScreenToClient(hWnd, ref pt);
        double scale = GetEffectiveDpiScale();
        return new Point(pt.X / scale, pt.Y / scale);
    }

    private RectInt32? ElementToPhysicalRect(FrameworkElement el, double padDip = 0, double offsetYDip = 0)
    {
        if (el.Visibility != Visibility.Visible || el.ActualWidth < 1 || el.ActualHeight < 1) return null;
        try
        {
            double scale = GetEffectiveDpiScale();
            var pt = el.TransformToVisual(RootGrid).TransformPoint(new Point(0, 0));
            int x = (int)Math.Floor((pt.X - padDip) * scale);
            int y = (int)Math.Floor((pt.Y + offsetYDip - padDip) * scale);
            int w = (int)Math.Ceiling((el.ActualWidth + padDip * 2) * scale);
            int h = (int)Math.Ceiling((el.ActualHeight + padDip * 2) * scale);
            return new RectInt32(Math.Max(0, x), Math.Max(0, y), Math.Max(1, w), Math.Max(1, h));
        }
        catch { return null; }
    }

    private void UpdateNativeTitleBarDragRegion()
    {
        try
        {
            _nonClientSource ??= InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
            double winW = RootGrid.ActualWidth;
            double winH = RootGrid.ActualHeight;
            if (winW < 100 || winH < 100) return;

            double scale = GetEffectiveDpiScale();
            int physW = (int)Math.Ceiling(winW * scale);
            int physH = (int)Math.Ceiling(winH * scale);

            // Clear everything in fullscreen, right sidebar, or context menu so XAML handles clicks directly
            if (_isFullscreen || _rightOpen || _menuOpen)
            {
                _nonClientSource.ClearRegionRects(NonClientRegionKind.Caption);
                _nonClientSource.ClearRegionRects(NonClientRegionKind.Passthrough);
                return;
            }

            // When Settings floating card is open, keep native drag on top 38px TitleBar only
            if (_settingsOpen)
            {
                _nonClientSource.ClearRegionRects(NonClientRegionKind.Passthrough);
                if (_titleVisible)
                {
                    int capW = (int)Math.Round(Math.Max(0, winW - 134) * scale);
                    int capH = (int)Math.Round(38 * scale);
                    if (capW > 0 && capH > 0)
                        _nonClientSource.SetRegionRects(NonClientRegionKind.Caption, [new RectInt32(0, 0, capW, capH)]);
                }
                else
                {
                    _nonClientSource.ClearRegionRects(NonClientRegionKind.Caption);
                }
                return;
            }

            // Normal Home or Playback state: ENTIRE window is 100% native Win11 DWM Caption drag!
            // Punch exact Passthrough holes for interactive controls (caption buttons, Home Open button, OSC capsule).
            _nonClientSource.SetRegionRects(NonClientRegionKind.Caption, [new RectInt32(0, 0, physW, physH)]);

            var holes = new List<RectInt32>(4);
            if (_titleVisible)
            {
                int btnW = (int)Math.Ceiling(136 * scale);
                int btnH = (int)Math.Ceiling(38 * scale);
                holes.Add(new RectInt32(Math.Max(0, physW - btnW), 0, btnW, btnH));
            }
            if (!_hasMedia && EmptyStatePanel.Visibility == Visibility.Visible)
            {
                if (ElementToPhysicalRect(HomeOpenBtn, 4) is { } openRect) holes.Add(openRect);
                if (HomeLastDirBtn.Visibility == Visibility.Visible &&
                    ElementToPhysicalRect(HomeLastDirBtn, 4) is { } lastDirRect)
                {
                    holes.Add(lastDirRect);
                }
                if (HomeSettingsBtn.Visibility == Visibility.Visible &&
                    ElementToPhysicalRect(HomeSettingsBtn, 4) is { } homeSetRect)
                {
                    holes.Add(homeSetRect);
                }
            }
            if (_hasMedia && (_oscShown || _animOsc.Target > 0.5) && OscHost.Visibility == Visibility.Visible)
            {
                if (ElementToPhysicalRect(OscCapsule, 2, offsetYDip: -OscCapsuleTranslate.Y) is { } oscRect)
                    holes.Add(oscRect);
            }

            if (holes.Count > 0)
                _nonClientSource.SetRegionRects(NonClientRegionKind.Passthrough, holes.ToArray());
            else
                _nonClientSource.ClearRegionRects(NonClientRegionKind.Passthrough);
        }
        catch { /* ignore early init */ }
    }

    private bool IsCursorInTopBand()
    {
        if (!_hasMedia || _rightOpen) return false;
        if (!Win32Native.GetCursorPos(out var cur)) return false;
        if (!Win32Native.GetClientRect(_mainHwnd, out var cr)) return false;
        var origin = new Win32Native.POINT { X = cr.Left, Y = cr.Top };
        Win32Native.ClientToScreen(_mainHwnd, ref origin);
        double scale = GetEffectiveDpiScale();
        double topPx = 48 * scale;
        return cur.X >= origin.X && cur.X <= origin.X + (cr.Right - cr.Left) &&
               cur.Y >= origin.Y && cur.Y <= origin.Y + topPx;
    }

    private void UpdateTitleBarVisibility(bool immediate = false)
    {
        if (ShouldHoldTitleBar())
        {
            _titleHideTimer.Stop();
            SetTitleBarVisible(true, immediate);
            return;
        }
        if (immediate)
        {
            _titleHideTimer.Stop();
            SetTitleBarVisible(false, immediate: true);
            return;
        }
        if (!_titleHideTimer.IsRunning)
        {
            _titleHideTimer.Interval = TimeSpan.FromMilliseconds(TitleHideMs);
            _titleHideTimer.Start();
        }
    }

    private void PeekTitleBar(int durationMs = TitleOpenPeekMs)
    {
        if (!_hasMedia || _rightOpen) return;
        _titlePeeking = true;
        UpdateTitleBarVisibility();
        _titlePeekTimer.Stop();
        _titlePeekTimer.Interval = TimeSpan.FromMilliseconds(durationMs);
        _titlePeekTimer.Start();
    }

    private void ShowOsc(int? customHoldMs = null)
    {
        if (!_hasMedia || _menuOpen) return;
        _oscHideTimer.Stop();
        UpdateAdaptiveOscLayout();
        if (!_oscShown)
        {
            _oscShown = true;
            OscHost.Visibility = Visibility.Visible;
            UpdateTimeDisplay(force: true);
            _animOsc.AnimateTo(1.0, 150, easeOut: true);
            EnsureMotionLoop();
            SyncBackdropMasks(force: true);
        }
        ScheduleOscHide(customHoldMs);
    }

    private void HideOsc(bool immediate = false)
    {
        _oscHideTimer.Stop();
        _thumbs.Hide();
        _oscScrubbing = false;
        _oscHovered = false;
        if (!_oscShown && !immediate) return;
        _oscShown = false;

        if (immediate)
        {
            _animOsc.SetImmediate(0.0);
            OscOuterShadow.Opacity = 0;
            OscCapsuleTranslate.Y = 6;
            OscHost.Visibility = Visibility.Collapsed;
            SyncBackdropMasks(force: true);
            UpdateNativeTitleBarDragRegion();
        }
        else
        {
            _animOsc.AnimateTo(0.0, 180, easeOut: false);
            EnsureMotionLoop();
        }
        RefreshFullscreenCursorPolicy();
    }

    private void ScheduleOscHide(int? customMs = null)
    {
        _oscHideTimer.Stop();
        if (!_hasMedia || !_oscShown || _oscHovered || _oscScrubbing || _eofReached) return;
        int delay = customMs ?? (_oscInZone ? OscIdleHideMs : OscLeaveHideMs);
        _oscHideTimer.Interval = TimeSpan.FromMilliseconds(delay);
        _oscHideTimer.Start();
    }

    private void OscCapsule_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _oscHovered = true;
        _oscHideTimer.Stop();
        RefreshFullscreenCursorPolicy();
    }

    private void OscCapsule_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _oscHovered = false;
        ScheduleOscHide();
        RefreshFullscreenCursorPolicy();
    }

    // =========================================================================
    // Video Canvas & TitleBar Mouse Interaction
    // =========================================================================

    private void TitleBarGrid_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (_rightOpen) return;
        _titleHovered = true;
        UpdateTitleBarVisibility();
        RefreshFullscreenCursorPolicy();
    }

    private void TitleBarGrid_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _titleHovered = false;
        UpdateTitleBarVisibility();
        RefreshFullscreenCursorPolicy();
    }

    private void EnsureNcMouseLeaveTracking(IntPtr hWnd)
    {
        if (_trackingNcLeave) return;
        var tme = new Win32Native.TRACKMOUSEEVENT
        {
            cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Win32Native.TRACKMOUSEEVENT>(),
            dwFlags = Win32Native.TME_NONCLIENT | Win32Native.TME_LEAVE,
            hwndTrack = hWnd
        };
        if (Win32Native.TrackMouseEvent(ref tme))
        {
            _trackingNcLeave = true;
        }
    }

    private bool IsCursorInsideClientRect()
    {
        if (!Win32Native.GetCursorPos(out var cur)) return false;
        if (!Win32Native.GetClientRect(_mainHwnd, out var cr)) return false;
        var origin = new Win32Native.POINT { X = cr.Left, Y = cr.Top };
        Win32Native.ClientToScreen(_mainHwnd, ref origin);
        return cur.X >= origin.X && cur.X < origin.X + (cr.Right - cr.Left) &&
               cur.Y >= origin.Y && cur.Y < origin.Y + (cr.Bottom - cr.Top);
    }

    private void HandleNcMouseLeave()
    {
        _trackingNcLeave = false;
        if (!_hasMedia) return;
        // Cursor crossing from HTCAPTION into client Passthrough controls (OSC / caption buttons) stays inside client rect
        if (IsCursorInsideClientRect()) return;

        _oscInZone = false;
        _titleInZone = false;
        _titleHovered = false;
        UpdateTitleBarVisibility();
        ScheduleOscHide(OscLeaveHideMs);
    }

    private void HandleCanvasHoverDip(double x, double y)
    {
        if (!_hasMedia || Environment.TickCount64 < _suppressRevealUntil) return;

        double w = RootGrid.ActualWidth;
        double h = RootGrid.ActualHeight;
        if (w < 100 || h < 100) return;

        bool inTop = !_rightOpen && y <= TopHotzonePx;

        // Capsule-aligned bottom hotzone with gentle enter/stay hysteresis:
        // triggers right around the floating OSC capsule & down to the bottom edge without false triggers in far left/right corners.
        double rightInset = _rightOpen ? SidebarPanel.Width : 0;
        ComputeOscMetrics(w, h, rightInset, out double freeW, out double oscW, out double oscBottomGap, out _);
        double oscLeft = (freeW - oscW) * 0.5;
        double oscRight = oscLeft + oscW;
        double oscTop = h - oscBottomGap - OscHeight;

        double padX = _oscShown ? 84 : 56;
        double padTop = _oscShown ? 22 : 12;
        double zoneLeft = Math.Max(0, oscLeft - padX);
        double zoneRight = Math.Min(freeW, oscRight + padX);
        double zoneTop = Math.Max(TopHotzonePx + 12, oscTop - padTop);

        bool inBottom = !inTop && x >= zoneLeft && x <= zoneRight && y >= zoneTop;

        if (inTop != _titleInZone)
        {
            _titleInZone = inTop;
            UpdateTitleBarVisibility();
        }

        if (inBottom)
        {
            _oscInZone = true;
            ShowOsc();
        }
        else if (_oscInZone)
        {
            _oscInZone = false;
            ScheduleOscHide(OscLeaveHideMs);
        }
    }

    private void VideoCanvas_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(RootGrid);
        if (!pt.Properties.IsLeftButtonPressed) return;

        if (_menuOpen)
        {
            _lastDismissedAt = Environment.TickCount64;
            CloseContextMenu();
            return;
        }
        if (_rightOpen)
        {
            _lastDismissedAt = Environment.TickCount64;
            SetRightOpen(false);
            return;
        }
    }

    private void VideoCanvas_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        BumpFullscreenCursor();
        var pt = e.GetCurrentPoint(RootGrid);
        HandleCanvasHoverDip(pt.Position.X, pt.Position.Y);
    }

    private void VideoCanvas_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
    }

    private void VideoCanvas_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (!_hasMedia) return;
        if (_menuOpen || _rightOpen || Environment.TickCount64 - _lastDismissedAt < 320) return;
        ToggleFullscreen();
    }

    private void VideoCanvas_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (!_hasMedia) return;
        int delta = e.GetCurrentPoint(VideoCanvas).Properties.MouseWheelDelta;
        VolumeBy(delta > 0 ? 5 : -5);
        e.Handled = true;
    }

    private void VideoCanvas_RightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var pt = e.GetPosition(RootGrid);
        OpenContextMenu(pt.X, pt.Y);
        e.Handled = true;
    }

    private void RootGrid_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_hasMedia) return;
        _oscInZone = false;
        _titleInZone = false;
        _titleHovered = false;
        UpdateTitleBarVisibility();
        ScheduleOscHide(OscLeaveHideMs);
    }

    // =========================================================================
    // Fullscreen, Maximize, Always-on-Top
    // =========================================================================

    private void ToggleMaximize()
    {
        if (AppWindow.Presenter is not OverlappedPresenter p) return;
        if (Win32Native.IsZoomed(_mainHwnd))
        {
            p.Restore();
            _isMaximized = false;
        }
        else
        {
            p.Maximize();
            _isMaximized = true;
        }
        SyncWindowFrameTheme();
        UpdateCaptionIcons();
        _videoHost.SyncToOverlay(_mainHwnd, _isFullscreen, forceZOrder: true);
        UpdateNativeTitleBarDragRegion();
        SyncBackdropMasks(force: true);
    }

    private void ToggleFullscreen()
    {
        long now = Environment.TickCount64;
        if (now - _lastFullscreenToggleAt < 150) return;
        _lastFullscreenToggleAt = now;

        CloseContextMenu();
        _thumbs.Hide();
        _suppressRevealUntil = now + 380;
        _oscInZone = false;
        _titleInZone = false;
        _titleHovered = false;
        _titlePeeking = false;

        // Cloak MainWindow across the presenter switch (VideoHostWindow stays visible underneath)
        // so DWM never composites a transient system caption bar or min/max/close buttons.
        Win32Native.SetCloaked(_mainHwnd, true);

        if (_isFullscreen)
        {
            _isFullscreen = false;
            // Reuse the original pre-configured OverlappedPresenter (hasTitleBar already false)
            // so Windows never flashes a default accent titlebar and subsequent fullscreen entries work cleanly.
            var p = _overlappedPresenter ?? OverlappedPresenter.Create();
            p.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
            p.IsResizable = true;
            p.IsMinimizable = true;
            p.IsMaximizable = true;
            p.IsAlwaysOnTop = _alwaysOnTop;
            AppWindow.SetPresenter(p);

            if (_preFsWasMaximized)
            {
                if (_lastNormalBounds is { } nb) AppWindow.MoveAndResize(nb);
                p.Maximize();
                _isMaximized = true;
            }
            else if (_preFsBounds is { } b)
            {
                AppWindow.MoveAndResize(b);
                _isMaximized = false;
            }
            else if (_lastNormalBounds is { } nb2)
            {
                AppWindow.MoveAndResize(nb2);
                _isMaximized = false;
            }
            else
            {
                _isMaximized = Win32Native.IsZoomed(_mainHwnd);
            }

            SyncWindowFrameTheme();
            _backdrop.ReapplyDwmTransparency();
            _videoHost.SyncToOverlay(_mainHwnd, forceSquareCorners: false, forceZOrder: true);
        }
        else
        {
            _isFullscreen = true;
            _preFsWasMaximized = Win32Native.IsZoomed(_mainHwnd);
            if (_preFsWasMaximized)
            {
                Win32Native.GetMonitorRects(_mainHwnd, out var curMon, out _);
                if (AppWindow.Presenter is OverlappedPresenter curP)
                {
                    curP.Restore();
                }
                var pos = AppWindow.Position;
                if (pos.X < curMon.Left || pos.X >= curMon.Right || pos.Y < curMon.Top || pos.Y >= curMon.Bottom)
                {
                    AppWindow.Move(new PointInt32(curMon.Left + 80, curMon.Top + 80));
                }
            }
            else
            {
                _preFsBounds = new RectInt32(
                    AppWindow.Position.X, AppWindow.Position.Y,
                    AppWindow.Size.Width, AppWindow.Size.Height);
            }
            AppWindow.SetPresenter(FullScreenPresenter.Create());
            SyncWindowFrameTheme();
            _backdrop.ReapplyDwmTransparency();
            _videoHost.SyncToOverlay(_mainHwnd, forceSquareCorners: true, forceZOrder: true);
            HideOsc(immediate: true);
        }

        UpdateTitleBarVisibility(immediate: true);
        UpdateCaptionIcons();
        UpdateNativeTitleBarDragRegion();
        RefreshFullscreenCursorPolicy();
        SyncBackdropMasks(force: true);

        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (_shutdownStarted) return;
            SyncWindowFrameTheme();
            _backdrop.ReapplyDwmTransparency();
            Win32Native.SetCloaked(_mainHwnd, false);
            _videoHost.SyncToOverlay(_mainHwnd, _isFullscreen, forceZOrder: true);
            SyncBackdropMasks(force: true);
        });
    }

    private void ToggleAlwaysOnTop()
    {
        ApplyAlwaysOnTop(!_alwaysOnTop, showOsd: true);
    }

    private void ApplyAlwaysOnTop(bool onTop, bool showOsd)
    {
        _alwaysOnTop = onTop;
        _store.Settings.AlwaysOnTop = onTop;
        _store.Save();

        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.IsAlwaysOnTop = onTop;
        }
        _videoHost.SyncToOverlay(_mainHwnd, _isFullscreen, forceZOrder: true);
        if (showOsd)
        {
            ShowOsdText(T(onTop ? "toast.alwaysOnTopOn" : "toast.alwaysOnTopOff"), 1300);
        }
    }

    // =========================================================================
    // Panels: Right Sidebar, Floating Settings Card, Context Menu
    // =========================================================================

    private void ToggleRightPanel(RightPanelTab? targetTab = null)
    {
        if (!_hasMedia)
        {
            if (_rightOpen) SetRightOpen(false);
            else OpenHomeLastDir();
            return;
        }
        if (targetTab.HasValue && _rightOpen && _rightTab != targetTab.Value)
        {
            SetRightTab(targetTab.Value);
            return;
        }
        if (targetTab.HasValue) SetRightTab(targetTab.Value);
        SetRightOpen(!_rightOpen);
    }

    private void SetRightOpen(bool open)
    {
        bool canOpen = _hasMedia || _browseDir is not null;
        bool next = canOpen && open;
        _rightOpen = next;
        OscPanelDot.Visibility = next ? Visibility.Visible : Visibility.Collapsed;

        if (next)
        {
            UpdateAdaptiveSidebarWidth();
            SidebarPanel.Visibility = Visibility.Visible;
            CloseContextMenu();
            _titlePeeking = false;
            _titleInZone = false;
            _titleHovered = false;
            UpdateTitleBarVisibility(immediate: true);
            RebuildPlaylistUi();
            RebuildTracksUi();
            if (_rightTab == RightPanelTab.Playlist) ScrollActivePlaylistIntoView();
            _animSidebar.AnimateTo(1.0, 180, easeOut: true);
            EnsureMotionLoop();
            DispatcherQueue.TryEnqueue(() => AnimateSidebarTabPill(immediate: true));
        }
        else
        {
            CloseSortPopover();
            _animSidebar.AnimateTo(0.0, 150, easeOut: false);
            EnsureMotionLoop();
            if (!_hasMedia) UpdateTitleBarVisibility();
            // Deferred auto-fit: snap window smoothly to current video ratio once sidebar closes
            FitWindowToVideo();
        }

        UpdateAdaptiveOscLayout();
        UpdateAdaptiveHomeCentering();
        UpdateNativeTitleBarDragRegion();
        RefreshFullscreenCursorPolicy();
        SyncBackdropMasks(force: true);
    }

    private void SetRightTab(RightPanelTab tab)
    {
        CloseSortPopover();
        _rightTab = tab;
        bool isPl = tab == RightPanelTab.Playlist;
        PlaylistTabHost.Visibility = isPl ? Visibility.Visible : Visibility.Collapsed;
        TracksTabHost.Visibility = isPl ? Visibility.Collapsed : Visibility.Visible;
        TabPlaylistText.Foreground = isPl ? BrushWhite : BrushTextDim;
        TabPlaylistText.FontWeight = isPl ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        TabTracksText.Foreground = isPl ? BrushTextDim : BrushWhite;
        TabTracksText.FontWeight = isPl ? Microsoft.UI.Text.FontWeights.Normal : Microsoft.UI.Text.FontWeights.SemiBold;
        AnimateSidebarTabPill(immediate: false);
        if (isPl)
        {
            RebuildPlaylistUi();
            ScrollActivePlaylistIntoView();
        }
        else
        {
            RebuildTracksUi();
        }
    }

    private void ToggleSettings(SettingsTab? targetTab = null)
    {
        if (targetTab.HasValue && _settingsOpen && _settingsTab != targetTab.Value)
        {
            SetSettingsTab(targetTab.Value);
            return;
        }
        if (targetTab.HasValue) SetSettingsTab(targetTab.Value);
        SetSettingsOpen(!_settingsOpen);
    }

    private void SetSettingsOpen(bool open)
    {
        _settingsOpen = open;
        OscSettingsDot.Visibility = open ? Visibility.Visible : Visibility.Collapsed;

        if (open)
        {
            SettingsLayer.Visibility = Visibility.Visible;
            CloseContextMenu();
            if (!_settingsPositioned)
            {
                _settingsPositioned = true;
                double availW = RootGrid.ActualWidth - (_rightOpen ? SidebarPanel.Width : 0);
                double winH = RootGrid.ActualHeight;
                double left = Math.Max(16, (availW - SettingsCard.Width) * 0.5);
                double top = Math.Max(46, (winH - SettingsCard.Height) * 0.45);
                Canvas.SetLeft(SettingsCard, Math.Round(left));
                Canvas.SetTop(SettingsCard, Math.Round(top));
            }
            ClampSettingsCardIntoView();
            _animSettings.AnimateTo(1.0, 150, easeOut: true);
            EnsureMotionLoop();
            DispatcherQueue.TryEnqueue(() =>
            {
                AnimateSettingsTabPill(immediate: true);
                UpdateFrostBarUi();
            });
        }
        else
        {
            _animSettings.AnimateTo(0.0, 110, easeOut: false);
            EnsureMotionLoop();
        }

        UpdateNativeTitleBarDragRegion();
        RefreshFullscreenCursorPolicy();
        SyncBackdropMasks(force: true);
    }

    private void SetSettingsTab(SettingsTab tab)
    {
        _settingsTab = tab;
        SettingsGeneralView.Visibility = tab == SettingsTab.Settings ? Visibility.Visible : Visibility.Collapsed;
        SettingsShortcutsView.Visibility = tab == SettingsTab.Shortcuts ? Visibility.Visible : Visibility.Collapsed;
        SettingsAboutView.Visibility = tab == SettingsTab.About ? Visibility.Visible : Visibility.Collapsed;

        SetTabGeneralText.Foreground = tab == SettingsTab.Settings ? BrushWhite : BrushTextDim;
        SetTabGeneralText.FontWeight = tab == SettingsTab.Settings ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        SetTabShortcutsText.Foreground = tab == SettingsTab.Shortcuts ? BrushWhite : BrushTextDim;
        SetTabShortcutsText.FontWeight = tab == SettingsTab.Shortcuts ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        SetTabAboutText.Foreground = tab == SettingsTab.About ? BrushWhite : BrushTextDim;
        SetTabAboutText.FontWeight = tab == SettingsTab.About ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        AnimateSettingsTabPill(immediate: false);
    }

    private void OpenContextMenu(double x, double y)
    {
        _thumbs.Hide();
        RebuildContextMenu();
        ContextMenuBackdrop.Visibility = Visibility.Visible;
        _menuOpen = true;

        ContextMenuCard.Measure(new Size(400, 600));
        double mw = Math.Max(220, ContextMenuCard.DesiredSize.Width);
        double mh = Math.Max(100, ContextMenuCard.DesiredSize.Height);
        double winW = RootGrid.ActualWidth;
        double winH = RootGrid.ActualHeight;

        double left = x + mw > winW - 8 ? Math.Max(8, x - mw) : Math.Max(8, x);
        double top = y + mh > winH - 8 ? Math.Max(8, winH - mh - 8) : Math.Max(8, y);
        Canvas.SetLeft(ContextMenuCard, Math.Round(left));
        Canvas.SetTop(ContextMenuCard, Math.Round(top));

        _animMenu.SetImmediate(0.0);
        ContextMenuCard.Opacity = 0;
        ContextMenuTranslate.Y = -4.0;
        _animMenu.AnimateTo(1.0, 130, easeOut: true);
        EnsureMotionLoop();

        UpdateNativeTitleBarDragRegion();
        RefreshFullscreenCursorPolicy();
        SyncBackdropMasks(force: true);
    }

    private void CloseContextMenu(bool immediate = false)
    {
        if (!_menuOpen && !immediate) return;
        _menuOpen = false;
        if (immediate)
        {
            _animMenu.SetImmediate(0.0);
            ContextMenuCard.Opacity = 0;
            ContextMenuTranslate.Y = -4.0;
            ContextMenuBackdrop.Visibility = Visibility.Collapsed;
            SyncBackdropMasks(force: true);
        }
        else
        {
            _animMenu.AnimateTo(0.0, 95, easeOut: false);
            EnsureMotionLoop();
        }
        UpdateNativeTitleBarDragRegion();
        RefreshFullscreenCursorPolicy();
    }

    private void ContextMenuBackdrop_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.OriginalSource is DependencyObject src && IsDescendantOf(src, ContextMenuCard)) return;
        CloseContextMenu();
    }

    // =========================================================================
    // 120fps Right Sidebar Left-Edge Resize
    // =========================================================================

    private void SidebarResizeGrip_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        SidebarResizeGrip.BorderBrush = new SolidColorBrush(Color.FromArgb(72, 255, 255, 255));
        SidebarResizeGrip.BorderThickness = new Thickness(1.5, 0, 0, 0);
    }

    private void SidebarResizeGrip_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_resizingSidebar) SidebarResizeGrip.BorderThickness = new Thickness(0);
    }

    private void SidebarResizeGrip_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(RootGrid);
        if (!pt.Properties.IsLeftButtonPressed) return;
        _resizingSidebar = true;
        _resizeStartX = pt.Position.X;
        _resizeStartWidth = SidebarPanel.Width;
        SidebarResizeGrip.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void SidebarResizeGrip_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_resizingSidebar) return;
        double dx = e.GetCurrentPoint(RootGrid).Position.X - _resizeStartX;
        double maxW = Math.Max(RightPanelMinW, Math.Min(RightPanelMaxW, RootGrid.ActualWidth * 0.54));
        double nextW = Math.Round(Math.Clamp(_resizeStartWidth - dx, RightPanelMinW, maxW));
        _rightPanelCustomW = nextW;
        SidebarPanel.Width = nextW;
        UpdateAdaptiveOscLayout();
        UpdateAdaptiveHomeCentering();

        double x = Math.Max(0, RootGrid.ActualWidth - nextW);
        float op = (float)_animSidebar.Current;
        _lastSidebar = (true, x, 0, nextW, RootGrid.ActualHeight, op);
        _backdrop.SetSidebarRect(true, x, 0, nextW, RootGrid.ActualHeight, op);
        e.Handled = true;
    }

    private void SidebarResizeGrip_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_resizingSidebar) return;
        _resizingSidebar = false;
        SidebarResizeGrip.ReleasePointerCapture(e.Pointer);
        SidebarResizeGrip.BorderThickness = new Thickness(0);
        _store.Window.RightPanelWidth = (int)Math.Round(_rightPanelCustomW);
        _store.Save();
        SyncBackdropMasks(force: true);
    }

    // =========================================================================
    // 120fps Floating Settings Card Drag & 8-Edge Resize (ZERO Black Block!)
    // =========================================================================

    private void ClampSettingsCardIntoView()
    {
        double winW = RootGrid.ActualWidth;
        double winH = RootGrid.ActualHeight;
        if (winW < 200 || winH < 200) return;

        double minW = Math.Min(SettingsMinW, Math.Max(320.0, winW - 20.0));
        double maxW = Math.Max(minW, winW - 24.0);
        double maxH = Math.Max(SettingsMinH, winH - 56.0);
        double w = Math.Clamp(SettingsCard.Width, minW, maxW);
        double h = Math.Clamp(SettingsCard.Height, Math.Min(SettingsMinH, maxH), maxH);
        double left = Math.Clamp(Canvas.GetLeft(SettingsCard), 10, Math.Max(10, winW - w - 10));
        double top = Math.Clamp(Canvas.GetTop(SettingsCard), 42, Math.Max(42, winH - h - 10));

        SettingsCard.Width = w;
        SettingsCard.Height = h;
        Canvas.SetLeft(SettingsCard, left);
        Canvas.SetTop(SettingsCard, top);
    }

    private void SettingsDragHeader_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.OriginalSource is DependencyObject src &&
            (IsDescendantOf(src, CloseSettingsBtn) || IsDescendantOf(src, SettingsTabsHost)))
            return;
        var pt = e.GetCurrentPoint(RootGrid);
        if (!pt.Properties.IsLeftButtonPressed) return;
        _draggingSettings = true;
        _settingsDragStart = pt.Position;
        _settingsDragOrigLeft = Canvas.GetLeft(SettingsCard);
        _settingsDragOrigTop = Canvas.GetTop(SettingsCard);
        SettingsDragHeader.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void SettingsDragHeader_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_draggingSettings) return;
        var pt = e.GetCurrentPoint(RootGrid).Position;
        double maxLeft = Math.Max(8, RootGrid.ActualWidth - SettingsCard.Width - 8);
        double maxTop = Math.Max(42, RootGrid.ActualHeight - SettingsCard.Height - 8);
        double left = Math.Clamp(_settingsDragOrigLeft + (pt.X - _settingsDragStart.X), 8, maxLeft);
        double top = Math.Clamp(_settingsDragOrigTop + (pt.Y - _settingsDragStart.Y), 42, maxTop);

        Canvas.SetLeft(SettingsCard, left);
        Canvas.SetTop(SettingsCard, top);

        float setOp = (float)_animSettings.Current;
        _lastSettings = (true, left, top, SettingsCard.Width, SettingsCard.Height, setOp);
        _backdrop.SetSettingsRect(true, left, top, SettingsCard.Width, SettingsCard.Height, setOp);
        UpdateUnderFloatingCutout(_lastSettings, _lastMenu);
        e.Handled = true;
    }

    private void SettingsDragHeader_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_draggingSettings) return;
        _draggingSettings = false;
        SettingsDragHeader.ReleasePointerCapture(e.Pointer);
    }

    private void SettingsResizeGrip_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement grip || grip.Tag is not string edge) return;
        var pt = e.GetCurrentPoint(RootGrid);
        if (!pt.Properties.IsLeftButtonPressed) return;

        _settingsResizeEdge = edge;
        _settingsResizeStart = pt.Position;
        _settingsOrigLeft = Canvas.GetLeft(SettingsCard);
        _settingsOrigTop = Canvas.GetTop(SettingsCard);
        _settingsOrigW = SettingsCard.Width;
        _settingsOrigH = SettingsCard.Height;
        grip.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void SettingsResizeGrip_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_settingsResizeEdge is null) return;
        var pt = e.GetCurrentPoint(RootGrid).Position;
        double dx = pt.X - _settingsResizeStart.X;
        double dy = pt.Y - _settingsResizeStart.Y;

        double winW = RootGrid.ActualWidth;
        double winH = RootGrid.ActualHeight;

        double left = _settingsOrigLeft;
        double top = _settingsOrigTop;
        double right = _settingsOrigLeft + _settingsOrigW;
        double bottom = _settingsOrigTop + _settingsOrigH;

        if (_settingsResizeEdge.Contains('W')) left = Math.Clamp(_settingsOrigLeft + dx, 8, right - SettingsMinW);
        if (_settingsResizeEdge.Contains('E')) right = Math.Clamp(right + dx, left + SettingsMinW, winW - 8);
        if (_settingsResizeEdge.Contains('N')) top = Math.Clamp(_settingsOrigTop + dy, 42, bottom - SettingsMinH);
        if (_settingsResizeEdge.Contains('S')) bottom = Math.Clamp(bottom + dy, top + SettingsMinH, winH - 8);

        double w = right - left;
        double h = bottom - top;

        Canvas.SetLeft(SettingsCard, left);
        Canvas.SetTop(SettingsCard, top);
        SettingsCard.Width = w;
        SettingsCard.Height = h;

        float setOp = (float)_animSettings.Current;
        _lastSettings = (true, left, top, w, h, setOp);
        _backdrop.SetSettingsRect(true, left, top, w, h, setOp);
        UpdateUnderFloatingCutout(_lastSettings, _lastMenu);
        e.Handled = true;
    }

    private void SettingsResizeGrip_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_settingsResizeEdge is null) return;
        _settingsResizeEdge = null;
        if (sender is FrameworkElement grip) grip.ReleasePointerCapture(e.Pointer);
        SyncBackdropMasks(force: true);
    }

    // =========================================================================
    // Drag & Drop File Handling (Full-Window Native OLE + XAML Sidebar Append)
    // =========================================================================

    private void RootGrid_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_xamlRootSubscribed && RootGrid.XamlRoot is not null)
        {
            _xamlRootSubscribed = true;
            RootGrid.XamlRoot.Changed += XamlRoot_Changed;
        }
        _nativeDropTarget.Attach(_mainHwnd);
        SyncWindowFrameTheme();
        _backdrop.ForceRefreshBackdrop();
        _videoHost.SyncToOverlay(_mainHwnd, _isFullscreen, forceZOrder: true);
        SyncBackdropMasks(force: true);

        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (_shutdownStarted) return;
            if (!_everActivated) EnsureForegroundOnLaunch();
            SyncWindowFrameTheme();
            _backdrop.ForceRefreshBackdrop();
            _videoHost.SyncToOverlay(_mainHwnd, _isFullscreen, forceZOrder: true);
            SyncBackdropMasks(force: true);
        });

        // One-shot startup watchdog: guards against WinUI 3 / DWM cold-start race where an initial
        // unactivated window shows only its 1px border until minimize/restore triggers a repaint.
        var startupGuard = DispatcherQueue.CreateTimer();
        startupGuard.Interval = TimeSpan.FromMilliseconds(220);
        startupGuard.IsRepeating = false;
        startupGuard.Tick += (_, _) =>
        {
            if (_shutdownStarted) return;
            if (!_everActivated) EnsureForegroundOnLaunch();
            _backdrop.ForceRefreshBackdrop();
            _videoHost.SyncToOverlay(_mainHwnd, _isFullscreen, forceZOrder: true);
            SyncBackdropMasks(force: true);
        };
        startupGuard.Start();
    }

    private bool IsScreenPointOverSidebar(int screenX, int screenY)
    {
        if (!_rightOpen || SidebarPanel.Visibility != Visibility.Visible) return false;
        var pt = new Win32Native.POINT { X = screenX, Y = screenY };
        Win32Native.ScreenToClient(_mainHwnd, ref pt);
        double scale = GetEffectiveDpiScale();
        double dipX = pt.X / scale;
        return dipX >= RootGrid.ActualWidth - SidebarPanel.Width;
    }

    private void UpdateDropRingVisual()
    {
        DropRing.Visibility = (_nativeDragOver || _xamlDragOver) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnNativeDragStateChanged(bool over, int screenX, int screenY)
    {
        if (!over)
        {
            _nativeDragOver = false;
            PlaylistDropBanner.Visibility = Visibility.Collapsed;
            UpdateDropRingVisual();
            return;
        }

        if (IsScreenPointOverSidebar(screenX, screenY))
        {
            _nativeDragOver = false;
            PlaylistDropBanner.Visibility = Visibility.Visible;
            UpdateDropRingVisual();
        }
        else
        {
            PlaylistDropBanner.Visibility = Visibility.Collapsed;
            _nativeDragOver = true;
            UpdateDropRingVisual();
        }
    }

    private void OnNativeDropFiles(string[] paths, int screenX, int screenY)
    {
        bool append = IsScreenPointOverSidebar(screenX, screenY);
        _nativeDragOver = false;
        _xamlDragOver = false;
        PlaylistDropBanner.Visibility = Visibility.Collapsed;
        UpdateDropRingVisual();
        if (paths.Length > 0)
        {
            DispatcherQueue.TryEnqueue(() => OpenPaths(paths, append));
        }
    }

    private void RootGrid_DragEnter(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            _xamlDragOver = true;
            UpdateDropRingVisual();
        }
    }

    private void RootGrid_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
            e.AcceptedOperation = DataPackageOperation.Copy;
    }

    private void RootGrid_DragLeave(object sender, DragEventArgs e)
    {
        _xamlDragOver = false;
        UpdateDropRingVisual();
    }

    private async void RootGrid_Drop(object sender, DragEventArgs e)
    {
        _xamlDragOver = false;
        _nativeDragOver = false;
        UpdateDropRingVisual();
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        string[] paths = items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToArray();
        if (paths.Length > 0) OpenPaths(paths, append: false);
    }

    private void Sidebar_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            PlaylistDropBanner.Visibility = Visibility.Visible;
            _xamlDragOver = false;
            _nativeDragOver = false;
            UpdateDropRingVisual();
            e.Handled = true;
        }
    }

    private void Sidebar_DragLeave(object sender, DragEventArgs e)
    {
        PlaylistDropBanner.Visibility = Visibility.Collapsed;
    }

    private async void Sidebar_Drop(object sender, DragEventArgs e)
    {
        PlaylistDropBanner.Visibility = Visibility.Collapsed;
        _xamlDragOver = false;
        _nativeDragOver = false;
        UpdateDropRingVisual();
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        var items = await e.DataView.GetStorageItemsAsync();
        string[] paths = items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToArray();
        if (paths.Length > 0) OpenPaths(paths, append: true);
    }
}
