using System.Diagnostics;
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
    private const int WinMinW = 680;
    private const int WinMinH = 360;
    private const double RightPanelMinW = 248;
    private const double RightPanelMaxW = 480;
    private const double SettingsMinW = 440;
    private const double SettingsMinH = 340;

    private static readonly PropertyInfo? ProtectedCursorProp = typeof(UIElement).GetProperty(
        "ProtectedCursor",
        BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly SolidColorBrush BrushTransparent = new(Colors.Transparent);
    private static readonly SolidColorBrush BrushChoiceActiveBg = new(Color.FromArgb(42, 255, 255, 255));
    private static readonly SolidColorBrush BrushChoiceActiveFg = new(Color.FromArgb(250, 255, 255, 255));
    private static readonly SolidColorBrush BrushChoiceIdleFg = new(Color.FromArgb(165, 255, 255, 255));
    private static readonly SolidColorBrush BrushRowActiveBg = new(Color.FromArgb(36, 255, 255, 255));
    private static readonly SolidColorBrush BrushRowActiveBorder = new(Color.FromArgb(34, 255, 255, 255));
    private static readonly SolidColorBrush BrushRowHoverBg = new(Color.FromArgb(18, 255, 255, 255));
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

    // Playlist state
    private readonly List<PlaylistItem> _playlist = new();
    private int _playlistIndex = -1;
    private int _focusedPlaylistIndex = -1;
    private bool _showPlaylistDurations;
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
    private RectInt32? _lastNormalBounds;
    private TimeFormat _timeFormat = TimeFormat.Time;

    // Update check, Frost slider & shutdown state
    private bool _checkingUpdate;
    private UpdateCheckResult? _updateInfo;
    private bool _frostDragging;
    private bool _shutdownStarted;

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
            p.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
            p.IsResizable = true;
            p.IsMinimizable = true;
            p.IsMaximizable = true;
        }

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

        IntPtr res = Win32Native.DefSubclassProc(hWnd, uMsg, wParam, lParam);
        switch (uMsg)
        {
            case Win32Native.WM_DWMCOMPOSITIONCHANGED:
                _backdrop.ReapplyDwmTransparency();
                break;
            case Win32Native.WM_ACTIVATE:
                _backdrop.ReapplyDwmTransparency();
                _videoHost.SyncToOverlay(hWnd, _isFullscreen, forceZOrder: true);
                break;
            case Win32Native.WM_WINDOWPOSCHANGED:
                _videoHost.SyncToOverlay(hWnd, _isFullscreen, forceZOrder: false);
                break;
            case Win32Native.WM_DESTROY:
                Win32Native.RemoveWindowSubclass(hWnd, _subclassProc, SubclassId);
                break;
        }
        return res;
    }

    private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidPositionChange || args.DidSizeChange)
        {
            bool zoomed = Win32Native.IsZoomed(_mainHwnd);
            if (_isMaximized != zoomed && !_isFullscreen)
            {
                _isMaximized = zoomed;
                UpdateCaptionIcons();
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

        // 1. Instant (< 1ms) visual hide before any teardown so the window never freezes or spins on close
        Win32Native.ShowWindow(_mainHwnd, Win32Native.SW_HIDE);
        _videoHost.Hide();
        _thumbs.Hide();

        // 2. Restore cursor / display sleep & persist preferences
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

        // 3. Release single-instance mutex immediately so reopening right away never collides
        try { BeforeProcessExit?.Invoke(); } catch { }

        Win32Native.RemoveWindowSubclass(_mainHwnd, _subclassProc, SubclassId);
        _nativeDropTarget.Dispose();
        _backdrop.Dispose();

        // 4. Tear down both libmpv D3D11/WASAPI contexts off the UI thread with a hard 320ms budget
        var cleanup = Task.Run(() =>
        {
            try { _thumbs.Dispose(); } catch { }
            try { _mpv.Dispose(); } catch { }
        });
        cleanup.Wait(320);
        Environment.Exit(0);
    }

    public void HandleExternalFiles(string[] files)
    {
        if (Win32Native.IsIconic(_mainHwnd))
        {
            if (AppWindow.Presenter is OverlappedPresenter p) p.Restore();
        }
        Activate();
        Win32Native.SetForegroundWindow(_mainHwnd);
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
        EmptyHintText.Text = T("empty.hint");
        ToolTipService.SetToolTip(WinMinBtn, T("win.minimize"));
        ToolTipService.SetToolTip(WinCloseBtn, T("win.close"));
        UpdateCaptionIcons();

        ToolTipService.SetToolTip(PrevBtn, T("osc.prev"));
        ToolTipService.SetToolTip(NextBtn, T("osc.next"));
        ToolTipService.SetToolTip(OscSettingsBtn, T("osc.settings"));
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
        ToolTipService.SetToolTip(ToggleDurBtn, T("pl.showDur"));
        ToolTipService.SetToolTip(AddFilesBtn, T("pl.addTooltip"));
        ToolTipService.SetToolTip(ClearPlaylistBtn, T("pl.clearTooltip"));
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
        AboutVersionText.Text = $"v{UpdateChecker.AppVersion}";
        if (_checkingUpdate)
        {
            CheckUpdateBtn.Content = T("about.checking");
            CheckUpdateBtn.IsEnabled = false;
            return;
        }
        CheckUpdateBtn.IsEnabled = true;
        CheckUpdateBtn.Content = _updateInfo?.Status switch
        {
            "available" when !string.IsNullOrEmpty(_updateInfo.LatestVersion) => T("about.newVersion", ("v", _updateInfo.LatestVersion!)),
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
            ("sc.toggleDur", null, ["F4"]),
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
        PlaylistEmptyText.Visibility = _playlist.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearPlaylistBtn.IsEnabled = _playlist.Count > 0;

        for (int i = 0; i < _playlist.Count; i++)
        {
            int idx = i;
            var item = _playlist[i];
            bool isActive = i == _playlistIndex;
            bool isFocused = i == _focusedPlaylistIndex && !isActive;

            var rowGrid = new Grid
            {
                Height = 35,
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
                    Margin = new Thickness(0, 0, 4, 0)
                };
                Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(durBlock, FontNumeralAlignment.Tabular);
                Grid.SetColumn(durBlock, 3);
                rowGrid.Children.Add(durBlock);
            }

            var delBtn = new Button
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

            rowGrid.PointerEntered += (_, _) =>
            {
                if (!isActive) rowGrid.Background = BrushRowHoverBg;
                delBtn.Opacity = 1;
            };
            rowGrid.PointerExited += (_, _) =>
            {
                rowGrid.Background = isActive ? BrushRowActiveBg : isFocused ? BrushRowHoverBg : BrushTransparent;
                delBtn.Opacity = 0;
            };
            rowGrid.Tapped += (_, e) =>
            {
                if (e.OriginalSource is FrameworkElement fe && IsDescendantOf(fe, delBtn)) return;
                _focusedPlaylistIndex = idx;
                LoadPlaylistItem(idx);
            };

            PlaylistStack.Children.Add(rowGrid);
        }

        UpdateNavButtonStates();
    }

    private void ScrollActivePlaylistIntoView()
    {
        if (_playlistIndex < 0 || _playlistIndex >= PlaylistStack.Children.Count) return;
        if (PlaylistStack.Children[_playlistIndex] is FrameworkElement row)
        {
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                try { row.StartBringIntoView(); } catch { }
            });
        }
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
        ToggleDurBtn.Background = _showPlaylistDurations ? BrushChoiceActiveBg : BrushTransparent;

        IconShuffle.Stroke = _shuffle ? BrushIconBright : BrushIconDim;
        IconDurCircle.Stroke = _showPlaylistDurations ? BrushIconBright : BrushIconDim;
        IconDurHand.Stroke = _showPlaylistDurations ? BrushIconBright : BrushIconDim;
        UpdateNavButtonStates();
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
    private void AddFilesBtn_Click(object sender, RoutedEventArgs e) => _ = OpenFileDialogAsync(append: true);
    private void LoadSubBtn_Click(object sender, RoutedEventArgs e) => _ = OpenSubtitleDialogAsync();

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
        if (_checkingUpdate) return;
        if (_updateInfo?.Status == "available" && !string.IsNullOrEmpty(_updateInfo.Url))
        {
            try { Process.Start(new ProcessStartInfo(_updateInfo.Url) { UseShellExecute = true }); } catch { }
            return;
        }
        _checkingUpdate = true;
        UpdateAboutButtonUi();
        _updateInfo = await UpdateChecker.CheckAsync();
        _checkingUpdate = false;
        UpdateAboutButtonUi();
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
    private void ToggleDurBtn_Click(object sender, RoutedEventArgs e) => TogglePlaylistDurations();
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
