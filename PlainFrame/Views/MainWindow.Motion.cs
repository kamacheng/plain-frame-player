using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using PlainFrame.Interop;
using Windows.Foundation;
using Windows.UI;

namespace PlainFrame.Views;

public sealed partial class MainWindow
{
    private const int FullscreenCursorHideMs = 1400;

    private static readonly SolidColorBrush BrushCloseHover = new(Color.FromArgb(216, 196, 43, 28));

    private struct AnimChannel
    {
        public double Current;
        public double Start;
        public double Target;
        public long StartStamp;
        public double DurationSec;
        public bool Active;
        public bool EaseOut;

        public void SetImmediate(double v)
        {
            Current = Start = Target = v;
            Active = false;
        }

        public void AnimateTo(double target, int durationMs, bool easeOut = true)
        {
            if (Math.Abs(Current - target) < 0.0005 && !Active)
            {
                Current = Target = target;
                return;
            }
            if (Active && Math.Abs(Target - target) < 0.0005) return;

            Start = Current;
            Target = target;
            StartStamp = Stopwatch.GetTimestamp();
            DurationSec = Math.Max(0.01, durationMs / 1000.0);
            EaseOut = easeOut;
            Active = true;
        }

        public bool Step(long nowStamp, double invFreq)
        {
            if (!Active) return false;
            double u = Math.Clamp((nowStamp - StartStamp) * invFreq / DurationSec, 0.0, 1.0);
            double eased = EaseOut
                ? 1.0 - Math.Pow(1.0 - u, 3.0)          // CubicOut: snappy start, silky landing
                : 1.0 - Math.Pow(1.0 - u, 2.0);         // QuadOut: nimble exit
            Current = Start + (Target - Start) * eased;
            if (u >= 1.0)
            {
                Current = Target;
                Active = false;
                return true; // just finished
            }
            return true;
        }
    }

    private static readonly double InvSwFreq = 1.0 / Stopwatch.Frequency;
    private bool _motionSubscribed;

    private AnimChannel _animOsc;
    private AnimChannel _animSidebar;
    private AnimChannel _animSettings;
    private AnimChannel _animMenu;
    private AnimChannel _animTitle;
    private AnimChannel _animOsd;
    private AnimChannel _animSeekHover;
    private AnimChannel _animVolHover;
    private AnimChannel _animFrostHover;
    private AnimChannel _animAdjust;
    private AnimChannel _animSideTabX;
    private AnimChannel _animSideTabW;
    private AnimChannel _animSetTabX;
    private AnimChannel _animSetTabW;

    // Fullscreen idle cursor hide
    private DispatcherQueueTimer _cursorHideTimer = null!;
    private bool _cursorHidden;
    private Win32Native.POINT _lastCursorMovePt;

    private void InitializeMotionSystem()
    {
        _animTitle.SetImmediate(1.0);
        _animSideTabX.SetImmediate(12.0);
        _animSideTabW.SetImmediate(52.0);
        _animSetTabX.SetImmediate(12.0);
        _animSetTabW.SetImmediate(44.0);

        _cursorHideTimer = DispatcherQueue.CreateTimer();
        _cursorHideTimer.Interval = TimeSpan.FromMilliseconds(FullscreenCursorHideMs);
        _cursorHideTimer.IsRepeating = false;
        _cursorHideTimer.Tick += (_, _) =>
        {
            if (CanAutoHideCursor()) SetCursorHidden(true);
        };
    }

    private void EnsureMotionLoop()
    {
        if (_motionSubscribed) return;
        _motionSubscribed = true;
        CompositionTarget.Rendering += OnMotionFrame;
    }

    private bool HasActiveAnimation() =>
        _animOsc.Active || _animSidebar.Active || _animSettings.Active || _animMenu.Active ||
        _animTitle.Active || _animOsd.Active || _animSeekHover.Active || _animVolHover.Active ||
        _animFrostHover.Active || _animAdjust.Active || _animSideTabX.Active || _animSideTabW.Active ||
        _animSetTabX.Active || _animSetTabW.Active;

    private void OnMotionFrame(object? sender, object e)
    {
        long now = Stopwatch.GetTimestamp();
        bool needBackdropSync = false;

        // 1. Floating Bottom OSC Capsule (fade + subtle rise/sink, synced with Acrylic mask!)
        if (_animOsc.Step(now, InvSwFreq))
        {
            double t = _animOsc.Current;
            OscOuterShadow.Opacity = t;
            OscCapsuleTranslate.Y = (1.0 - t) * (_animOsc.Target > 0.5 ? 8.0 : 6.0);
            needBackdropSync = true;
            if (!_animOsc.Active && _animOsc.Target <= 0.001)
            {
                OscHost.Visibility = Visibility.Collapsed;
                UpdateNativeTitleBarDragRegion();
            }
        }

        // 2. Right Media Sidebar (slide + fade + smooth OSC & Home re-centering, synced with Acrylic mask!)
        if (_animSidebar.Step(now, InvSwFreq))
        {
            double t = _animSidebar.Current;
            SidebarPanel.Opacity = t;
            SidebarTranslate.X = (1.0 - t) * 28.0;
            UpdateAdaptiveOscLayout();
            UpdateAdaptiveHomeCentering();
            needBackdropSync = true;
            if (!_animSidebar.Active && _animSidebar.Target <= 0.001)
            {
                SidebarPanel.Visibility = Visibility.Collapsed;
                UpdateNativeTitleBarDragRegion();
            }
        }

        // 3. Floating Settings Card (micro scale 0.96 -> 1.0 + fade, synced with Acrylic mask + Win2D cutout!)
        if (_animSettings.Step(now, InvSwFreq))
        {
            double t = _animSettings.Current;
            SettingsCard.Opacity = t;
            double s = 0.96 + 0.04 * t;
            SettingsCardScale.ScaleX = s;
            SettingsCardScale.ScaleY = s;
            needBackdropSync = true;
            if (!_animSettings.Active && _animSettings.Target <= 0.001)
            {
                SettingsLayer.Visibility = Visibility.Collapsed;
                UpdateNativeTitleBarDragRegion();
            }
        }

        // 4. Right-Click Context Menu (fade + 4px drop, synced with Acrylic mask + Win2D cutout!)
        if (_animMenu.Step(now, InvSwFreq))
        {
            double t = _animMenu.Current;
            ContextMenuCard.Opacity = t;
            ContextMenuTranslate.Y = (1.0 - t) * -4.0;
            needBackdropSync = true;
            if (!_animMenu.Active && _animMenu.Target <= 0.001)
            {
                ContextMenuBackdrop.Visibility = Visibility.Collapsed;
                UpdateNativeTitleBarDragRegion();
            }
        }

        // 5. Auto-hiding TitleBar + smooth OSD vertical offset
        if (_animTitle.Step(now, InvSwFreq))
        {
            double t = _animTitle.Current;
            TitleBarGrid.Opacity = t;
            TitleBarGrid.IsHitTestVisible = t > 0.35;
            OsdTranslate.Y = t * 30.0;
            if (!_animTitle.Active && _animTitle.Target <= 0.001)
            {
                TitleBarGrid.Visibility = Visibility.Collapsed;
                UpdateNativeTitleBarDragRegion();
            }
        }

        // 6. Top-Left Pure Text OSD (micro scale + fade)
        if (_animOsd.Step(now, InvSwFreq))
        {
            double t = _animOsd.Current;
            OsdBadge.Opacity = t;
            double s = 0.96 + 0.04 * t;
            OsdScale.ScaleX = s;
            OsdScale.ScaleY = s;
            if (!_animOsd.Active && _animOsd.Target <= 0.001)
            {
                OsdBadge.Visibility = Visibility.Collapsed;
            }
        }

        // 7. SeekBar hover growth (3px -> 5px track, thumb fade + scale)
        if (_animSeekHover.Step(now, InvSwFreq))
        {
            double t = _animSeekHover.Current;
            double h = 3.0 + 2.0 * t;
            SeekTrack.Height = h;
            SeekFill.Height = h;
            SeekThumb.Opacity = t;
            double s = 0.65 + 0.35 * t;
            SeekThumbScale.ScaleX = s;
            SeekThumbScale.ScaleY = s;
        }

        // 8. Volume bar hover micro-growth
        if (_animVolHover.Step(now, InvSwFreq))
        {
            double t = _animVolHover.Current;
            double h = 3.0 + 1.0 * t;
            VolumeTrack.Height = h;
            VolumeFill.Height = h;
            double s = 0.9 + 0.16 * t;
            VolumeThumbScale.ScaleX = s;
            VolumeThumbScale.ScaleY = s;
        }

        // 9. Settings Frost bar hover micro-growth
        if (_animFrostHover.Step(now, InvSwFreq))
        {
            double t = _animFrostHover.Current;
            double h = 3.0 + 1.2 * t;
            FrostTrack.Height = h;
            FrostFill.Height = h;
            double s = 0.92 + 0.14 * t;
            FrostThumbScale.ScaleX = s;
            FrostThumbScale.ScaleY = s;
        }

        // 10. Collapsible Adjust drawer + rotating chevron
        if (_animAdjust.Step(now, InvSwFreq))
        {
            double t = _animAdjust.Current;
            AdjustChevronRotate.Angle = 90.0 * t;
            AdjustBody.Opacity = t;
            if (!_animAdjust.Active && _animAdjust.Target <= 0.001)
            {
                AdjustBody.Visibility = Visibility.Collapsed;
            }
        }

        // 11. Sliding Tab Underline Indicators
        if (_animSideTabX.Step(now, InvSwFreq)) SidebarTabPillX.X = _animSideTabX.Current;
        if (_animSideTabW.Step(now, InvSwFreq)) SidebarTabPill.Width = Math.Max(8, _animSideTabW.Current);
        if (_animSetTabX.Step(now, InvSwFreq)) SettingsTabPillX.X = _animSetTabX.Current;
        if (_animSetTabW.Step(now, InvSwFreq)) SettingsTabPill.Width = Math.Max(8, _animSetTabW.Current);

        if (needBackdropSync)
        {
            SyncBackdropMasks(force: false);
        }

        if (!HasActiveAnimation())
        {
            CompositionTarget.Rendering -= OnMotionFrame;
            _motionSubscribed = false;
        }
    }

    private void AnimateSidebarTabPill(bool immediate = false)
    {
        Button targetBtn = _rightTab == Models.RightPanelTab.Playlist ? TabPlaylistBtn : TabTracksBtn;
        if (targetBtn.ActualWidth < 1) return;
        try
        {
            const double pad = 12.0;
            double x = targetBtn.TransformToVisual(SidebarTabsHost).TransformPoint(new Point(0, 0)).X + pad;
            double w = Math.Max(24.0, targetBtn.ActualWidth - pad * 2.0);
            if (immediate)
            {
                _animSideTabX.SetImmediate(x);
                _animSideTabW.SetImmediate(w);
                SidebarTabPillX.X = x;
                SidebarTabPill.Width = w;
            }
            else
            {
                _animSideTabX.AnimateTo(x, 180, easeOut: true);
                _animSideTabW.AnimateTo(w, 180, easeOut: true);
                EnsureMotionLoop();
            }
        }
        catch { }
    }

    private void AnimateSettingsTabPill(bool immediate = false)
    {
        Button targetBtn = _settingsTab switch
        {
            Models.SettingsTab.Shortcuts => SetTabShortcutsBtn,
            Models.SettingsTab.About => SetTabAboutBtn,
            _ => SetTabGeneralBtn
        };
        if (targetBtn.ActualWidth < 1) return;
        try
        {
            const double pad = 12.0;
            double x = targetBtn.TransformToVisual(SettingsTabsHost).TransformPoint(new Point(0, 0)).X + pad;
            double w = Math.Max(24.0, targetBtn.ActualWidth - pad * 2.0);
            if (immediate)
            {
                _animSetTabX.SetImmediate(x);
                _animSetTabW.SetImmediate(w);
                SettingsTabPillX.X = x;
                SettingsTabPill.Width = w;
            }
            else
            {
                _animSetTabX.AnimateTo(x, 180, easeOut: true);
                _animSetTabW.AnimateTo(w, 180, easeOut: true);
                EnsureMotionLoop();
            }
        }
        catch { }
    }

    // ---- Tactile Micro-Interaction & Close Button Hover ----

    private void MicroBtn_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.RenderTransform is ScaleTransform st)
        {
            st.ScaleX = 0.91;
            st.ScaleY = 0.91;
        }
    }

    private void MicroBtn_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.RenderTransform is ScaleTransform st)
        {
            st.ScaleX = 1.0;
            st.ScaleY = 1.0;
        }
    }

    private void WinCloseBtn_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        WinCloseBtn.Background = BrushCloseHover;
    }

    private void WinCloseBtn_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        WinCloseBtn.Background = BrushTransparent;
    }

    // ---- Fullscreen Auto-Hide Cursor (strictly ref-count balanced!) ----

    private bool CanAutoHideCursor() =>
        _isFullscreen && _hasMedia && !_rightOpen && !_settingsOpen && !_menuOpen &&
        !_oscHovered && !_oscScrubbing && !_titleHovered;

    private void BumpFullscreenCursor()
    {
        if (Win32Native.GetCursorPos(out var cur))
        {
            if (cur.X == _lastCursorMovePt.X && cur.Y == _lastCursorMovePt.Y && _cursorHidden) return;
            _lastCursorMovePt = cur;
        }

        SetCursorHidden(false);
        _cursorHideTimer.Stop();
        if (CanAutoHideCursor())
        {
            _cursorHideTimer.Start();
        }
    }

    private void RefreshFullscreenCursorPolicy()
    {
        if (!CanAutoHideCursor())
        {
            _cursorHideTimer.Stop();
            SetCursorHidden(false);
        }
        else if (!_cursorHideTimer.IsRunning && !_cursorHidden)
        {
            _cursorHideTimer.Start();
        }
    }

    private void SetCursorHidden(bool hidden)
    {
        if (_cursorHidden == hidden) return;
        _cursorHidden = hidden;
        if (hidden)
        {
            while (Win32Native.ShowCursor(false) >= 0) { }
        }
        else
        {
            while (Win32Native.ShowCursor(true) < 0) { }
        }
    }
}
