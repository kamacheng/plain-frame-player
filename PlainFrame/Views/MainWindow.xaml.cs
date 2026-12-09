using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PlainFrame.Interop;
using PlainFrame.Localization;
using PlainFrame.Models;
using PlainFrame.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;

namespace PlainFrame.Views;

public sealed partial class MainWindow : Window
{
    private const nuint SubclassId = 1;
    private const int WinMinW = 380;
    private const int WinMinH = 360;
    private const double RightPanelMinW = 220;
    private const double RightPanelMaxW = 480;
    private const double SettingsMinW = 440;
    private const double SettingsMinH = 340;

    private static readonly PropertyInfo? ProtectedCursorProp = GetProtectedCursorProperty();

    [DynamicDependency(DynamicallyAccessedMemberTypes.NonPublicProperties, typeof(UIElement))]
    private static PropertyInfo? GetProtectedCursorProperty() =>
        typeof(UIElement).GetProperty("ProtectedCursor", BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly SolidColorBrush BrushTransparent = new(Colors.Transparent);
    private static readonly SolidColorBrush BrushChoiceActiveBg = new(Color.FromArgb(42, 255, 255, 255));
    private static readonly SolidColorBrush BrushChoiceActiveFg = new(Color.FromArgb(250, 255, 255, 255));
    private static readonly SolidColorBrush BrushChoiceIdleFg = new(Color.FromArgb(165, 255, 255, 255));
    private static readonly SolidColorBrush BrushRowActiveBg = new(Color.FromArgb(36, 255, 255, 255));
    private static readonly SolidColorBrush BrushRowActiveBorder = new(Color.FromArgb(34, 255, 255, 255));
    private static readonly SolidColorBrush BrushRowHoverBg = new(Color.FromArgb(18, 255, 255, 255));
    private static readonly SolidColorBrush BrushJumpIdleBg = new(Color.FromArgb(15, 255, 255, 255));
    private static readonly SolidColorBrush BrushJumpHoverBg = new(Color.FromArgb(28, 255, 255, 255));
    private static readonly SolidColorBrush BrushDividerSubtle = new(Color.FromArgb(16, 255, 255, 255));
    private static readonly SolidColorBrush BrushPrimaryCtaBg = new(Color.FromArgb(236, 242, 242, 246));
    private static readonly SolidColorBrush BrushPrimaryCtaFg = new(Color.FromArgb(255, 18, 20, 24));
    private static readonly SolidColorBrush BrushSecondaryCtaBg = new(Color.FromArgb(24, 255, 255, 255));
    private static readonly SolidColorBrush BrushErrorText = new(Color.FromArgb(230, 248, 198, 196));
    private static readonly SolidColorBrush BrushWhite = new(Color.FromArgb(245, 255, 255, 255));
    private static readonly SolidColorBrush BrushTextMid = new(Color.FromArgb(196, 255, 255, 255));
    private static readonly SolidColorBrush BrushTextDim = new(Color.FromArgb(128, 255, 255, 255));
    private static readonly SolidColorBrush BrushIconDim = new(Color.FromArgb(136, 255, 255, 255));
    private static readonly SolidColorBrush BrushIconBright = new(Color.FromArgb(255, 255, 255, 255));

    private readonly SettingsStore _store = new();
    private readonly VideoHostWindow _videoHost = new();
    private readonly MaskedAcrylicBackdrop _backdrop = new();
    private readonly LibMpvClient _mpv = new();
    private readonly ThumbnailService _thumbs = new();
    private readonly NativeDropTarget _nativeDropTarget;
    private readonly Win32Native.SubclassProcDelegate _subclassProc;
    private readonly IntPtr _mainHwnd;
    private readonly string[] _startupFiles;

    // Playback state
    private bool _hasMedia;
    private string _currentPath = "";
    private string _currentFilename = "";
    private bool _isPaused = true;
    private bool _eofReached;
    private double _timePos;
    private double _duration;
    private int _volume = 100;
    private bool _mute;
    private double _speed = 1.0;
    private List<TrackInfo> _tracks = new();
    private int? _aid;
    private int? _sid;
    private double _audioDelay;
    private double _subDelay;
    private int _subPos = 100;
    private double _subScale = 1.0;
    private int _subBrightness = 100;
    private double _fps;
    private long _frameCount;
    private long _frameNumber;
    private double _srcAspect;
    private double _srcOutAspect;
    private long _srcW;
    private long _srcH;
    private string _lastFittedPath = "";
    private double _lastFittedAspect;
    private bool _sleepPrevented;

    // Playlist, sorting & directory browse state (intentionally stateless across launches)
    private readonly List<PlaylistItem> _playlist = new();
    private int _playlistIndex = -1;
    private int _focusedPlaylistIndex = -1;
    private bool _showPlaylistDurations;
    private PlaylistSortMode _sortMode = PlaylistSortMode.Name;
    private bool _sortAsc = true;
    private bool _sortMenuOpen;
    private bool _sortBtnHovered;
    private bool _sortPopoverHovered;
    private string? _playingDir;
    private string? _browseDir;
    private readonly List<BrowseFolderItem> _browseFolders = new();
    private readonly List<PlaylistItem> _browseVideos = new();
    private int _browseScanId;
    private int _durationProbeId;
    private FrameworkElement? _activePlaylistRow;
    private RepeatMode _repeatMode = RepeatMode.Off;
    private bool _shuffle;
    private readonly List<int> _shuffleBag = new();
    private readonly List<int> _shuffleHistory = new();
    private bool _trashingInProgress;

    // UI Panel & Window state
    private bool _rightOpen;
    private RightPanelTab _rightTab = RightPanelTab.Playlist;
    private double _rightPanelCustomW = 296;
    private bool _adjustOpen;
    private bool _settingsOpen;
    private SettingsTab _settingsTab = SettingsTab.Settings;
    private bool _menuOpen;
    private bool _isFullscreen;
    private bool _isMaximized;
    private bool _alwaysOnTop;
    private bool _preFsWasMaximized;
    private RectInt32? _preFsBounds;
    private OverlappedPresenter? _overlappedPresenter;
    private long _lastFullscreenToggleAt;
    private RectInt32? _lastNormalBounds;
    private TimeFormat _timeFormat = TimeFormat.Time;

    // Update check/download, Frost slider & shutdown state
    private bool _checkingUpdate;
    private bool _downloadingUpdate;
    private bool _installingUpdate;
    private string? _updateErrorText;
    private CancellationTokenSource? _updateCts;
    private UpdateCheckResult? _updateInfo;
    private bool _frostDragging;
    private bool _shutdownStarted;
    private bool _everActivated;

    // Aspect-locked drag-resize session origin (captured on WM_ENTERSIZEMOVE for zero-drift symmetric sizing)
    private bool _sizingHasOrigin;
    private bool _hideSidebarForResize;
    private bool _hideTitleForResize;
    private bool _systemDarkMode;
    private Win32Native.RECT _sizingOrigRect;
    private double _sizingOrigCenterX;
    private double _sizingOrigCenterY;
    private double _sizingOrigClientAr;

    public Action? BeforeProcessExit { get; set; }

    public MainWindow(string[] startupFiles)
    {
        _startupFiles = startupFiles;
        InitializeComponent();

        _mainHwnd = WindowNative.GetWindowHandle(this);
        _nativeDropTarget = new NativeDropTarget(OnNativeDragStateChanged, OnNativeDropFiles);
        _subclassProc = MainWindowSubclassProc;
        Win32Native.SetWindowSubclass(_mainHwnd, _subclassProc, SubclassId, IntPtr.Zero);

        ConfigureWindowChromeAndGeometry();
        InitializeTimers();
        InitializeMotionSystem();
        ConfigureCursors();

        // Restore persisted preferences
        _volume = _store.Window.Volume;
        _mute = _store.Window.Mute;
        _repeatMode = _store.GetRepeatMode();
        _rightPanelCustomW = _store.Window.RightPanelWidth;
        _alwaysOnTop = _store.Settings.AlwaysOnTop;
        SidebarPanel.Width = _rightPanelCustomW;

        UpdateFrostBarUi();

        _backdrop.Attach(this, _store.Settings.FrostStrength);
        ApplyAlwaysOnTop(_alwaysOnTop, showOsd: false);
        ApplyLocalization();
        UpdateVolumeUi();
        UpdateRepeatShuffleUi();
        UpdateAdjustUi();
        UpdateSettingsChoiceVisuals();
        UpdateTitleBarVisibility(immediate: true);

        AppWindow.Changed += AppWindow_Changed;
        AppWindow.Closing += (_, _) => PerformFastShutdown();
        Activated += MainWindow_Activated;
        Closed += MainWindow_Closed;

        WireMpvEvents();
        InitializeMpvEngine();
    }

    private string T(string key, params (string k, object v)[] vars) =>
        I18n.T(_store.Settings.UiLanguage, key, vars);

    private void ConfigureWindowChromeAndGeometry()
    {
        string iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "icon.ico");
        if (File.Exists(iconPath))
        {
            try { AppWindow.SetIcon(iconPath); } catch { }
        }

        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            _overlappedPresenter = p;
            p.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
            p.IsResizable = true;
            p.IsMinimizable = true;
            p.IsMaximizable = true;
        }

        // Match DWM shadow intensity to Windows' actual Light/Dark desktop theme while keeping a
        // crisp neutral 1px border (and disable Win11's 200ms DWM maximize/restore morph animation
        // so MainWindow's titlebar/border stay in 0ms lockstep with VideoHostWindow).
        Win32Native.DisableTransitions(_mainHwnd);
        SyncWindowFrameTheme(refreshSystemTheme: true);

        int w = Math.Max(WinMinW, _store.Window.Width);
        int h = Math.Max(WinMinH, _store.Window.Height);
        if (_store.Window.X.HasValue && _store.Window.Y.HasValue)
        {
            AppWindow.MoveAndResize(new RectInt32(_store.Window.X.Value, _store.Window.Y.Value, w, h));
        }
        else
        {
            Win32Native.GetMonitorRects(_mainHwnd, out _, out var work);
            int cx = work.Left + Math.Max(0, (work.Right - work.Left - w) / 2);
            int cy = work.Top + Math.Max(0, (work.Bottom - work.Top - h) / 2);
            AppWindow.MoveAndResize(new RectInt32(cx, cy, w, h));
        }

        _lastNormalBounds = new RectInt32(AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
    }

    private IntPtr MainWindowSubclassProc(
        IntPtr hWnd, uint uMsg, IntPtr wParam, IntPtr lParam, nuint uIdSubclass, IntPtr dwRefData)
    {
        if (uMsg == Win32Native.WM_ERASEBKGND)
        {
            // Required for DwmExtendFrameIntoClientArea(-1): black GDI fill (0x00000000) sets
            // alpha=0 transparent glass on newly exposed resize regions so VideoHostWindow shows through.
            if (Win32Native.GetClientRect(hWnd, out var rc))
            {
                Win32Native.FillRect(wParam, ref rc, Win32Native.GetStockObject(4));
            }
            return (IntPtr)1;
        }

        if (uMsg == Win32Native.WM_GETMINMAXINFO)
        {
            IntPtr baseRes = Win32Native.DefSubclassProc(hWnd, uMsg, wParam, lParam);
            uint dpi = Win32Native.GetDpiForWindow(hWnd);
            double scale = dpi > 0 ? dpi / 96.0 : 1.0;
            var mmi = Marshal.PtrToStructure<Win32Native.MINMAXINFO>(lParam);
            mmi.ptMinTrackSize.X = Math.Max(mmi.ptMinTrackSize.X, (int)Math.Round(WinMinW * scale));
            mmi.ptMinTrackSize.Y = Math.Max(mmi.ptMinTrackSize.Y, (int)Math.Round(WinMinH * scale));
            Marshal.StructureToPtr(mmi, lParam, false);
            return baseRes;
        }

        if (uMsg == Win32Native.WM_ENTERSIZEMOVE)
        {
            if (Win32Native.GetWindowRect(hWnd, out var wr))
            {
                _sizingOrigRect = wr;
                _sizingOrigCenterX = (wr.Left + wr.Right) * 0.5;
                _sizingOrigCenterY = (wr.Top + wr.Bottom) * 0.5;
                _sizingOrigClientAr = Win32Native.GetClientRect(hWnd, out var cr) &&
                                     cr.Right > cr.Left && cr.Bottom > cr.Top
                    ? (double)(cr.Right - cr.Left) / (cr.Bottom - cr.Top)
                    : 0;
                _sizingHasOrigin = true;
            }
        }

        if (uMsg == Win32Native.WM_EXITSIZEMOVE)
        {
            _sizingHasOrigin = false;
            bool restoreSidebar = _hideSidebarForResize;
            bool restoreTitle = _hideTitleForResize;
            _hideSidebarForResize = false;
            _hideTitleForResize = false;
            _videoHost.SetLiveResizing(false);
            _videoHost.SyncToOverlay(hWnd, _isFullscreen, forceZOrder: false);
            DispatcherQueue.TryEnqueue(() =>
            {
                UpdateAdaptiveSidebarWidth();
                UpdateAdaptiveOscLayout();
                UpdateAdaptiveHomeCentering();
                ClampSettingsCardIntoView();
                UpdateNativeTitleBarDragRegion();
                if (restoreSidebar && _rightOpen)
                {
                    SidebarPanel.Visibility = Visibility.Visible;
                    _animSidebar.SetImmediate(0.0);
                    SidebarPanel.Opacity = 0;
                    SidebarTranslate.X = 18.0;
                    _animSidebar.AnimateTo(1.0, 140, easeOut: true);
                    EnsureMotionLoop();
                }
                if (restoreTitle && (ShouldHoldTitleBar() || IsCursorInTopBand()))
                {
                    SetTitleBarVisible(true, immediate: false);
                }
                SyncBackdropMasks(force: true);
            });
        }

        if (uMsg == Win32Native.WM_SIZING)
        {
            if (!_hideSidebarForResize)
            {
                _hideSidebarForResize = true;
                if (_hasMedia)
                {
                    _videoHost.SetLiveResizing(true);
                    if (_titleVisible)
                    {
                        _hideTitleForResize = true;
                        SetTitleBarVisible(false, immediate: true);
                    }
                }
                if (_rightOpen)
                {
                    CloseSortPopover();
                    SidebarPanel.Visibility = Visibility.Collapsed;
                    _lastSidebar = (false, 0d, 0d, 0d, 0d, 0f);
                    _backdrop.SetSidebarRect(false, 0, 0, 0, 0, 0f);
                    UpdateAdaptiveHomeCentering();
                }
                if (_oscShown)
                {
                    HideOsc(immediate: true);
                }
            }

            if (_hasMedia && !_isFullscreen && !_isMaximized &&
                Win32Native.GetKeyState(Win32Native.VK_SHIFT) >= 0)
            {
                double ar = GetCurrentVideoAspectRatio();
                // If the window started this drag at a non-video aspect ratio (e.g. video opened while
                // sidebar was open and FitWindowToVideo was frozen, or after a Shift free-resize),
                // lock to the starting client ratio so dragging never jumps on the first pixel.
                if (_sizingHasOrigin && _sizingOrigClientAr > 0 && ar > 0 &&
                    Math.Abs(_sizingOrigClientAr - ar) / ar > 0.025)
                {
                    ar = _sizingOrigClientAr;
                }
                if (ar > 0)
                {
                    ApplyAspectLockedSizing(hWnd, (int)wParam.ToInt64(), lParam, ar);
                    return (IntPtr)1;
                }
            }
        }

        if (uMsg == Win32Native.WM_NCRBUTTONDOWN && wParam.ToInt64() == Win32Native.HTCAPTION)
        {
            return IntPtr.Zero;
        }

        if (uMsg == Win32Native.WM_NCRBUTTONUP && wParam.ToInt64() == Win32Native.HTCAPTION)
        {
            var pt = ScreenLParamToClientDip(hWnd, lParam);
            DispatcherQueue.TryEnqueue(() => OpenContextMenu(pt.X, pt.Y));
            return IntPtr.Zero;
        }

        if (uMsg == Win32Native.WM_NCLBUTTONDBLCLK && wParam.ToInt64() == Win32Native.HTCAPTION)
        {
            var pt = ScreenLParamToClientDip(hWnd, lParam);
            if (_hasMedia && pt.Y > 38)
            {
                DispatcherQueue.TryEnqueue(ToggleFullscreen);
                return IntPtr.Zero;
            }
        }

        if (uMsg == Win32Native.WM_MOUSEWHEEL && _hasMedia && !_rightOpen && !_settingsOpen && !_menuOpen)
        {
            short delta = unchecked((short)((wParam.ToInt64() >> 16) & 0xFFFF));
            if (delta != 0)
            {
                DispatcherQueue.TryEnqueue(() => VolumeBy(delta > 0 ? 5 : -5));
                return IntPtr.Zero;
            }
        }

        if (uMsg == Win32Native.WM_NCMOUSEMOVE && _hasMedia)
        {
            EnsureNcMouseLeaveTracking(hWnd);
            BumpFullscreenCursor();
            var pt = ScreenLParamToClientDip(hWnd, lParam);
            HandleCanvasHoverDip(pt.X, pt.Y);
        }

        if (uMsg == Win32Native.WM_NCMOUSELEAVE)
        {
            HandleNcMouseLeave();
        }

        if (uMsg == Win32Native.WM_WINDOWPOSCHANGED)
        {
            // MainWindow's new client rect and Z-order are already committed in win32k before DefSubclassProc;
            // syncing VideoHostWindow synchronously here (including whenever Z-order changes or the window
            // first becomes visible) keeps VideoHostWindow strictly 1 slot behind MainWindow on every VSync
            // so no background window (like Explorer) can ever slip in between.
            bool zOrShow = false;
            if (lParam != IntPtr.Zero)
            {
                var wp = Marshal.PtrToStructure<Win32Native.WINDOWPOS>(lParam);
                zOrShow = (wp.flags & Win32Native.SWP_NOZORDER) == 0 ||
                          (wp.flags & Win32Native.SWP_SHOWWINDOW) != 0;
            }
            _videoHost.SyncToOverlay(hWnd, _isFullscreen, forceZOrder: zOrShow);
        }

        IntPtr res = Win32Native.DefSubclassProc(hWnd, uMsg, wParam, lParam);
        switch (uMsg)
        {
            case Win32Native.WM_SIZE:
                if (wParam.ToInt64() is 0 or 2) // SIZE_RESTORED or SIZE_MAXIMIZED
                {
                    _videoHost.SyncToOverlay(hWnd, _isFullscreen, forceZOrder: true);
                }
                break;
            case Win32Native.WM_DWMCOMPOSITIONCHANGED:
                _backdrop.ReapplyDwmTransparency();
                SyncWindowFrameTheme(refreshSystemTheme: true);
                break;
            case Win32Native.WM_SETTINGCHANGE:
            case Win32Native.WM_THEMECHANGED:
                SyncWindowFrameTheme(refreshSystemTheme: true);
                break;
            case Win32Native.WM_NCACTIVATE:
                SyncWindowFrameTheme(refreshSystemTheme: false);
                break;
            case Win32Native.WM_DISPLAYCHANGE:
                _videoHost.RefreshVirtualScreenBounds(hWnd, _isFullscreen);
                break;
            case Win32Native.WM_DPICHANGED:
                _backdrop.ReapplyDwmTransparency();
                SyncWindowFrameTheme(refreshSystemTheme: false);
                _videoHost.SyncToOverlay(hWnd, _isFullscreen, forceZOrder: true);
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (_shutdownStarted) return;
                    UpdateAdaptiveSidebarWidth();
                    UpdateAdaptiveOscLayout();
                    UpdateAdaptiveHomeCentering();
                    ClampSettingsCardIntoView();
                    UpdateNativeTitleBarDragRegion();
                    _videoHost.SyncToOverlay(_mainHwnd, _isFullscreen, forceZOrder: true);
                    SyncBackdropMasks(force: true);
                });
                break;
            case Win32Native.WM_ACTIVATE:
                if ((wParam.ToInt64() & 0xFFFF) != 0) _everActivated = true;
                _backdrop.ReapplyDwmTransparency();
                SyncWindowFrameTheme(refreshSystemTheme: false);
                _videoHost.SyncToOverlay(hWnd, _isFullscreen, forceZOrder: true);
                break;
            case Win32Native.WM_DESTROY:
                Win32Native.RemoveWindowSubclass(hWnd, _subclassProc, SubclassId);
                break;
        }
        return res;
    }

    private void SyncWindowFrameTheme() => SyncWindowFrameTheme(refreshSystemTheme: false);

    private void SyncWindowFrameTheme(bool refreshSystemTheme)
    {
        if (refreshSystemTheme) _systemDarkMode = Win32Native.IsSystemDarkMode();
        Win32Native.SetDarkMode(_mainHwnd, _isFullscreen || _systemDarkMode);
        // Override Windows accent-colored titlebar (e.g. purple) to dark obsidian so DWM can never
        // flash a system accent caption strip during presenter or activation transitions.
        Win32Native.SetCaptionColor(_mainHwnd, 0x00121212);
        bool borderless = _isFullscreen || Win32Native.IsZoomed(_mainHwnd);
        Win32Native.SetCornerPreference(_mainHwnd, borderless ? Win32Native.DWMWCP_DONOTROUND : Win32Native.DWMWCP_ROUND);
        if (borderless) Win32Native.SetNoBorder(_mainHwnd);
        else Win32Native.SetBorderColor(_mainHwnd, 0x004A4646);
    }

    private void ApplyAspectLockedSizing(IntPtr hWnd, int edge, IntPtr lParam, double ar)
    {
        var rect = Marshal.PtrToStructure<Win32Native.RECT>(lParam);
        GetWindowFrameDelta(hWnd, out int ncW, out int ncH);

        uint dpi = Win32Native.GetDpiForWindow(hWnd);
        double scale = dpi > 0 ? dpi / 96.0 : 1.0;
        int minClientW = Math.Max(1, (int)Math.Round(WinMinW * scale) - ncW);
        int minClientH = Math.Max(1, (int)Math.Round(WinMinH * scale) - ncH);

        int effMinW = Math.Max(minClientW, (int)Math.Ceiling(minClientH * ar));
        int effMinH = Math.Max(minClientH, (int)Math.Ceiling(minClientW / ar));

        Win32Native.GetMonitorRects(hWnd, out var mon, out _);
        int maxClientW = Math.Max(effMinW, (mon.Right - mon.Left) - ncW);
        int maxClientH = Math.Max(effMinH, (mon.Bottom - mon.Top) - ncH);
        int effMaxW = Math.Max(effMinW, Math.Min(maxClientW, (int)Math.Floor(maxClientH * ar)));
        int effMaxH = Math.Max(effMinH, Math.Min(maxClientH, (int)Math.Floor(maxClientW / ar)));

        // Compute dragged dimensions strictly against the locked WM_ENTERSIZEMOVE opposite edge
        // so the anchored side can never drift by even 1px during rapid drags.
        int refRight = (_sizingHasOrigin && edge is Win32Native.WMSZ_LEFT or Win32Native.WMSZ_TOPLEFT or Win32Native.WMSZ_BOTTOMLEFT)
            ? _sizingOrigRect.Right : rect.Right;
        int refLeft = (_sizingHasOrigin && edge is Win32Native.WMSZ_RIGHT or Win32Native.WMSZ_TOPRIGHT or Win32Native.WMSZ_BOTTOMRIGHT)
            ? _sizingOrigRect.Left : rect.Left;
        int refBottom = (_sizingHasOrigin && edge is Win32Native.WMSZ_TOP or Win32Native.WMSZ_TOPLEFT or Win32Native.WMSZ_TOPRIGHT)
            ? _sizingOrigRect.Bottom : rect.Bottom;
        int refTop = (_sizingHasOrigin && edge is Win32Native.WMSZ_BOTTOM or Win32Native.WMSZ_BOTTOMLEFT or Win32Native.WMSZ_BOTTOMRIGHT)
            ? _sizingOrigRect.Top : rect.Top;

        int cw = Math.Max(1, (refRight - refLeft) - ncW);
        int ch = Math.Max(1, (refBottom - refTop) - ncH);

        int finalCw, finalCh;
        switch (edge)
        {
            case Win32Native.WMSZ_LEFT:
            case Win32Native.WMSZ_RIGHT:
                finalCw = Math.Clamp(cw, effMinW, effMaxW);
                finalCh = Math.Clamp((int)Math.Round(finalCw / ar), effMinH, effMaxH);
                break;

            case Win32Native.WMSZ_TOP:
            case Win32Native.WMSZ_BOTTOM:
                finalCh = Math.Clamp(ch, effMinH, effMaxH);
                finalCw = Math.Clamp((int)Math.Round(finalCh * ar), effMinW, effMaxW);
                break;

            default:
                // Corner drag: smooth orthogonal projection onto the aspect ray (ar, 1) so moving slightly
                // off-diagonal never triggers a discontinuous axis-flip size jump.
                double projH = (cw * ar + ch) / (ar * ar + 1.0);
                finalCh = Math.Clamp((int)Math.Round(projH), effMinH, effMaxH);
                finalCw = Math.Clamp((int)Math.Round(finalCh * ar), effMinW, effMaxW);
                break;
        }

        int finalW = finalCw + ncW;
        int finalH = finalCh + ncH;

        // Flat edges expand/contract symmetrically around the locked initial center; corners pin the opposite corner
        if (edge is Win32Native.WMSZ_LEFT or Win32Native.WMSZ_RIGHT)
        {
            if (edge == Win32Native.WMSZ_LEFT)
            {
                if (_sizingHasOrigin) rect.Right = _sizingOrigRect.Right;
                rect.Left = rect.Right - finalW;
            }
            else
            {
                if (_sizingHasOrigin) rect.Left = _sizingOrigRect.Left;
                rect.Right = rect.Left + finalW;
            }

            double cy = _sizingHasOrigin ? _sizingOrigCenterY : (rect.Top + rect.Bottom) * 0.5;
            int top = (int)Math.Round(cy - finalH * 0.5);
            if (top < mon.Top) top = mon.Top;
            if (top + finalH > mon.Bottom) top = Math.Max(mon.Top, mon.Bottom - finalH);
            rect.Top = top;
            rect.Bottom = top + finalH;
        }
        else if (edge is Win32Native.WMSZ_TOP or Win32Native.WMSZ_BOTTOM)
        {
            if (edge == Win32Native.WMSZ_TOP)
            {
                if (_sizingHasOrigin) rect.Bottom = _sizingOrigRect.Bottom;
                rect.Top = rect.Bottom - finalH;
            }
            else
            {
                if (_sizingHasOrigin) rect.Top = _sizingOrigRect.Top;
                rect.Bottom = rect.Top + finalH;
            }

            double cx = _sizingHasOrigin ? _sizingOrigCenterX : (rect.Left + rect.Right) * 0.5;
            int left = (int)Math.Round(cx - finalW * 0.5);
            if (left < mon.Left) left = mon.Left;
            if (left + finalW > mon.Right) left = Math.Max(mon.Left, mon.Right - finalW);
            rect.Left = left;
            rect.Right = left + finalW;
        }
        else
        {
            bool anchorRight = edge is Win32Native.WMSZ_TOPLEFT or Win32Native.WMSZ_BOTTOMLEFT;
            bool anchorBottom = edge is Win32Native.WMSZ_TOPLEFT or Win32Native.WMSZ_TOPRIGHT;

            if (anchorRight)
            {
                if (_sizingHasOrigin) rect.Right = _sizingOrigRect.Right;
                rect.Left = rect.Right - finalW;
            }
            else
            {
                if (_sizingHasOrigin) rect.Left = _sizingOrigRect.Left;
                rect.Right = rect.Left + finalW;
            }

            if (anchorBottom)
            {
                if (_sizingHasOrigin) rect.Bottom = _sizingOrigRect.Bottom;
                rect.Top = rect.Bottom - finalH;
            }
            else
            {
                if (_sizingHasOrigin) rect.Top = _sizingOrigRect.Top;
                rect.Bottom = rect.Top + finalH;
            }
        }

        Marshal.StructureToPtr(rect, lParam, false);
    }

    private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPositionChange || args.DidSizeChange)
        {
            bool zoomed = Win32Native.IsZoomed(_mainHwnd);
            if (_isMaximized != zoomed && !_isFullscreen)
            {
                _isMaximized = zoomed;
                SyncWindowFrameTheme();
                UpdateCaptionIcons();
                _videoHost.SyncToOverlay(_mainHwnd, _isFullscreen);
            }
            if (!_isFullscreen && !_isMaximized && !Win32Native.IsIconic(_mainHwnd))
            {
                var pos = sender.Position;
                var sz = sender.Size;
                if (sz.Width >= WinMinW && sz.Height >= WinMinH)
                {
                    _lastNormalBounds = new RectInt32(pos.X, pos.Y, sz.Width, sz.Height);
                }
            }
        }
    }

    private void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        _backdrop.ReapplyDwmTransparency();
        SyncWindowFrameTheme();
        DispatcherQueue.TryEnqueue(SyncWindowFrameTheme);
        _videoHost.SyncToOverlay(_mainHwnd, _isFullscreen, forceZOrder: true);
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            SetCursorHidden(false);
            ReleaseHoldArrow(triggerShortPress: false);
            StopBoost();
            if (_menuOpen) CloseContextMenu();
        }
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        PerformFastShutdown();
    }

    private void PerformFastShutdown()
    {
        if (_shutdownStarted) return;
        _shutdownStarted = true;

        // 1. Release single-instance mutex & named pipe FIRST (< 0.1ms) so rapid close + reopen
        //    by double-clicking another video never races this shutting-down instance.
        try { BeforeProcessExit?.Invoke(); } catch { }

        // 2. Instant (< 1ms) visual hide before any teardown so the window never freezes or spins on close
        try { _updateCts?.Cancel(); } catch { }
        _thumbSyncTimer.Stop();
        Win32Native.ShowWindow(_mainHwnd, Win32Native.SW_HIDE);
        _videoHost.Hide();
        _thumbs.Hide();

        // 3. Restore cursor / display sleep & persist preferences
        SetCursorHidden(false);
        UpdateSleepPrevention(forceDisable: true);
        _boostActive = false;
        _boostRunId++;

        if (_lastNormalBounds is { } b)
        {
            _store.Window.X = b.X;
            _store.Window.Y = b.Y;
            _store.Window.Width = b.Width;
            _store.Window.Height = b.Height;
        }
        _store.Window.Volume = _volume;
        _store.Window.Mute = _mute;
        _store.Window.RightPanelWidth = (int)Math.Round(_rightPanelCustomW);
        _store.Save();

        // Hard-exit watchdog: settings & single-instance mutex are already finalized above.
        // Guarantees the process can never linger as a hidden zombie if DWM / DXGI / OLE teardown
        // deadlocks on rapid open-close cycles.
        new Thread(() =>
        {
            Thread.Sleep(450);
            Win32Native.TerminateProcess(Win32Native.GetCurrentProcess(), 0);
        }) { IsBackground = true }.Start();

        try { Win32Native.RemoveWindowSubclass(_mainHwnd, _subclassProc, SubclassId); } catch { }
        try { _nativeDropTarget.Dispose(); } catch { }
        try { _backdrop.Dispose(); } catch { }

        // 4. Detach DirectComposition swapchain reference, give libmpv up to 300ms to release audio/GPU
        //    handles cleanly, then terminate directly so ExitProcess DLL_PROCESS_DETACH never deadlocks.
        try { _videoHost.ClearSwapChain(); } catch { }
        var cleanup = Task.Run(() =>
        {
            try { _thumbs.Dispose(); } catch { }
            try { _mpv.Dispose(); } catch { }
        });
        cleanup.Wait(300);
        Win32Native.TerminateProcess(Win32Native.GetCurrentProcess(), 0);
    }

    public void EnsureForegroundOnLaunch()
    {
        if (_shutdownStarted || _mainHwnd == IntPtr.Zero) return;

        if (Win32Native.IsIconic(_mainHwnd))
        {
            Win32Native.ShowWindow(_mainHwnd, Win32Native.SW_RESTORE);
        }

        Win32Native.BringWindowToTop(_mainHwnd);
        Win32Native.SetForegroundWindow(_mainHwnd);

        IntPtr fg = Win32Native.GetForegroundWindow();
        if (fg != _mainHwnd && fg != IntPtr.Zero)
        {
            uint fgTid = Win32Native.GetWindowThreadProcessId(fg, out _);
            uint curTid = Win32Native.GetCurrentThreadId();
            bool attached = fgTid != 0 && fgTid != curTid && Win32Native.AttachThreadInput(fgTid, curTid, true);
            try
            {
                Win32Native.BringWindowToTop(_mainHwnd);
                Win32Native.SetForegroundWindow(_mainHwnd);
            }
            finally
            {
                if (attached) Win32Native.AttachThreadInput(fgTid, curTid, false);
            }
        }

        if (Win32Native.GetForegroundWindow() != _mainHwnd)
        {
            const uint zFlags = Win32Native.SWP_NOMOVE | Win32Native.SWP_NOSIZE | Win32Native.SWP_SHOWWINDOW;
            Win32Native.SetWindowPos(_mainHwnd, Win32Native.HWND_TOPMOST, 0, 0, 0, 0, zFlags);
            if (!_alwaysOnTop)
            {
                Win32Native.SetWindowPos(_mainHwnd, Win32Native.HWND_NOTOPMOST, 0, 0, 0, 0, zFlags);
            }
            Win32Native.SetForegroundWindow(_mainHwnd);
        }

        if (Win32Native.GetForegroundWindow() == _mainHwnd) _everActivated = true;
        _backdrop.ForceRefreshBackdrop();
        SyncWindowFrameTheme();
        _videoHost.SyncToOverlay(_mainHwnd, _isFullscreen, forceZOrder: true);
    }

    public void HandleExternalFiles(string[] files)
    {
        if (Win32Native.IsIconic(_mainHwnd))
        {
            if (AppWindow.Presenter is OverlappedPresenter p) p.Restore();
        }
        Activate();
        EnsureForegroundOnLaunch();
        if (files.Length > 0) OpenPaths(files, append: false);
    }

    private static void SetCursor(UIElement el, InputSystemCursorShape shape)
    {
        ProtectedCursorProp?.SetValue(el, InputSystemCursor.Create(shape));
    }

    private void ConfigureCursors()
    {
        SetCursor(SidebarResizeGrip, InputSystemCursorShape.SizeWestEast);
        SetCursor(GripN, InputSystemCursorShape.SizeNorthSouth);
        SetCursor(GripS, InputSystemCursorShape.SizeNorthSouth);
        SetCursor(GripW, InputSystemCursorShape.SizeWestEast);
        SetCursor(GripE, InputSystemCursorShape.SizeWestEast);
        SetCursor(GripNW, InputSystemCursorShape.SizeNorthwestSoutheast);
        SetCursor(GripSE, InputSystemCursorShape.SizeNorthwestSoutheast);
        SetCursor(GripNE, InputSystemCursorShape.SizeNortheastSouthwest);
        SetCursor(GripSW, InputSystemCursorShape.SizeNortheastSouthwest);
    }

    // =========================================================================
    // Localization & Dynamic UI Rendering
    // =========================================================================

    private void ApplyLocalization()
    {
        HomeOpenText.Text = T("empty.openFile");
        HomeLastDirPrefixText.Text = T("empty.lastDirPrefix");
        EmptyHintText.Text = T("empty.hint");
        UpdateHomeLastDirUi();
        ToolTipService.SetToolTip(WinMinBtn, T("win.minimize"));
        ToolTipService.SetToolTip(WinCloseBtn, T("win.close"));
        UpdateCaptionIcons();

        ToolTipService.SetToolTip(PrevBtn, T("osc.prev"));
        ToolTipService.SetToolTip(NextBtn, T("osc.next"));
        ToolTipService.SetToolTip(OscSettingsBtn, T("osc.settings"));
        ToolTipService.SetToolTip(HomeSettingsBtn, T("osc.settings"));
        ToolTipService.SetToolTip(OscPanelBtn, T("osc.panel"));
        ToolTipService.SetToolTip(CurTimeText, T("osc.timeFormat"));
        ToolTipService.SetToolTip(DurTimeText, T("osc.timeFormat"));
        ToolTipService.SetToolTip(OscSpeedBadge, T("osc.resetSpeed"));
        ToolTipService.SetToolTip(PlayPauseBtn, T(_isPaused ? "osc.play" : "osc.pause"));
        ToolTipService.SetToolTip(MuteBtn, T(_mute ? "osc.unmute" : "osc.mute"));

        TabPlaylistText.Text = T("panel.playlist");
        TabTracksText.Text = T("panel.tracks");
        ToolTipService.SetToolTip(CollapseSidebarBtn, T("panel.collapse"));
        PlaylistEmptyText.Text = T("pl.empty");
        PlaylistDropHintText.Text = T("pl.dropHint");
        ToolTipService.SetToolTip(ShuffleBtn, T("pl.shuffle"));
        ToolTipService.SetToolTip(SortBtn, T("pl.sortTooltip"));
        SortNameLabel.Text = T("pl.sortName");
        SortTimeLabel.Text = T("pl.sortTime");
        SortDurLabel.Text = T("pl.sortDuration");
        ToolTipService.SetToolTip(NowPlayingJumpBar, T("pl.backToPlaying"));
        ToolTipService.SetToolTip(AddFilesBtn, T("pl.addTooltip"));
        ToolTipService.SetToolTip(ClearPlaylistBtn, T("pl.clearTooltip"));
        UpdateSortPopoverUi();
        UpdateRepeatShuffleUi();

        SecAudioLabel.Text = T("panel.audio");
        SecSubLabel.Text = T("panel.subtitles");
        LoadSubText.Text = T("panel.loadSub");
        AdjustLabel.Text = T("panel.adjust");
        AdjustResetBtn.Content = T("panel.reset");
        AdjAudioDelayLabel.Text = T("panel.audio") + T("panel.delay");
        AdjSubDelayLabel.Text = T("panel.subtitles") + T("panel.delay");
        AdjSubPosLabel.Text = T("panel.position");
        AdjSubScaleLabel.Text = T("panel.size");
        AdjSubBrightLabel.Text = T("panel.brightness");

        SetTabGeneralText.Text = T("set.title");
        SetTabShortcutsText.Text = T("set.shortcuts");
        SetTabAboutText.Text = T("set.about");
        ToolTipService.SetToolTip(CloseSettingsBtn, T("win.close"));
        SetSecGeneralText.Text = T("set.secGeneral");
        SetFrostLabel.Text = T("set.frost");
        SetLangLabel.Text = T("set.uiLang");
        LangSysBtn.Content = T("set.langSystem");
        LangZhBtn.Content = T("set.langZh");
        SetShotDirLabel.Text = T("set.screenshotDir");
        ToolTipService.SetToolTip(OpenShotDirBtn, T("set.openDir"));
        SetSecPlayDecodeText.Text = T("set.secPlayDecode");
        SetBoostSpeedLabel.Text = T("set.longPressSpeed");
        SetHwdecLabel.Text = T("set.hwdec");
        HwdecAutoBtn.Content = T("set.hwdecAuto");
        HwdecCopyBtn.Content = T("set.hwdecCopy");
        HwdecNoBtn.Content = T("set.hwdecNo");

        UpdateScreenshotDirUi();
        UpdateAboutButtonUi();
        BuildShortcutsMatrix();
        if (_rightOpen && _rightTab == RightPanelTab.Playlist) RebuildPlaylistUi();
        RebuildTracksUi();
        if (_menuOpen) RebuildContextMenu();
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_rightOpen) AnimateSidebarTabPill(immediate: true);
            if (_settingsOpen) AnimateSettingsTabPill(immediate: true);
        });
    }

    private void UpdateCaptionIcons()
    {
        bool showRestore = _isFullscreen || _isMaximized;
        IconMaxSquare.Visibility = showRestore ? Visibility.Collapsed : Visibility.Visible;
        IconRestoreSquares.Visibility = showRestore ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(WinMaxBtn, _isFullscreen ? T("win.exitFullscreen") : _isMaximized ? T("win.restore") : T("win.maximize"));
    }

    private void UpdateSettingsChoiceVisuals()
    {
        ApplyChoiceStyle(LangSysBtn, _store.Settings.UiLanguage == "system");
        ApplyChoiceStyle(LangZhBtn, _store.Settings.UiLanguage == "zh-CN");
        ApplyChoiceStyle(LangEnBtn, _store.Settings.UiLanguage == "en");

        ApplyChoiceStyle(Boost15Btn, Math.Abs(_store.Settings.LongPressSpeed - 1.5) < 0.05);
        ApplyChoiceStyle(Boost20Btn, Math.Abs(_store.Settings.LongPressSpeed - 2.0) < 0.05);
        ApplyChoiceStyle(Boost25Btn, Math.Abs(_store.Settings.LongPressSpeed - 2.5) < 0.05);
        ApplyChoiceStyle(Boost30Btn, Math.Abs(_store.Settings.LongPressSpeed - 3.0) < 0.05);

        ApplyChoiceStyle(HwdecAutoBtn, _store.Settings.Hwdec == "auto");
        ApplyChoiceStyle(HwdecCopyBtn, _store.Settings.Hwdec == "auto-copy");
        ApplyChoiceStyle(HwdecNoBtn, _store.Settings.Hwdec == "no");
    }

    private static void ApplyChoiceStyle(Button btn, bool active)
    {
        btn.Background = active ? BrushChoiceActiveBg : BrushTransparent;
        btn.Foreground = active ? BrushChoiceActiveFg : BrushChoiceIdleFg;
    }

    private void UpdateScreenshotDirUi()
    {
        string full = _store.ResolveScreenshotDir();
        string[] parts = full.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries);
        ShotDirShortText.Text = parts.Length <= 2 ? string.Join(" / ", parts) : $"{parts[^2]} / {parts[^1]}";
        ToolTipService.SetToolTip(ChooseShotDirBtn, $"{full} ({T("set.changeDir")})");
    }

    private void UpdateAboutButtonUi()
    {
        UpdateFallbackLinkBtn.Content = T("about.openGithub");
        UpdateCancelBtn.Content = T("about.cancel");
        UpdateGitHubBtn.Content = T("about.openGithub");

        if (_downloadingUpdate)
        {
            AboutVersionText.Text = $"v{UpdateChecker.AppVersion} → v{_updateInfo?.LatestVersion}";
            UpdateBtnRow.Visibility = Visibility.Collapsed;
            UpdateHintText.Visibility = Visibility.Collapsed;
            UpdateProgressHost.Visibility = Visibility.Visible;
            UpdateCancelBtn.Visibility = Visibility.Visible;
            UpdateFallbackLinkBtn.Visibility = Visibility.Visible;
            return;
        }

        if (_installingUpdate)
        {
            AboutVersionText.Text = $"v{_updateInfo?.LatestVersion}";
            UpdateBtnRow.Visibility = Visibility.Collapsed;
            UpdateHintText.Visibility = Visibility.Visible;
            UpdateHintText.Foreground = BrushWhite;
            UpdateHintText.Text = T("about.installing");
            UpdateProgressHost.Visibility = Visibility.Visible;
            UpdateSpeedText.Text = "";
            UpdatePctText.Text = "100%";
            UpdateFill.Width = UpdateTrack.ActualWidth > 1 ? UpdateTrack.ActualWidth : 264;
            UpdateCancelBtn.Visibility = Visibility.Collapsed;
            UpdateFallbackLinkBtn.Visibility = Visibility.Collapsed;
            return;
        }

        UpdateProgressHost.Visibility = Visibility.Collapsed;
        UpdateBtnRow.Visibility = Visibility.Visible;

        if (_checkingUpdate)
        {
            AboutVersionText.Text = $"v{UpdateChecker.AppVersion}";
            CheckUpdateBtn.Content = T("about.checking");
            CheckUpdateBtn.IsEnabled = false;
            CheckUpdateBtn.Background = BrushSecondaryCtaBg;
            CheckUpdateBtn.Foreground = BrushWhite;
            UpdateGitHubBtn.Visibility = Visibility.Collapsed;
            UpdateHintText.Visibility = Visibility.Collapsed;
            return;
        }

        CheckUpdateBtn.IsEnabled = true;

        if (_updateInfo?.Status == "available" && !string.IsNullOrEmpty(_updateInfo.LatestVersion))
        {
            AboutVersionText.Text = $"v{UpdateChecker.AppVersion} → v{_updateInfo.LatestVersion}";
            bool hasDirectSetup = !string.IsNullOrEmpty(_updateInfo.SetupDownloadUrl);

            if (!string.IsNullOrEmpty(_updateErrorText))
            {
                CheckUpdateBtn.Content = T("about.retry");
                CheckUpdateBtn.Background = BrushPrimaryCtaBg;
                CheckUpdateBtn.Foreground = BrushPrimaryCtaFg;
                UpdateGitHubBtn.Visibility = Visibility.Visible;
                UpdateHintText.Text = _updateErrorText;
                UpdateHintText.Foreground = BrushErrorText;
                UpdateHintText.Visibility = Visibility.Visible;
            }
            else
            {
                CheckUpdateBtn.Content = hasDirectSetup
                    ? T("about.newVersion", ("v", _updateInfo.LatestVersion!))
                    : T("about.newVersionWeb", ("v", _updateInfo.LatestVersion!));
                CheckUpdateBtn.Background = BrushPrimaryCtaBg;
                CheckUpdateBtn.Foreground = BrushPrimaryCtaFg;
                UpdateGitHubBtn.Visibility = Visibility.Collapsed;
                if (hasDirectSetup && _updateInfo.SetupFileSize > 0)
                {
                    int mb = (int)Math.Max(1, Math.Round(_updateInfo.SetupFileSize / (1024.0 * 1024.0)));
                    UpdateHintText.Text = T("about.updateHint", ("mb", mb));
                    UpdateHintText.Foreground = BrushTextDim;
                    UpdateHintText.Visibility = Visibility.Visible;
                }
                else
                {
                    UpdateHintText.Visibility = Visibility.Collapsed;
                }
            }
            return;
        }

        AboutVersionText.Text = $"v{UpdateChecker.AppVersion}";
        CheckUpdateBtn.Background = BrushSecondaryCtaBg;
        CheckUpdateBtn.Foreground = BrushWhite;
        UpdateGitHubBtn.Visibility = Visibility.Collapsed;
        UpdateHintText.Visibility = Visibility.Collapsed;
        CheckUpdateBtn.Content = _updateInfo?.Status switch
        {
            "latest" => T("about.upToDate"),
            "error" => T("about.checkFailed"),
            _ => T("about.checkUpdate")
        };
    }

    private void BuildShortcutsMatrix()
    {
        PopulateShortcutGroup(ScGroupPlay, "sc.secPlay", new (string desc, string? prefix, string[] keys)[]
        {
            ("sc.playPause", null, ["Space"]),
            ("sc.seekShort", null, ["←", "→"]),
            ("sc.seekHold", "sc.holdPrefix", ["←", "→"]),
            ("sc.frameAny", null, [",", "."]),
            ("sc.prevNext", null, ["PgUp", "PgDn"])
        });
        PopulateShortcutGroup(ScGroupAudio, "sc.secAudio", new (string desc, string? prefix, string[] keys)[]
        {
            ("sc.volume", null, ["↑", "↓"]),
            ("sc.mute", null, ["M"]),
            ("sc.fullscreen", null, ["F"]),
            ("sc.screenshot", null, ["Ctrl", "S"]),
            ("sc.ontop", null, ["T"])
        });
        PopulateShortcutGroup(ScGroupFile, "sc.secFileWin", new (string desc, string? prefix, string[] keys)[]
        {
            ("sc.openFile", null, ["Ctrl", "O"]),
            ("sc.openSettings", null, ["Ctrl", ","]),
            ("sc.esc", null, ["Esc"])
        });
        PopulateShortcutGroup(ScGroupList, "sc.secList", new (string desc, string? prefix, string[] keys)[]
        {
            ("sc.toggleSidebar", null, ["Tab"]),
            ("sc.parentDir", null, ["Backspace"]),
            ("sc.delList", null, ["Del"]),
            ("sc.trashFile", null, ["Shift", "Del"])
        });
    }

    private void PopulateShortcutGroup(StackPanel host, string titleKey, (string desc, string? prefix, string[] keys)[] items)
    {
        host.Children.Clear();
        host.Children.Add(new TextBlock
        {
            Text = T(titleKey),
            FontSize = 11.5,
            Foreground = BrushTextDim,
            Margin = new Thickness(0, 0, 0, 2)
        });

        foreach (var (desc, prefix, keys) in items)
        {
            var row = new Grid { Height = 24 };
            row.Children.Add(new TextBlock
            {
                Text = T(desc),
                FontSize = 12,
                Foreground = BrushTextMid,
                VerticalAlignment = VerticalAlignment.Center
            });

            var keysPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (prefix is not null)
            {
                keysPanel.Children.Add(new TextBlock
                {
                    Text = T(prefix),
                    FontSize = 11,
                    Foreground = BrushTextDim,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 2, 0)
                });
            }
            foreach (string k in keys)
            {
                keysPanel.Children.Add(new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 1, 6, 1),
                    Child = new TextBlock
                    {
                        Text = k,
                        FontSize = 10.5,
                        Foreground = BrushWhite
                    }
                });
            }
            row.Children.Add(keysPanel);
            host.Children.Add(row);
        }
    }

    private void RebuildPlaylistUi()
    {
        PlaylistStack.Children.Clear();
        _activePlaylistRow = null;
        ClearPlaylistBtn.IsEnabled = _playlist.Count > 0;

        // Pure top path bar (Dir Option C)
        if (_browseDir is not null)
        {
            BrowsePathBar.Visibility = Visibility.Visible;
            string displayPath = _browseDir == ThisPcSentinel ? T("pl.thisPc") : _browseDir;
            BrowsePathText.Text = displayPath;
            ToolTipService.SetToolTip(BrowsePathBar, displayPath);
        }
        else
        {
            BrowsePathBar.Visibility = Visibility.Collapsed;
        }

        // Bottom quick-locate strip (visible only when browsing away from active playing directory)
        bool showJumpBar = _hasMedia && _browseDir is not null && !IsBrowsingPlayingDir();
        NowPlayingJumpBar.Visibility = showJumpBar ? Visibility.Visible : Visibility.Collapsed;
        if (showJumpBar)
        {
            NowPlayingJumpText.Text = _currentFilename;
        }

        bool viewingActive = IsViewingActivePlaylist();
        var videos = viewingActive ? _playlist : _browseVideos;
        string? parentTarget = GetParentBrowseTarget(_browseDir);
        bool hasParent = parentTarget is not null;
        bool hasFolders = _browseDir is not null && _browseFolders.Count > 0;

        PlaylistEmptyText.Visibility = (!hasParent && !hasFolders && videos.Count == 0)
            ? Visibility.Visible
            : Visibility.Collapsed;

        // 1. Minimal '..' parent row
        if (hasParent)
        {
            string target = parentTarget!;
            var parentRow = CreateBrowseNavRow(
                label: "..",
                iconPathData: "M12,19 V5 M5,12 L12,5 L19,12",
                isDrive: false,
                dimLabel: true,
                onTap: () => NavigateBrowseDir(target));
            PlaylistStack.Children.Add(parentRow);
        }

        // 2. Video-containing subfolders (or local drives in This PC)
        if (hasFolders)
        {
            foreach (var folder in _browseFolders)
            {
                string target = folder.Path;
                var folderRow = CreateBrowseNavRow(
                    label: folder.Name,
                    iconPathData: folder.IsDrive
                        ? "M4,7 H20 A2,2 0 0,1 22,9 V15 A2,2 0 0,1 20,17 H4 A2,2 0 0,1 2,15 V9 A2,2 0 0,1 4,7 Z"
                        : "M3,7 A2,2 0 0,1 5,5 H9 L11,7 H19 A2,2 0 0,1 21,9 V17 A2,2 0 0,1 19,19 H5 A2,2 0 0,1 3,17 Z",
                    isDrive: folder.IsDrive,
                    dimLabel: false,
                    onTap: () => NavigateBrowseDir(target));
                PlaylistStack.Children.Add(folderRow);
            }
        }

        // Subtle separator between folders and video files
        if ((hasParent || hasFolders) && videos.Count > 0)
        {
            PlaylistStack.Children.Add(new Border
            {
                Height = 1,
                Margin = new Thickness(8, 3, 8, 3),
                Background = BrushDividerSubtle
            });
        }

        // Empty folder hint (still keeps '..' immediately clickable above)
        if (hasParent && !hasFolders && videos.Count == 0)
        {
            PlaylistStack.Children.Add(new TextBlock
            {
                Text = T("pl.emptyFolder"),
                FontSize = 12,
                Foreground = BrushTextDim,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 28, 0, 0)
            });
        }

        // 3. Video file rows
        for (int i = 0; i < videos.Count; i++)
        {
            int idx = i;
            var item = videos[i];
            bool isActive = viewingActive && i == _playlistIndex;
            bool isFocused = viewingActive && i == _focusedPlaylistIndex && !isActive;

            var rowGrid = new Grid
            {
                Height = 34,
                Padding = new Thickness(0, 0, 6, 0),
                Background = isActive ? BrushRowActiveBg : isFocused ? BrushRowHoverBg : BrushTransparent,
                BorderBrush = isActive ? BrushRowActiveBorder : BrushTransparent,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6)
            };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            if (isActive)
            {
                _activePlaylistRow = rowGrid;
                var indicator = new Border
                {
                    Width = 2.5,
                    Height = 16,
                    CornerRadius = new CornerRadius(1.25),
                    Background = BrushIconBright,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(2.5, 0, 0, 0)
                };
                Grid.SetColumn(indicator, 0);
                rowGrid.Children.Add(indicator);
            }

            var mark = isActive
                ? new TextBlock { Text = "▶", FontSize = 9, Foreground = BrushWhite, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                : new TextBlock { Text = (i + 1).ToString(CultureInfo.InvariantCulture), FontSize = 11, Foreground = BrushTextDim, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(mark, FontNumeralAlignment.Tabular);
            Grid.SetColumn(mark, 1);
            rowGrid.Children.Add(mark);

            var nameBlock = new TextBlock
            {
                Text = item.Name,
                FontSize = 12.5,
                Foreground = isActive ? BrushWhite : BrushTextMid,
                FontWeight = isActive ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 6, 0)
            };
            ToolTipService.SetToolTip(nameBlock, item.Name);
            Grid.SetColumn(nameBlock, 2);
            rowGrid.Children.Add(nameBlock);

            if (_showPlaylistDurations && item.Duration > 0)
            {
                var durBlock = new TextBlock
                {
                    Text = FormatClock(item.Duration),
                    FontSize = 11,
                    Foreground = BrushTextDim,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, viewingActive ? 4 : 2, 0)
                };
                Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(durBlock, FontNumeralAlignment.Tabular);
                Grid.SetColumn(durBlock, 3);
                rowGrid.Children.Add(durBlock);
            }

            Button? delBtn = null;
            if (viewingActive)
            {
                delBtn = new Button
                {
                    Content = "✕",
                    FontSize = 9.5,
                    Width = 22,
                    Height = 22,
                    Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(5),
                    Background = BrushTransparent,
                    BorderThickness = new Thickness(0),
                    Foreground = BrushTextDim,
                    Opacity = 0,
                    VerticalAlignment = VerticalAlignment.Center
                };
                ToolTipService.SetToolTip(delBtn, T("pl.removeFromList"));
                delBtn.Click += (_, _) => RemovePlaylistIndex(idx);
                Grid.SetColumn(delBtn, 4);
                rowGrid.Children.Add(delBtn);
            }

            rowGrid.PointerEntered += (_, _) =>
            {
                if (!isActive) rowGrid.Background = BrushRowHoverBg;
                if (delBtn is not null) delBtn.Opacity = 1;
            };
            rowGrid.PointerExited += (_, _) =>
            {
                rowGrid.Background = isActive ? BrushRowActiveBg : isFocused ? BrushRowHoverBg : BrushTransparent;
                if (delBtn is not null) delBtn.Opacity = 0;
            };
            rowGrid.Tapped += (_, e) =>
            {
                if (delBtn is not null && e.OriginalSource is FrameworkElement fe && IsDescendantOf(fe, delBtn)) return;
                if (viewingActive)
                {
                    _focusedPlaylistIndex = idx;
                    LoadPlaylistItem(idx);
                }
                else
                {
                    PlayBrowsedVideo(idx);
                }
            };

            PlaylistStack.Children.Add(rowGrid);
        }

        UpdateNavButtonStates();
    }

    private static Grid CreateBrowseNavRow(string label, string iconPathData, bool isDrive, bool dimLabel, Action onTap)
    {
        var row = new Grid
        {
            Height = 31,
            Padding = new Thickness(0, 0, 8, 0),
            Background = BrushTransparent,
            CornerRadius = new CornerRadius(6)
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), iconPathData),
            Stroke = dimLabel ? BrushTextDim : BrushIconDim,
            StrokeThickness = 1.7,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round
        });
        if (isDrive)
        {
            var dot = new Ellipse { Width = 2.4, Height = 2.4, Fill = BrushIconDim };
            Canvas.SetLeft(dot, 16.5);
            Canvas.SetTop(dot, 11.8);
            canvas.Children.Add(dot);
        }

        var icon = new Viewbox
        {
            Width = dimLabel ? 11.5 : 13,
            Height = dimLabel ? 11.5 : 13,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = canvas
        };
        Grid.SetColumn(icon, 1);
        row.Children.Add(icon);

        var text = new TextBlock
        {
            Text = label,
            FontSize = dimLabel ? 12 : 12.5,
            Foreground = dimLabel ? BrushTextDim : BrushTextMid,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 4, 0)
        };
        if (!dimLabel) ToolTipService.SetToolTip(text, label);
        Grid.SetColumn(text, 2);
        row.Children.Add(text);

        row.PointerEntered += (_, _) => row.Background = BrushRowHoverBg;
        row.PointerExited += (_, _) => row.Background = BrushTransparent;
        row.Tapped += (_, _) => onTap();
        return row;
    }

    private void ScrollActivePlaylistIntoView()
    {
        if (_activePlaylistRow is not FrameworkElement row) return;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            try { row.StartBringIntoView(); } catch { }
        });
    }

    private static bool IsDescendantOf(DependencyObject? child, DependencyObject target)
    {
        var cur = child;
        while (cur is not null)
        {
            if (ReferenceEquals(cur, target)) return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }

    private void RebuildTracksUi()
    {
        AudioTracksStack.Children.Clear();
        SubTracksStack.Children.Clear();

        var audioTracks = _tracks.Where(t => t.Type == "audio").ToList();
        var subTracks = _tracks.Where(t => t.Type == "sub").ToList();

        AdjAudioDelayRow.Visibility = audioTracks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (audioTracks.Count == 0)
        {
            AudioTracksStack.Children.Add(new TextBlock
            {
                Text = T("panel.noAudio"),
                FontSize = 12,
                Foreground = BrushTextDim,
                Margin = new Thickness(8, 4, 0, 4)
            });
        }
        else
        {
            for (int i = 0; i < audioTracks.Count; i++)
            {
                var tr = audioTracks[i];
                bool active = _aid == tr.Id;
                AudioTracksStack.Children.Add(CreateTrackRow(
                    active, tr.DisplayLabel(i), tr.CodecBadge(),
                    () => SetAudioTrack(tr.Id)));
            }
        }

        SubTracksStack.Children.Add(CreateTrackRow(
            _sid is null, T("panel.none"), "",
            () => SetSubTrack(null)));

        for (int i = 0; i < subTracks.Count; i++)
        {
            var tr = subTracks[i];
            bool active = _sid == tr.Id;
            SubTracksStack.Children.Add(CreateTrackRow(
                active, tr.DisplayLabel(i), tr.CodecBadge(),
                () => SetSubTrack(tr.Id)));
        }
    }

    private Button CreateTrackRow(bool active, string label, string meta, Action onClick)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var chk = new TextBlock
        {
            Text = active ? "✓" : "",
            FontSize = 11.5,
            Foreground = BrushWhite,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(chk, 0);
        g.Children.Add(chk);

        var name = new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            Foreground = active ? BrushWhite : BrushTextMid,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(name, 1);
        g.Children.Add(name);

        if (!string.IsNullOrEmpty(meta))
        {
            var badge = new TextBlock
            {
                Text = meta,
                FontSize = 10.5,
                Foreground = BrushTextDim,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(badge, 2);
            g.Children.Add(badge);
        }

        var btn = new Button
        {
            Content = g,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = active ? BrushRowActiveBg : BrushTransparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 7, 8, 7)
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private void UpdateRepeatShuffleUi()
    {
        IconRepeatOff.Visibility = _repeatMode == RepeatMode.Off ? Visibility.Visible : Visibility.Collapsed;
        IconRepeatAll.Visibility = _repeatMode == RepeatMode.All ? Visibility.Visible : Visibility.Collapsed;
        IconRepeatOne.Visibility = _repeatMode == RepeatMode.One ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(RepeatBtn, _repeatMode switch
        {
            RepeatMode.All => T("pl.repeatAll"),
            RepeatMode.One => T("pl.repeatOne"),
            _ => T("pl.repeatOff")
        });

        RepeatBtn.Background = _repeatMode != RepeatMode.Off ? BrushChoiceActiveBg : BrushTransparent;
        ShuffleBtn.Background = _shuffle ? BrushChoiceActiveBg : BrushTransparent;
        bool sortActive = _sortMenuOpen || _sortMode != PlaylistSortMode.Name || !_sortAsc;
        SortBtn.Background = sortActive ? BrushChoiceActiveBg : BrushTransparent;

        IconShuffle.Stroke = _shuffle ? BrushIconBright : BrushIconDim;
        IconSort.Stroke = sortActive ? BrushIconBright : BrushIconDim;
        UpdateNavButtonStates();
    }

    private void UpdateSortPopoverUi()
    {
        string arrow = _sortAsc ? "↑" : "↓";
        ApplySortRowStyle(SortNameLabel, SortNameArrow, _sortMode == PlaylistSortMode.Name, arrow);
        ApplySortRowStyle(SortTimeLabel, SortTimeArrow, _sortMode == PlaylistSortMode.Modified, arrow);
        ApplySortRowStyle(SortDurLabel, SortDurArrow, _sortMode == PlaylistSortMode.Duration, arrow);
    }

    private static void ApplySortRowStyle(TextBlock label, TextBlock arrowText, bool selected, string arrow)
    {
        label.Foreground = selected ? BrushWhite : BrushChoiceIdleFg;
        arrowText.Text = selected ? arrow : "";
    }

    private void OpenSortPopover()
    {
        _sortMenuHideTimer.Stop();
        _sortMenuOpen = true;
        UpdateSortPopoverUi();
        SortPopover.Visibility = Visibility.Visible;
        UpdateRepeatShuffleUi();
    }

    private void CloseSortPopover()
    {
        _sortMenuHideTimer.Stop();
        if (!_sortMenuOpen && SortPopover.Visibility == Visibility.Collapsed) return;
        _sortMenuOpen = false;
        _sortBtnHovered = false;
        _sortPopoverHovered = false;
        SortPopover.Visibility = Visibility.Collapsed;
        UpdateRepeatShuffleUi();
    }

    private void UpdateNavButtonStates()
    {
        bool canPrev = _playlist.Count > 1 && (_repeatMode == RepeatMode.All || _shuffle || _playlistIndex > 0);
        bool canNext = _playlist.Count > 1 && (_repeatMode == RepeatMode.All || _shuffle || _playlistIndex < _playlist.Count - 1);
        PrevBtn.IsEnabled = canPrev;
        PrevBtn.Opacity = canPrev ? 1.0 : 0.35;
        NextBtn.IsEnabled = canNext;
        NextBtn.Opacity = canNext ? 1.0 : 0.35;
    }

    private void UpdateAdjustUi()
    {
        AdjAudioDelayVal.Text = $"{(_audioDelay >= 0 ? "+" : "")}{_audioDelay:F1}s";
        AdjSubDelayVal.Text = $"{(_subDelay >= 0 ? "+" : "")}{_subDelay:F1}s";
        AdjSubPosVal.Text = _subPos.ToString(CultureInfo.InvariantCulture);
        AdjSubScaleVal.Text = $"{Math.Round(_subScale * 100)}%";
        AdjSubBrightVal.Text = $"{_subBrightness}%";

        bool hasOffset = Math.Abs(_audioDelay) > 0.001 || Math.Abs(_subDelay) > 0.001 ||
                         _subPos != 100 || Math.Abs(_subScale - 1.0) > 0.01 || _subBrightness != 100;
        AdjustDot.Visibility = hasOffset ? Visibility.Visible : Visibility.Collapsed;
        AdjustResetBtn.Visibility = hasOffset ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RebuildContextMenu()
    {
        ContextMenuStack.Children.Clear();

        ContextMenuStack.Children.Add(CreateMenuItem(T("menu.openFile"), "Ctrl+O", () => _ = OpenFileDialogAsync()));

        if (!_hasMedia)
        {
            ContextMenuStack.Children.Add(CreateMenuSeparator());
            ContextMenuStack.Children.Add(CreateMenuItem(T("menu.settings"), "Ctrl+,", () => ToggleSettings(SettingsTab.Settings)));
            ContextMenuStack.Children.Add(CreateMenuItem(T("menu.about"), "", () => ToggleSettings(SettingsTab.About)));
            return;
        }

        ContextMenuStack.Children.Add(CreateMenuSeparator());

        // Inline Speed selector
        var speedStrip = new StackPanel { Spacing = 6, Padding = new Thickness(8, 4, 8, 4) };
        speedStrip.Children.Add(new TextBlock { Text = T("menu.speed"), FontSize = 11, Foreground = BrushTextDim });
        var speedRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        foreach (double rate in new[] { 0.5, 0.75, 1.0, 1.25, 1.5, 2.0 })
        {
            bool active = Math.Abs(_speed - rate) < 0.01;
            var b = new Button
            {
                Content = $"{rate:0.##}×",
                FontSize = 11,
                Padding = new Thickness(6, 3, 6, 3),
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(0),
                Background = active ? BrushChoiceActiveBg : BrushTransparent,
                Foreground = active ? BrushChoiceActiveFg : BrushChoiceIdleFg
            };
            double r = rate;
            b.Click += (_, _) => { CloseContextMenu(); SetSpeed(r, showHint: true); };
            speedRow.Children.Add(b);
        }
        speedStrip.Children.Add(speedRow);
        ContextMenuStack.Children.Add(speedStrip);

        ContextMenuStack.Children.Add(CreateMenuSeparator());
        ContextMenuStack.Children.Add(CreateMenuItem((_alwaysOnTop ? "✓ " : "") + T("menu.alwaysOnTop"), "T", ToggleAlwaysOnTop));
        ContextMenuStack.Children.Add(CreateMenuItem(T("menu.settings"), "Ctrl+,", () => ToggleSettings(SettingsTab.Settings)));
    }

    private Button CreateMenuItem(string label, string shortcut, Action action)
    {
        var g = new Grid { MinWidth = 204 };
        g.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            Foreground = BrushWhite,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (!string.IsNullOrEmpty(shortcut))
        {
            g.Children.Add(new TextBlock
            {
                Text = shortcut,
                FontSize = 11,
                Foreground = BrushTextDim,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(18, 0, 0, 0)
            });
        }
        var btn = new Button
        {
            Content = g,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = BrushTransparent,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 7, 10, 7)
        };
        btn.Click += (_, _) => { CloseContextMenu(); action(); };
        return btn;
    }

    private static Border CreateMenuSeparator() => new()
    {
        Height = 1,
        Background = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)),
        Margin = new Thickness(6, 3, 6, 3)
    };

    // =========================================================================
    // Direct UI Button Handlers (Settings / Sidebar / Dialogs / About)
    // =========================================================================

    private void OpenFileBtn_Click(object sender, RoutedEventArgs e) => _ = OpenFileDialogAsync();
    private void HomeLastDirBtn_Click(object sender, RoutedEventArgs e) => OpenHomeLastDir();
    private void AddFilesBtn_Click(object sender, RoutedEventArgs e) => _ = OpenFileDialogAsync(append: true);
    private void LoadSubBtn_Click(object sender, RoutedEventArgs e) => _ = OpenSubtitleDialogAsync();

    private string? GetValidLastOpenedDir()
    {
        string? dir = _store.Window.LastOpenedDir;
        if (string.IsNullOrWhiteSpace(dir)) return null;
        try
        {
            return Directory.Exists(dir) ? NormalizeDir(dir) : null;
        }
        catch { return null; }
    }

    private static string FormatFolderShortName(string dir)
    {
        string trimmed = dir.TrimEnd('\\', '/');
        if (trimmed.Length == 2 && trimmed[1] == ':') return trimmed + "\\";
        string name = System.IO.Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? dir : name;
    }

    private void UpdateHomeLastDirUi()
    {
        string? dir = GetValidLastOpenedDir();
        if (dir is not null)
        {
            HomeLastDirNameText.Text = FormatFolderShortName(dir);
            ToolTipService.SetToolTip(HomeLastDirBtn, dir);
            HomeLastDirBtn.Visibility = Visibility.Visible;
        }
        else
        {
            HomeLastDirBtn.Visibility = Visibility.Collapsed;
        }
        if (!_hasMedia)
        {
            DispatcherQueue.TryEnqueue(UpdateNativeTitleBarDragRegion);
        }
    }

    private void OpenHomeLastDir()
    {
        if (!_hasMedia && _rightOpen)
        {
            SetRightOpen(false);
            return;
        }
        string? dir = GetValidLastOpenedDir();
        if (dir is null)
        {
            UpdateHomeLastDirUi();
            return;
        }
        SetRightTab(RightPanelTab.Playlist);
        NavigateBrowseDir(dir);
        SetRightOpen(true);
    }

    private void EmptyStatePanel_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.OriginalSource is DependencyObject src &&
            (IsDescendantOf(src, HomeOpenBtn) || IsDescendantOf(src, HomeLastDirBtn)))
        {
            return;
        }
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
        }
    }

    private async Task OpenFileDialogAsync(bool append = false)
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, _mainHwnd);
        foreach (string ext in VideoExts) picker.FileTypeFilter.Add("." + ext);
        picker.FileTypeFilter.Add("*");

        var files = await picker.PickMultipleFilesAsync();
        if (files is not null && files.Count > 0)
        {
            OpenPaths(files.Select(f => f.Path).ToArray(), append);
        }
    }

    private async Task OpenSubtitleDialogAsync()
    {
        if (!_hasMedia) return;
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, _mainHwnd);
        foreach (string ext in SubExts) picker.FileTypeFilter.Add("." + ext);
        picker.FileTypeFilter.Add("*");

        var file = await picker.PickSingleFileAsync();
        if (file is not null)
        {
            _mpv.CommandAsync("sub-add", file.Path, "select");
            ShowOsdText(T("toast.subLoaded"));
        }
    }

    private async void ChooseShotDirBtn_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        InitializeWithWindow.Initialize(picker, _mainHwnd);
        picker.FileTypeFilter.Add("*");

        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
        {
            _store.Settings.ScreenshotDir = folder.Path;
            _store.Save();
            UpdateScreenshotDirUi();
        }
    }

    private void OpenShotDirBtn_Click(object sender, RoutedEventArgs e)
    {
        string dir = _store.ResolveScreenshotDir();
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch { }
    }

    private void UpdateFrostBarUi()
    {
        int val = Math.Clamp(_store.Settings.FrostStrength, 0, 100);
        FrostValText.Text = val.ToString(CultureInfo.InvariantCulture);
        double trackW = FrostBarWrap.ActualWidth > 1 ? FrostBarWrap.ActualWidth : 168.0;
        double fillW = trackW * (val / 100.0);
        FrostFill.Width = fillW;
        FrostThumb.Margin = new Thickness(Math.Clamp(fillW - 5.5, 0, Math.Max(0, trackW - 11)), 0, 0, 0);
    }

    private void ApplyFrostFromPointerX(double x)
    {
        double trackW = FrostBarWrap.ActualWidth > 1 ? FrostBarWrap.ActualWidth : 168.0;
        int val = Math.Clamp((int)Math.Round(Math.Clamp(x / trackW, 0, 1) * 100), 0, 100);
        if (val != _store.Settings.FrostStrength)
        {
            _store.Settings.FrostStrength = val;
            _backdrop.ApplyFrost(val);
        }
        UpdateFrostBarUi();
    }

    private void FrostBarWrap_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateFrostBarUi();

    private void FrostBarWrap_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _animFrostHover.AnimateTo(1.0, 120, easeOut: true);
        EnsureMotionLoop();
    }

    private void FrostBarWrap_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_frostDragging)
        {
            _animFrostHover.AnimateTo(0.0, 130, easeOut: false);
            EnsureMotionLoop();
        }
    }

    private void FrostBarWrap_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(FrostBarWrap);
        if (!pt.Properties.IsLeftButtonPressed) return;
        _frostDragging = true;
        FrostBarWrap.CapturePointer(e.Pointer);
        _animFrostHover.AnimateTo(1.0, 100, easeOut: true);
        EnsureMotionLoop();
        ApplyFrostFromPointerX(pt.Position.X);
        e.Handled = true;
    }

    private void FrostBarWrap_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_frostDragging) return;
        ApplyFrostFromPointerX(e.GetCurrentPoint(FrostBarWrap).Position.X);
        e.Handled = true;
    }

    private void FrostBarWrap_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_frostDragging) return;
        _frostDragging = false;
        FrostBarWrap.ReleasePointerCapture(e.Pointer);
        _store.Save();
        var pt = e.GetCurrentPoint(FrostBarWrap).Position;
        if (pt.X < 0 || pt.X > FrostBarWrap.ActualWidth || pt.Y < 0 || pt.Y > FrostBarWrap.ActualHeight)
        {
            _animFrostHover.AnimateTo(0.0, 130, easeOut: false);
            EnsureMotionLoop();
        }
        e.Handled = true;
    }

    private void LangBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string lang) return;
        _store.Settings.UiLanguage = lang;
        _store.Save();
        UpdateSettingsChoiceVisuals();
        ApplyLocalization();
    }

    private void BoostSpeedBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string s) return;
        if (double.TryParse(s, CultureInfo.InvariantCulture, out double rate))
        {
            _store.Settings.LongPressSpeed = rate;
            _store.Save();
            UpdateSettingsChoiceVisuals();
        }
    }

    private void HwdecBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string mode) return;
        _store.Settings.Hwdec = mode;
        _store.Save();
        _mpv.SetPropertyString("hwdec", mode);
        UpdateSettingsChoiceVisuals();
    }

    private async void CheckUpdateBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_checkingUpdate || _downloadingUpdate || _installingUpdate) return;

        if (_updateInfo?.Status == "available")
        {
            if (!string.IsNullOrEmpty(_updateInfo.SetupDownloadUrl))
            {
                await StartInAppUpdateDownloadAsync(_updateInfo);
                return;
            }
            if (!string.IsNullOrEmpty(_updateInfo.Url))
            {
                try { Process.Start(new ProcessStartInfo(_updateInfo.Url) { UseShellExecute = true }); } catch { }
            }
            return;
        }

        _checkingUpdate = true;
        _updateErrorText = null;
        UpdateAboutButtonUi();
        _updateInfo = await UpdateChecker.CheckAsync();
        _checkingUpdate = false;
        UpdateAboutButtonUi();
    }

    private async Task StartInAppUpdateDownloadAsync(UpdateCheckResult info)
    {
        _updateCts?.Dispose();
        _updateCts = new CancellationTokenSource();
        var ct = _updateCts.Token;

        _downloadingUpdate = true;
        _installingUpdate = false;
        _updateErrorText = null;
        UpdateFill.Width = 0;
        UpdatePctText.Text = "0%";
        UpdateSpeedText.Text = info.SetupFileSize > 0
            ? $"0.0 / {info.SetupFileSize / (1024.0 * 1024.0):F1} MB"
            : "0.0 MB";
        UpdateAboutButtonUi();

        var progress = new Progress<UpdateDownloadProgress>(p =>
        {
            if (!_downloadingUpdate) return;
            double total = p.TotalBytes > 0 ? p.TotalBytes : Math.Max(1, info.SetupFileSize);
            double frac = total > 0 ? Math.Clamp(p.BytesReceived / total, 0.0, 1.0) : 0.0;
            double trackW = UpdateTrack.ActualWidth > 1 ? UpdateTrack.ActualWidth : 264.0;
            UpdateFill.Width = trackW * frac;
            UpdatePctText.Text = $"{(int)Math.Round(frac * 100)}%";

            double doneMb = p.BytesReceived / (1024.0 * 1024.0);
            double totalMb = total / (1024.0 * 1024.0);
            double mbps = p.BytesPerSecond / (1024.0 * 1024.0);
            UpdateSpeedText.Text = mbps >= 0.05
                ? $"{doneMb:F1} / {totalMb:F1} MB · {mbps:F1} MB/s"
                : $"{doneMb:F1} / {totalMb:F1} MB";
        });

        try
        {
            string downloadedExe = await UpdateChecker.DownloadSetupAsync(info, progress, ct);
            _downloadingUpdate = false;
            _installingUpdate = true;
            UpdateAboutButtonUi();

            await Task.Delay(260);
            bool willSelfReplace = UpdateChecker.LaunchDownloadedUpdater(downloadedExe);
            if (willSelfReplace)
            {
                PerformFastShutdown();
            }
            else
            {
                _installingUpdate = false;
                UpdateAboutButtonUi();
            }
        }
        catch (OperationCanceledException)
        {
            _downloadingUpdate = false;
            _installingUpdate = false;
            UpdateAboutButtonUi();
        }
        catch (InvalidDataException)
        {
            _downloadingUpdate = false;
            _installingUpdate = false;
            _updateErrorText = T("about.verifyFailed");
            UpdateAboutButtonUi();
        }
        catch
        {
            _downloadingUpdate = false;
            _installingUpdate = false;
            _updateErrorText = T("about.downloadFailed");
            UpdateAboutButtonUi();
        }
    }

    private void UpdateCancelBtn_Click(object sender, RoutedEventArgs e)
    {
        try { _updateCts?.Cancel(); } catch { }
    }

    private void UpdateGitHubBtn_Click(object sender, RoutedEventArgs e)
    {
        string url = !string.IsNullOrEmpty(_updateInfo?.Url)
            ? _updateInfo.Url
            : $"{UpdateChecker.RepoUrl}/releases/latest";
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    private void SettingsTabGeneral_Click(object sender, RoutedEventArgs e) => SetSettingsTab(SettingsTab.Settings);
    private void SettingsTabShortcuts_Click(object sender, RoutedEventArgs e) => SetSettingsTab(SettingsTab.Shortcuts);
    private void SettingsTabAbout_Click(object sender, RoutedEventArgs e) => SetSettingsTab(SettingsTab.About);
    private void CloseSettingsBtn_Click(object sender, RoutedEventArgs e) => SetSettingsOpen(false);
    private void OscSettingsBtn_Click(object sender, RoutedEventArgs e) => ToggleSettings();
    private void OscPanelBtn_Click(object sender, RoutedEventArgs e) => ToggleRightPanel();
    private void OscSpeedBadge_Click(object sender, RoutedEventArgs e) => SetSpeed(1.0, showHint: true);
    private void CollapseSidebarBtn_Click(object sender, RoutedEventArgs e) => SetRightOpen(false);
    private void TabPlaylistBtn_Click(object sender, RoutedEventArgs e) => SetRightTab(RightPanelTab.Playlist);
    private void TabTracksBtn_Click(object sender, RoutedEventArgs e) => SetRightTab(RightPanelTab.Tracks);
    private void PlayPauseBtn_Click(object sender, RoutedEventArgs e) => TogglePause();
    private void PrevBtn_Click(object sender, RoutedEventArgs e) => PlayPrevious();
    private void NextBtn_Click(object sender, RoutedEventArgs e) => PlayNext();
    private void MuteBtn_Click(object sender, RoutedEventArgs e) => ToggleMute(showHint: false);
    private void ClearPlaylistBtn_Click(object sender, RoutedEventArgs e) { _playlist.Clear(); ReturnToEmptyState(); }
    private void RepeatBtn_Click(object sender, RoutedEventArgs e) => CycleRepeatMode();
    private void ShuffleBtn_Click(object sender, RoutedEventArgs e) => ToggleShuffle();
    private void SortBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_sortMenuOpen) CloseSortPopover();
        else OpenSortPopover();
    }
    private void SortBtn_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _sortBtnHovered = true;
        _sortMenuHideTimer.Stop();
    }
    private void SortBtn_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _sortBtnHovered = false;
        if (_sortMenuOpen && !_sortPopoverHovered) _sortMenuHideTimer.Start();
    }
    private void SortPopover_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _sortPopoverHovered = true;
        _sortMenuHideTimer.Stop();
    }
    private void SortPopover_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _sortPopoverHovered = false;
        if (_sortMenuOpen && !_sortBtnHovered) _sortMenuHideTimer.Start();
    }
    private void SortOption_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not string tag) return;
        var mode = tag switch
        {
            "mtime" => PlaylistSortMode.Modified,
            "duration" => PlaylistSortMode.Duration,
            _ => PlaylistSortMode.Name
        };
        SetPlaylistSortMode(mode);
    }
    private void NowPlayingJumpBar_PointerEntered(object sender, PointerRoutedEventArgs e) =>
        NowPlayingJumpBar.Background = BrushJumpHoverBg;
    private void NowPlayingJumpBar_PointerExited(object sender, PointerRoutedEventArgs e) =>
        NowPlayingJumpBar.Background = BrushJumpIdleBg;
    private void NowPlayingJumpBar_Tapped(object sender, TappedRoutedEventArgs e) =>
        JumpBackToPlayingDir();
    private void TimeText_Tapped(object sender, TappedRoutedEventArgs e)
    {
        _timeFormat = _timeFormat switch
        {
            TimeFormat.Time => TimeFormat.Timecode,
            TimeFormat.Timecode => TimeFormat.Frame,
            _ => TimeFormat.Time
        };
        UpdateTimeDisplay();
    }

    private void AdjustToggleBtn_Click(object sender, RoutedEventArgs e)
    {
        _adjustOpen = !_adjustOpen;
        if (_adjustOpen) AdjustBody.Visibility = Visibility.Visible;
        _animAdjust.AnimateTo(_adjustOpen ? 1.0 : 0.0, _adjustOpen ? 160 : 120, easeOut: _adjustOpen);
        EnsureMotionLoop();
    }

    private void AdjustResetBtn_Click(object sender, RoutedEventArgs e)
    {
        SetAudioDelay(0);
        SetSubDelay(0);
        SetSubPos(100);
        SetSubScale(1.0);
        SetSubBrightness(100);
    }

    private void AudioDelayMinus_Click(object sender, RoutedEventArgs e) => SetAudioDelay(_audioDelay - 0.1);
    private void AudioDelayPlus_Click(object sender, RoutedEventArgs e) => SetAudioDelay(_audioDelay + 0.1);
    private void SubDelayMinus_Click(object sender, RoutedEventArgs e) => SetSubDelay(_subDelay - 0.1);
    private void SubDelayPlus_Click(object sender, RoutedEventArgs e) => SetSubDelay(_subDelay + 0.1);
    private void SubPosUp_Click(object sender, RoutedEventArgs e) => SetSubPos(_subPos - 2);
    private void SubPosDown_Click(object sender, RoutedEventArgs e) => SetSubPos(_subPos + 2);
    private void SubScaleMinus_Click(object sender, RoutedEventArgs e) => SetSubScale(_subScale - 0.05);
    private void SubScalePlus_Click(object sender, RoutedEventArgs e) => SetSubScale(_subScale + 0.05);
    private void SubBrightMinus_Click(object sender, RoutedEventArgs e) => SetSubBrightness(_subBrightness - 5);
    private void SubBrightPlus_Click(object sender, RoutedEventArgs e) => SetSubBrightness(_subBrightness + 5);

    private void WinMinBtn_Click(object sender, RoutedEventArgs e)
    {
        if (AppWindow.Presenter is OverlappedPresenter p) p.Minimize();
    }

    private void WinMaxBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isFullscreen) ToggleFullscreen();
        else ToggleMaximize();
    }

    private void WinCloseBtn_Click(object sender, RoutedEventArgs e) => Close();
}
