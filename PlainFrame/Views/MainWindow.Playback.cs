using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PlainFrame.Interop;
using PlainFrame.Models;
using PlainFrame.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Streams;

namespace PlainFrame.Views;

public sealed partial class MainWindow
{
    private const int MaxFolderScan = 500;
    private const int ScrubThrottleMs = 50;

    private static readonly HashSet<string> VideoExts = new(StringComparer.OrdinalIgnoreCase)
    {
        "mkv", "mp4", "m4v", "mov", "avi", "wmv", "webm", "flv", "ts", "m2ts", "mts",
        "mpg", "mpeg", "vob", "rmvb", "3gp", "ogv",
        "mp3", "flac", "m4a", "aac", "wav", "ogg", "opus", "wma"
    };

    private static readonly HashSet<string> SubExts = new(StringComparer.OrdinalIgnoreCase)
    {
        "srt", "ass", "ssa", "vtt", "sub", "idx", "sup", "lrc"
    };

    // Seek / scrub / frame-step / boost runtime state
    private bool _pointerScrubbing;
    private bool _didDragSeek;
    private double _seekDownX;
    private double? _scrubPos;
    private double? _settleTarget;
    private long _settleUntil;
    private long _lastSeekSentTicks;
    private bool _volumeDragging;

    private bool _mpvSeeking;
    private double? _pendingSeekTarget;
    private long _pendingSeekUntil;
    private bool _seekInFlight;
    private (double target, bool fast)? _queuedSeek;

    private bool _stepInFlight;
    private readonly Queue<bool> _stepPending = new(); // true = forward
    private long _stepGraceUntil;
    private bool _frameOsdActive;

    private int _seekAccDelta;
    private long _seekAccUntil;

    private bool _boostActive;
    private bool _boostForward;
    private double _boostSavedSpeed = 1.0;
    private bool _boostSavedPause;
    private int _boostRunId;
    private string? _pendingThumbPath;

    private void FlushPendingThumbSync()
    {
        _thumbSyncTimer.Stop();
        string? path = _pendingThumbPath;
        _pendingThumbPath = null;
        if (_shutdownStarted || !_hasMedia || string.IsNullOrEmpty(path)) return;
        if (!string.Equals(path, _currentPath, StringComparison.OrdinalIgnoreCase)) return;
        _thumbs.SyncFile(path);
    }

    private void InitializeMpvEngine()
    {
        try
        {
            int initW = Math.Max(380, _store.Window.Width);
            int initH = Math.Max(360, _store.Window.Height);
            if (Win32Native.GetClientRect(_mainHwnd, out var cr) && cr.Right - cr.Left > 64 && cr.Bottom - cr.Top > 64)
            {
                initW = cr.Right - cr.Left;
                initH = cr.Bottom - cr.Top;
            }
            _videoHost.CompositionSizeRequested = RequestMatchedCompositionSize;
            _mpv.InitializeMainComposition(initW, initH, _store.Settings.Hwdec, _volume, _mute);
            if (_startupFiles.Length > 0)
            {
                DispatcherQueue.TryEnqueue(() => OpenPaths(_startupFiles, append: false));
            }
        }
        catch
        {
            ShowOsdText(T("toast.mpvMissing"), 6000);
        }
    }

    private void WireMpvEvents()
    {
        _mpv.SwapChainChanged += ptr => DispatcherQueue.TryEnqueue(() => _videoHost.SetSwapChain(ptr));

        _mpv.PlaybackRestart += () => DispatcherQueue.TryEnqueue(() =>
        {
            if (!_seekInFlight && _queuedSeek is null)
            {
                _mpvSeeking = false;
                _pendingSeekTarget = null;
                _pendingSeekUntil = 0;
            }
        });

        _mpv.PauseChanged += paused => DispatcherQueue.TryEnqueue(() =>
        {
            if (!paused && _isPaused && (_stepInFlight || Environment.TickCount64 < _stepGraceUntil)) return;
            _isPaused = paused;
            if (!paused) ClearFrameOsd();
            UpdatePlayPauseUi();
            UpdateSleepPrevention();
        });

        _mpv.SeekingChanged += seeking => DispatcherQueue.TryEnqueue(() =>
        {
            bool was = _mpvSeeking;
            _mpvSeeking = seeking;
            if (was && !seeking && !_seekInFlight && _queuedSeek is null)
            {
                bool hadPending = _pendingSeekTarget.HasValue;
                _pendingSeekTarget = null;
                _pendingSeekUntil = 0;
                if (hadPending && _hasMedia && _mpv.IsInitialized)
                {
                    if (_mpv.GetPropertyDouble("time-pos") is double landed)
                    {
                        _timePos = landed;
                        UpdateTimeDisplay();
                    }
                }
            }
        });

        _mpv.TimePosChanged += pos => DispatcherQueue.TryEnqueue(() =>
        {
            if (_pendingSeekTarget.HasValue &&
                (_mpvSeeking || _seekInFlight || Environment.TickCount64 < _pendingSeekUntil))
            {
                if (Math.Abs(pos - _pendingSeekTarget.Value) > 2.5) return;
                _pendingSeekTarget = null;
                _pendingSeekUntil = 0;
            }
            _timePos = pos;
            if (!_pointerScrubbing && _settleTarget.HasValue)
            {
                if (Math.Abs(pos - _settleTarget.Value) < 2.5 || Environment.TickCount64 > _settleUntil)
                {
                    _settleTarget = null;
                    _scrubPos = null;
                }
            }
            UpdateTimeDisplay();
            if (_frameOsdActive && !_stepInFlight) ShowFrameOsd();
        });

        _mpv.DurationChanged += dur => DispatcherQueue.TryEnqueue(() =>
        {
            _duration = dur;
            if (!string.IsNullOrEmpty(_currentPath)) DurationProber.RememberKnownDuration(_currentPath, dur);
            if (_playlistIndex >= 0 && _playlistIndex < _playlist.Count && _playlist[_playlistIndex].Duration <= 0)
            {
                _playlist[_playlistIndex].Duration = dur;
                if (_sortMode == PlaylistSortMode.Duration)
                {
                    SortPlaylistItems(_playlist, keepCurrentPath: _currentPath);
                    ResetShuffleBag();
                }
                if (_rightOpen && _rightTab == RightPanelTab.Playlist && _showPlaylistDurations)
                    RebuildPlaylistUi();
            }
            UpdateTimeDisplay();
        });

        _mpv.VolumeChanged += vol => DispatcherQueue.TryEnqueue(() =>
        {
            _volume = Math.Clamp((int)Math.Round(vol), 0, 100);
            UpdateVolumeUi();
        });

        _mpv.MuteChanged += muted => DispatcherQueue.TryEnqueue(() =>
        {
            _mute = muted;
            UpdateVolumeUi();
        });

        _mpv.SpeedChanged += spd => DispatcherQueue.TryEnqueue(() =>
        {
            _speed = spd;
            bool show = Math.Abs(spd - 1.0) > 0.01;
            OscSpeedBadge.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) OscSpeedText.Text = $"{spd:0.##}×";
        });

        _mpv.TrackListChanged += () => DispatcherQueue.TryEnqueue(() =>
        {
            _tracks = _mpv.ReadTrackList();
            if (_rightOpen && _rightTab == RightPanelTab.Tracks) RebuildTracksUi();
        });

        _mpv.AidChanged += id => DispatcherQueue.TryEnqueue(() =>
        {
            _aid = id;
            if (_rightOpen && _rightTab == RightPanelTab.Tracks) RebuildTracksUi();
        });

        _mpv.SidChanged += id => DispatcherQueue.TryEnqueue(() =>
        {
            _sid = id;
            if (_rightOpen && _rightTab == RightPanelTab.Tracks) RebuildTracksUi();
        });

        _mpv.AudioDelayChanged += v => DispatcherQueue.TryEnqueue(() => { _audioDelay = v; UpdateAdjustUi(); });
        _mpv.SubDelayChanged += v => DispatcherQueue.TryEnqueue(() => { _subDelay = v; UpdateAdjustUi(); });
        _mpv.SubPosChanged += v => DispatcherQueue.TryEnqueue(() => { _subPos = (int)Math.Round(v); UpdateAdjustUi(); });
        _mpv.SubScaleChanged += v => DispatcherQueue.TryEnqueue(() => { _subScale = v; UpdateAdjustUi(); });
        _mpv.FpsChanged += v => DispatcherQueue.TryEnqueue(() => _fps = v);
        _mpv.FrameCountChanged += v => DispatcherQueue.TryEnqueue(() => _frameCount = v);
        _mpv.FrameNumberChanged += v => DispatcherQueue.TryEnqueue(() =>
        {
            _frameNumber = v;
            if (_oscShown && _timeFormat != TimeFormat.Time) UpdateTimeDisplay();
            if (_frameOsdActive && !_stepInFlight) ShowFrameOsd();
        });

        _mpv.VideoWidthChanged += w => DispatcherQueue.TryEnqueue(() => { _srcW = w; OnVideoGeometryChanged(); });
        _mpv.VideoHeightChanged += h => DispatcherQueue.TryEnqueue(() => { _srcH = h; OnVideoGeometryChanged(); });
        _mpv.VideoAspectChanged += ar => DispatcherQueue.TryEnqueue(() => { _srcAspect = ar; OnVideoGeometryChanged(); });
        _mpv.VideoOutAspectChanged += ar => DispatcherQueue.TryEnqueue(() => { _srcOutAspect = ar; OnVideoGeometryChanged(); });

        _mpv.EofReachedChanged += eof => DispatcherQueue.TryEnqueue(() =>
        {
            _eofReached = eof;
            UpdateSleepPrevention();
            if (!eof || !_hasMedia) return;

            StopBoost();
            if (_repeatMode == RepeatMode.One)
            {
                _eofReached = false;
                _isPaused = false;
                _timePos = 0;
                _mpv.CommandAsync("seek", "0", "absolute");
                _mpv.SetPropertyFlag("pause", false);
                UpdatePlayPauseUi();
                UpdateTimeDisplay();
                UpdateSleepPrevention();
                return;
            }

            int next = NextPlaylistIndex(autoAdvance: true);
            if (next >= 0)
            {
                LoadPlaylistItem(next);
                return;
            }

            ShowOsc();
        });
    }

    // =========================================================================
    // Zero-Black-Bar Auto-Fit Window Geometry
    // =========================================================================

    private void OnVideoGeometryChanged()
    {
        FitWindowToVideo();
        if (!_hideSidebarForResize && _hasMedia)
        {
            var sz = _videoHost.LastSyncedSize;
            if (sz.W > 0 && sz.H > 0) RequestMatchedCompositionSize(sz.W, sz.H);
        }
    }

    private void RequestMatchedCompositionSize(int w, int h)
    {
        if (w < 1 || h < 1) return;
        double ar = GetCurrentVideoAspectRatio();
        if (ar > 0)
        {
            int fitW = w;
            int fitH = (int)Math.Round(w / ar);
            if (fitH > h)
            {
                fitH = h;
                fitW = (int)Math.Round(h * ar);
            }
            _mpv.SetCompositionSize(fitW, fitH);
        }
        else
        {
            _mpv.SetCompositionSize(w, h);
        }
    }

    private double GetCurrentVideoAspectRatio()
    {
        double ar = _srcOutAspect > 0 ? _srcOutAspect
            : _srcAspect > 0 ? _srcAspect
            : _srcW > 0 && _srcH > 0 ? (double)_srcW / _srcH : 0;
        return double.IsFinite(ar) && ar >= 0.35 && ar <= 4.2 ? ar : 0;
    }

    private static void GetWindowFrameDelta(IntPtr hWnd, out int ncW, out int ncH)
    {
        ncW = 0;
        ncH = 0;
        if (Win32Native.GetWindowRect(hWnd, out var wr) && Win32Native.GetClientRect(hWnd, out var cr))
        {
            ncW = Math.Max(0, (wr.Right - wr.Left) - (cr.Right - cr.Left));
            ncH = Math.Max(0, (wr.Bottom - wr.Top) - (cr.Bottom - cr.Top));
        }
    }

    private void FitWindowToVideo()
    {
        if (_rightOpen) return;
        if (_isFullscreen || _isMaximized || Win32Native.IsIconic(_mainHwnd)) return;
        if (!_hasMedia || string.IsNullOrEmpty(_currentPath)) return;

        double ar = GetCurrentVideoAspectRatio();
        if (ar <= 0) return;
        if (string.Equals(_currentPath, _lastFittedPath, StringComparison.OrdinalIgnoreCase) &&
            Math.Abs(ar - _lastFittedAspect) < 0.02)
            return;

        _lastFittedPath = _currentPath;
        _lastFittedAspect = ar;

        Win32Native.GetMonitorRects(_mainHwnd, out _, out var work);
        uint dpi = Win32Native.GetDpiForWindow(_mainHwnd);
        double scale = dpi > 0 ? dpi / 96.0 : 1.0;
        GetWindowFrameDelta(_mainHwnd, out int ncW, out int ncH);

        int minClientW = Math.Max(1, (int)Math.Round(WinMinW * scale) - ncW);
        int minClientH = Math.Max(1, (int)Math.Round(WinMinH * scale) - ncH);
        int maxClientW = Math.Max(minClientW, (work.Right - work.Left) - (int)Math.Round(48 * scale) - ncW);
        int maxClientH = Math.Max(minClientH, (work.Bottom - work.Top) - (int)Math.Round(48 * scale) - ncH);

        var curPos = AppWindow.Position;
        var curSz = AppWindow.Size;
        int curClientH = Math.Max(minClientH, curSz.Height - ncH);

        int targetClientH = Math.Clamp(curClientH, minClientH, maxClientH);
        int targetClientW = (int)Math.Round(targetClientH * ar);

        if (targetClientW > maxClientW)
        {
            targetClientW = maxClientW;
            targetClientH = (int)Math.Round(targetClientW / ar);
        }
        if (targetClientW < minClientW)
        {
            targetClientW = minClientW;
            targetClientH = (int)Math.Round(targetClientW / ar);
            if (targetClientH > maxClientH)
            {
                targetClientH = maxClientH;
                targetClientW = (int)Math.Round(targetClientH * ar);
            }
        }
        if (targetClientH < minClientH)
        {
            targetClientH = minClientH;
            targetClientW = (int)Math.Round(targetClientH * ar);
            if (targetClientW > maxClientW)
            {
                targetClientW = maxClientW;
                targetClientH = (int)Math.Round(targetClientW / ar);
            }
        }

        targetClientW = Math.Clamp(targetClientW, minClientW, maxClientW);
        targetClientH = Math.Clamp(targetClientH, minClientH, maxClientH);

        int targetW = targetClientW + ncW;
        int targetH = targetClientH + ncH;

        double cx = curPos.X + curSz.Width * 0.5;
        double cy = curPos.Y + curSz.Height * 0.5;
        int x = Math.Clamp((int)Math.Round(cx - targetW * 0.5), work.Left, Math.Max(work.Left, work.Right - targetW));
        int y = Math.Clamp((int)Math.Round(cy - targetH * 0.5), work.Top, Math.Max(work.Top, work.Bottom - targetH));

        AppWindow.MoveAndResize(new RectInt32(x, y, targetW, targetH));
        _lastNormalBounds = new RectInt32(x, y, targetW, targetH);
        _videoHost.SyncToOverlay(_mainHwnd, _isFullscreen);
    }

    // =========================================================================
    // File Opening, Directory Browser & Playlist Engine
    // =========================================================================

    private const string ThisPcSentinel = "::THIS_PC::";

    private static readonly HashSet<string> IgnoredBrowseDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Program Files", "Program Files (x86)", "ProgramData", "Recovery",
        "PerfLogs", "$Recycle.Bin", "System Volume Information", "MSOCache",
        "node_modules", ".git", ".hg", ".svn", ".vs", "bin", "obj", "AppData"
    };

    private static bool IsVideoFile(string path) => VideoExts.Contains(Path.GetExtension(path).TrimStart('.'));
    private static bool IsSubFile(string path) => SubExts.Contains(Path.GetExtension(path).TrimStart('.'));

    private static string? NormalizeDir(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return null;
        if (dir == ThisPcSentinel) return ThisPcSentinel;
        try
        {
            string full = Path.GetFullPath(dir);
            string? root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root) && string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                return full;
            return full.TrimEnd('\\', '/');
        }
        catch
        {
            return null;
        }
    }

    private bool IsBrowsingPlayingDir() =>
        _browseDir is not null &&
        _playingDir is not null &&
        string.Equals(_browseDir, _playingDir, StringComparison.OrdinalIgnoreCase);

    private bool IsViewingActivePlaylist() =>
        _browseDir is null || IsBrowsingPlayingDir();

    private static string? GetParentBrowseTarget(string? currentDir)
    {
        if (string.IsNullOrEmpty(currentDir) || currentDir == ThisPcSentinel) return null;
        try
        {
            var parent = Directory.GetParent(currentDir);
            return parent is not null ? NormalizeDir(parent.FullName) : ThisPcSentinel;
        }
        catch
        {
            return ThisPcSentinel;
        }
    }

    private static PlaylistItem CreatePlaylistItem(string filePath)
    {
        string full = Path.GetFullPath(filePath);
        long ticks = 0;
        double dur = 0;
        try
        {
            var fi = new FileInfo(full);
            if (fi.Exists)
            {
                ticks = fi.LastWriteTimeUtc.Ticks;
                dur = DurationProber.TryGetCached(full, fi.Length, ticks);
            }
        }
        catch { }

        return new PlaylistItem
        {
            Path = full,
            Name = Path.GetFileName(full),
            ModifiedTicks = ticks,
            Duration = dur
        };
    }

    private static List<PlaylistItem> ScanDirectoryVideos(string dir)
    {
        var items = new List<PlaylistItem>();
        try
        {
            var di = new DirectoryInfo(dir);
            if (!di.Exists) return items;
            foreach (var fi in di.EnumerateFiles())
            {
                if (!IsVideoFile(fi.Name)) continue;
                long ticks = fi.LastWriteTimeUtc.Ticks;
                double dur = DurationProber.TryGetCached(fi.FullName, fi.Length, ticks);
                items.Add(new PlaylistItem
                {
                    Path = fi.FullName,
                    Name = fi.Name,
                    ModifiedTicks = ticks,
                    Duration = dur
                });
                if (items.Count >= MaxFolderScan) break;
            }
        }
        catch { }
        return items;
    }

    private static List<PlaylistItem> CollectMediaItems(string[] inputPaths)
    {
        var results = new List<PlaylistItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddItem(PlaylistItem item)
        {
            if (results.Count >= MaxFolderScan) return;
            if (!IsVideoFile(item.Path) || !seen.Add(item.Path)) return;
            results.Add(item);
        }

        foreach (string raw in inputPaths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            try
            {
                if (Directory.Exists(raw))
                {
                    foreach (var it in ScanDirectoryVideos(raw)) TryAddItem(it);
                }
                else if (File.Exists(raw) && IsVideoFile(raw))
                {
                    TryAddItem(CreatePlaylistItem(raw));
                }
            }
            catch { }
        }
        return results;
    }

    private static List<PlaylistItem> ScanSiblingVideoItems(string filePath)
    {
        string resolved = Path.GetFullPath(filePath);
        string? dir = Path.GetDirectoryName(resolved);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return [CreatePlaylistItem(resolved)];

        var items = ScanDirectoryVideos(dir);
        if (!items.Any(f => string.Equals(f.Path, resolved, StringComparison.OrdinalIgnoreCase)))
        {
            items.Add(CreatePlaylistItem(resolved));
        }
        return items;
    }

    private int ComparePlaylistItems(PlaylistItem a, PlaylistItem b)
    {
        int cmp;
        switch (_sortMode)
        {
            case PlaylistSortMode.Modified:
                cmp = a.ModifiedTicks.CompareTo(b.ModifiedTicks);
                cmp = _sortAsc ? cmp : -cmp;
                break;

            case PlaylistSortMode.Duration:
                bool aHas = a.Duration > 0;
                bool bHas = b.Duration > 0;
                if (aHas != bHas) return aHas ? -1 : 1; // Unknown durations always stay at the bottom
                cmp = a.Duration.CompareTo(b.Duration);
                cmp = _sortAsc ? cmp : -cmp;
                break;

            default:
                cmp = Win32Native.StrCmpLogicalW(a.Name, b.Name);
                cmp = _sortAsc ? cmp : -cmp;
                return cmp;
        }
        return cmp != 0 ? cmp : Win32Native.StrCmpLogicalW(a.Name, b.Name);
    }

    private void SortPlaylistItems(List<PlaylistItem> list, string? keepCurrentPath = null)
    {
        list.Sort(ComparePlaylistItems);
        if (!string.IsNullOrEmpty(keepCurrentPath) && ReferenceEquals(list, _playlist))
        {
            int newIdx = _playlist.FindIndex(p => string.Equals(p.Path, keepCurrentPath, StringComparison.OrdinalIgnoreCase));
            if (newIdx >= 0)
            {
                _playlistIndex = newIdx;
                _focusedPlaylistIndex = newIdx;
            }
        }
    }

    private void OpenPaths(string[] inputPaths, bool append)
    {
        if (inputPaths.Length == 0) return;

        if (_hasMedia && inputPaths.Length == 1 && File.Exists(inputPaths[0]) && IsSubFile(inputPaths[0]))
        {
            _mpv.CommandAsync("sub-add", inputPaths[0], "select");
            ShowOsdText(T("toast.subLoaded"));
            return;
        }

        string? singleTarget = null;
        string? singleFolder = null;
        if (!append && inputPaths.Length == 1)
        {
            if (File.Exists(inputPaths[0]) && IsVideoFile(inputPaths[0]))
                singleTarget = Path.GetFullPath(inputPaths[0]);
            else if (Directory.Exists(inputPaths[0]))
                singleFolder = NormalizeDir(inputPaths[0]);
        }

        if (!append)
        {
            var items = singleTarget is not null ? ScanSiblingVideoItems(singleTarget) : CollectMediaItems(inputPaths);
            if (items.Count == 0) return;

            SortPlaylistItems(items);

            _playlist.Clear();
            _playlist.AddRange(items);

            // Determine directory browse context
            string? resolvedDir = singleTarget is not null
                ? NormalizeDir(Path.GetDirectoryName(singleTarget))
                : singleFolder;
            if (resolvedDir is null && items.Count > 0)
            {
                string? firstDir = NormalizeDir(Path.GetDirectoryName(items[0].Path));
                if (firstDir is not null &&
                    items.All(it => string.Equals(NormalizeDir(Path.GetDirectoryName(it.Path)), firstDir, StringComparison.OrdinalIgnoreCase)))
                {
                    resolvedDir = firstDir;
                }
            }

            _playingDir = resolvedDir;
            _browseDir = resolvedDir;
            _browseVideos.Clear();
            _browseFolders.Clear();

            int targetIdx = singleTarget is not null
                ? Math.Max(0, _playlist.FindIndex(f => string.Equals(f.Path, singleTarget, StringComparison.OrdinalIgnoreCase)))
                : 0;
            _focusedPlaylistIndex = targetIdx;
            ResetShuffleBag();
            LoadPlaylistItem(targetIdx);

            if (_browseDir is not null) StartBrowseFolderScanAsync(_browseDir);
            if (_showPlaylistDurations) PopulateDisplayedDurationsAsync();
        }
        else
        {
            var incoming = CollectMediaItems(inputPaths);
            if (incoming.Count == 0) return;

            var existing = new HashSet<string>(_playlist.Select(p => p.Path), StringComparer.OrdinalIgnoreCase);
            bool wasEmpty = !_hasMedia || _playlist.Count == 0;
            int added = 0;
            foreach (var it in incoming)
            {
                if (existing.Add(it.Path))
                {
                    _playlist.Add(it);
                    added++;
                }
            }
            if (added == 0) return;

            // Check if all items still belong to the same directory
            string? commonDir = NormalizeDir(Path.GetDirectoryName(_playlist[0].Path));
            bool singleDir = commonDir is not null &&
                _playlist.All(it => string.Equals(NormalizeDir(Path.GetDirectoryName(it.Path)), commonDir, StringComparison.OrdinalIgnoreCase));
            if (!singleDir)
            {
                bool wasViewingPlaying = IsViewingActivePlaylist();
                _playingDir = null;
                if (wasViewingPlaying)
                {
                    _browseDir = null;
                    _browseFolders.Clear();
                    _browseVideos.Clear();
                }
            }
            else if (_playingDir is null)
            {
                _playingDir = commonDir;
                _browseDir = commonDir;
                StartBrowseFolderScanAsync(commonDir!);
            }

            SortPlaylistItems(_playlist, keepCurrentPath: _hasMedia ? _currentPath : null);
            ResetShuffleBag();
            if (wasEmpty) LoadPlaylistItem(0);
            else RebuildPlaylistUi();
            if (_showPlaylistDurations) PopulateDisplayedDurationsAsync();
        }
    }

    private void NavigateBrowseDir(string targetDir, bool scrollToActive = false)
    {
        CloseSortPopover();
        string? normalized = NormalizeDir(targetDir);
        if (normalized is null) return;

        _browseDir = normalized;
        _browseFolders.Clear();
        _browseVideos.Clear();

        if (!scrollToActive)
        {
            PlaylistScroll.ChangeView(null, 0, null, disableAnimation: true);
        }

        if (_browseDir == ThisPcSentinel)
        {
            _browseScanId++; // cancel any pending subfolder scan
            try
            {
                foreach (var drv in DriveInfo.GetDrives())
                {
                    if (!drv.IsReady) continue;
                    string root = drv.RootDirectory.FullName;
                    string letter = root.TrimEnd('\\');
                    string vol = "";
                    try { vol = drv.VolumeLabel ?? ""; } catch { }
                    string label = string.IsNullOrWhiteSpace(vol)
                        ? $"{T("pl.localDisk")} ({letter})"
                        : $"{vol} ({letter})";
                    _browseFolders.Add(new BrowseFolderItem
                    {
                        Path = root,
                        Name = label,
                        IsDrive = true
                    });
                }
            }
            catch { }

            RebuildPlaylistUi();
            return;
        }

        if (!IsBrowsingPlayingDir())
        {
            var scanned = ScanDirectoryVideos(_browseDir);
            SortPlaylistItems(scanned);
            _browseVideos.AddRange(scanned);
        }

        RebuildPlaylistUi();
        if (scrollToActive && IsBrowsingPlayingDir())
        {
            ScrollActivePlaylistIntoView();
        }

        StartBrowseFolderScanAsync(_browseDir);
        if (_showPlaylistDurations) PopulateDisplayedDurationsAsync();
    }

    private void JumpBackToPlayingDir()
    {
        if (!_hasMedia) return;
        string? target = _playingDir ?? NormalizeDir(Path.GetDirectoryName(_currentPath));
        if (target is null) return;
        _playingDir = target;
        NavigateBrowseDir(target, scrollToActive: true);
    }

    private void PlayBrowsedVideo(int browseIdx)
    {
        if (browseIdx < 0 || browseIdx >= _browseVideos.Count || _browseDir is null) return;
        string clickedPath = _browseVideos[browseIdx].Path;

        _playlist.Clear();
        _playlist.AddRange(_browseVideos);
        _browseVideos.Clear();
        _playingDir = _browseDir;

        int targetIdx = Math.Max(0, _playlist.FindIndex(p => string.Equals(p.Path, clickedPath, StringComparison.OrdinalIgnoreCase)));
        _focusedPlaylistIndex = targetIdx;
        ResetShuffleBag();
        LoadPlaylistItem(targetIdx);
        if (_showPlaylistDurations) PopulateDisplayedDurationsAsync();
    }

    private void StartBrowseFolderScanAsync(string dir)
    {
        if (string.IsNullOrEmpty(dir) || dir == ThisPcSentinel) return;
        int scanId = ++_browseScanId;

        _ = Task.Run(() =>
        {
            var found = new List<BrowseFolderItem>();
            try
            {
                var rootDi = new DirectoryInfo(dir);
                if (!rootDi.Exists) return;

                var candidates = new List<DirectoryInfo>();
                foreach (var child in rootDi.EnumerateDirectories())
                {
                    if (scanId != _browseScanId) return;
                    if (ShouldSkipBrowseDirectory(child)) continue;
                    candidates.Add(child);
                }
                candidates.Sort((a, b) => Win32Native.StrCmpLogicalW(a.Name, b.Name));

                foreach (var child in candidates)
                {
                    if (scanId != _browseScanId) return;
                    if (DirectoryContainsVideoFast(child.FullName, scanId, maxDepth: 3, budgetMs: 45))
                    {
                        found.Add(new BrowseFolderItem
                        {
                            Path = NormalizeDir(child.FullName) ?? child.FullName,
                            Name = child.Name,
                            IsDrive = false
                        });
                    }
                }
            }
            catch { }

            if (scanId != _browseScanId) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (scanId != _browseScanId) return;
                if (!string.Equals(_browseDir, dir, StringComparison.OrdinalIgnoreCase)) return;
                _browseFolders.Clear();
                _browseFolders.AddRange(found);
                if (_rightOpen && _rightTab == RightPanelTab.Playlist)
                {
                    RebuildPlaylistUi();
                }
            });
        });
    }

    private static bool ShouldSkipBrowseDirectory(DirectoryInfo di)
    {
        try
        {
            var attr = di.Attributes;
            if ((attr & (System.IO.FileAttributes.Hidden | System.IO.FileAttributes.System | System.IO.FileAttributes.ReparsePoint)) != 0)
                return true;
            if (di.Name.StartsWith('.') || di.Name.StartsWith('$'))
                return true;
            return IgnoredBrowseDirs.Contains(di.Name);
        }
        catch
        {
            return true;
        }
    }

    private bool DirectoryContainsVideoFast(string rootPath, int scanId, int maxDepth, int budgetMs)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var queue = new Queue<(string path, int depth)>();
        queue.Enqueue((rootPath, 1));
        int visited = 0;

        while (queue.Count > 0)
        {
            if (scanId != _browseScanId) return false;
            if (sw.ElapsedMilliseconds > budgetMs || ++visited > 200) return false;

            var (cur, depth) = queue.Dequeue();
            try
            {
                foreach (string file in Directory.EnumerateFiles(cur))
                {
                    if (IsVideoFile(file)) return true;
                }

                if (depth < maxDepth)
                {
                    var di = new DirectoryInfo(cur);
                    foreach (var sub in di.EnumerateDirectories())
                    {
                        if (ShouldSkipBrowseDirectory(sub)) continue;
                        queue.Enqueue((sub.FullName, depth + 1));
                        if (queue.Count > 240) break;
                    }
                }
            }
            catch { /* skip inaccessible folders */ }
        }
        return false;
    }

    private void LoadPlaylistItem(int index)
    {
        if (index < 0 || index >= _playlist.Count) return;

        StopBoost();
        ClearFrameOsd();
        _stepPending.Clear();
        _stepGraceUntil = 0;
        _pendingSeekTarget = null;
        _queuedSeek = null;
        _scrubPos = null;
        _settleTarget = null;

        var item = _playlist[index];
        _playlistIndex = index;
        _focusedPlaylistIndex = index;
        _currentPath = item.Path;
        _currentFilename = item.Name;
        _hasMedia = true;

        string? playedDir = NormalizeDir(Path.GetDirectoryName(item.Path));
        if (!string.IsNullOrEmpty(playedDir) &&
            !string.Equals(_store.Window.LastOpenedDir, playedDir, StringComparison.OrdinalIgnoreCase))
        {
            _store.Window.LastOpenedDir = playedDir;
            _store.Save();
        }
        _isPaused = false;
        _eofReached = false;
        _timePos = 0;
        _duration = 0;
        _frameNumber = 0;
        _frameCount = 0;
        _fps = 0;
        _tracks.Clear();
        _aid = null;
        _sid = null;
        _srcAspect = 0;
        _srcOutAspect = 0;
        _srcW = 0;
        _srcH = 0;
        _lastFittedPath = "";
        _lastFittedAspect = 0;

        EmptyStatePanel.Opacity = 0;
        EmptyStatePanel.Visibility = Visibility.Collapsed;
        HomeSettingsBtn.Opacity = 0;
        HomeSettingsBtn.Visibility = Visibility.Collapsed;
        TitleText.Text = item.Name;
        _backdrop.SetHomeVisible(false);
        _backdrop.ReapplyDwmTransparency();
        _videoHost.SetActive(true, _mainHwnd, _isFullscreen);

        _mpv.SetPropertyString("video-crop", "");
        _mpv.SetPropertyDouble("speed", 1.0);
        _mpv.SetPropertyFlag("pause", false);
        _mpv.CommandAsync("loadfile", item.Path, "replace");

        // Defer second libmpv thumbnail engine init off the critical launch UI frame so double-clicking
        // a video shows the first frame & responds to messages immediately without a 300-800ms stall.
        _pendingThumbPath = item.Path;
        _thumbSyncTimer.Stop();
        _thumbSyncTimer.Start();

        UpdatePlayPauseUi();
        UpdateTimeDisplay();
        UpdateSleepPrevention();
        if (_rightOpen)
        {
            RebuildPlaylistUi();
            if (_rightTab == RightPanelTab.Playlist) ScrollActivePlaylistIntoView();
        }
        else UpdateNavButtonStates();

        ShowOsc(OscOpenPeekMs);
        PeekTitleBar(TitleOpenPeekMs);
        RefreshFullscreenCursorPolicy();
        SyncBackdropMasks(force: true);
    }

    private void ReturnToEmptyState()
    {
        StopBoost();
        ClearFrameOsd();
        _stepPending.Clear();
        _hasMedia = false;
        _currentPath = "";
        _currentFilename = "";
        _isPaused = true;
        _eofReached = false;
        _timePos = 0;
        _duration = 0;
        _frameNumber = 0;
        _frameCount = 0;
        _fps = 0;
        _tracks.Clear();
        _aid = null;
        _sid = null;
        _playlistIndex = -1;
        _focusedPlaylistIndex = -1;
        _playingDir = null;
        _browseDir = null;
        _browseFolders.Clear();
        _browseVideos.Clear();
        _browseScanId++;
        _lastFittedPath = "";
        _lastFittedAspect = 0;

        _mpv.CommandAsync("stop");
        _thumbSyncTimer.Stop();
        _pendingThumbPath = null;
        _thumbs.SyncFile(null);
        _videoHost.SetActive(false, _mainHwnd, _isFullscreen);
        _backdrop.SetHomeVisible(true);

        HideOsc(immediate: true);
        CloseContextMenu(immediate: true);
        if (_rightOpen) SetRightOpen(false);
        TitleText.Text = "Plain Frame";
        EmptyStatePanel.Visibility = Visibility.Visible;
        EmptyStatePanel.Opacity = Math.Clamp(1.0 - _animSettings.Current, 0.0, 1.0);
        EmptyStatePanel.IsHitTestVisible = !_settingsOpen;
        HomeSettingsBtn.Visibility = Visibility.Visible;
        HomeSettingsBtn.Opacity = Math.Clamp(1.0 - _animSettings.Current, 0.0, 1.0);
        HomeSettingsBtn.IsHitTestVisible = !_settingsOpen && !_rightOpen;
        UpdateHomeLastDirUi();
        UpdateAdaptiveHomeCentering();
        UpdateTitleBarVisibility(immediate: true);
        RefreshFullscreenCursorPolicy();
        UpdateSleepPrevention();
        SyncBackdropMasks(force: true);
    }

    private void ResetShuffleBag()
    {
        _shuffleBag.Clear();
        for (int i = 0; i < _playlist.Count; i++)
        {
            if (i != _playlistIndex) _shuffleBag.Add(i);
        }
        _shuffleHistory.Clear();
        if (_playlistIndex >= 0) _shuffleHistory.Add(_playlistIndex);
    }

    private int NextPlaylistIndex(bool autoAdvance)
    {
        int len = _playlist.Count;
        if (len == 0) return -1;
        if (autoAdvance && _repeatMode == RepeatMode.One) return _playlistIndex;

        if (_shuffle)
        {
            if (_shuffleBag.Count == 0)
            {
                if (_repeatMode == RepeatMode.All || !autoAdvance)
                {
                    for (int i = 0; i < len; i++) if (i != _playlistIndex) _shuffleBag.Add(i);
                }
                else return -1;
            }
            if (_shuffleBag.Count == 0) return _playlistIndex;
            int pick = Random.Shared.Next(_shuffleBag.Count);
            int idx = _shuffleBag[pick];
            _shuffleBag.RemoveAt(pick);
            _shuffleHistory.Add(idx);
            return idx;
        }

        int next = _playlistIndex + 1;
        if (next < len) return next;
        return _repeatMode == RepeatMode.All ? 0 : -1;
    }

    private int PrevPlaylistIndex()
    {
        int len = _playlist.Count;
        if (len == 0) return -1;
        if (_shuffle && _shuffleHistory.Count > 1)
        {
            _shuffleHistory.RemoveAt(_shuffleHistory.Count - 1);
            return _shuffleHistory[^1];
        }
        int prev = _playlistIndex - 1;
        if (prev >= 0) return prev;
        return _repeatMode == RepeatMode.All ? len - 1 : 0;
    }

    private void PlayNext()
    {
        int idx = NextPlaylistIndex(autoAdvance: false);
        if (idx >= 0) LoadPlaylistItem(idx);
    }

    private void PlayPrevious()
    {
        int idx = PrevPlaylistIndex();
        if (idx >= 0) LoadPlaylistItem(idx);
    }

    private void CycleRepeatMode()
    {
        _repeatMode = _repeatMode switch
        {
            RepeatMode.Off => RepeatMode.All,
            RepeatMode.All => RepeatMode.One,
            _ => RepeatMode.Off
        };
        _store.SetRepeatMode(_repeatMode);
        UpdateRepeatShuffleUi();
    }

    private void ToggleShuffle()
    {
        _shuffle = !_shuffle;
        ResetShuffleBag();
        UpdateRepeatShuffleUi();
    }

    private void SetPlaylistSortMode(PlaylistSortMode mode)
    {
        if (_sortMode == mode)
        {
            _sortAsc = !_sortAsc;
        }
        else
        {
            _sortMode = mode;
            _sortAsc = mode == PlaylistSortMode.Name;
            if (mode == PlaylistSortMode.Duration)
            {
                _showPlaylistDurations = true;
            }
        }

        if (_playlist.Count > 1)
        {
            SortPlaylistItems(_playlist, keepCurrentPath: _hasMedia ? _currentPath : null);
            ResetShuffleBag();
        }
        if (_browseVideos.Count > 1)
        {
            SortPlaylistItems(_browseVideos);
        }

        UpdateRepeatShuffleUi();
        UpdateSortPopoverUi();
        if (_rightOpen && _rightTab == RightPanelTab.Playlist)
        {
            RebuildPlaylistUi();
        }

        if (_showPlaylistDurations)
        {
            PopulateDisplayedDurationsAsync();
        }
    }

    private void PopulateDisplayedDurationsAsync()
    {
        if (!_showPlaylistDurations) return;
        bool viewingActive = IsViewingActivePlaylist();
        var list = viewingActive ? _playlist : _browseVideos;
        if (list.Count == 0) return;

        string? capturedBrowseDir = _browseDir;
        int probeId = ++_durationProbeId;
        var snapshot = list.Select(it => (it.Path, it.Duration)).ToList();

        _ = Task.Run(() =>
        {
            var updates = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var (path, existing) in snapshot)
            {
                if (probeId != _durationProbeId) return;
                if (existing > 0) continue;
                double d = DurationProber.Probe(path);
                if (d > 0) updates[path] = d;
            }

            if (updates.Count == 0 || probeId != _durationProbeId) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (probeId != _durationProbeId) return;

                bool playlistUpdated = false;
                foreach (var it in _playlist)
                {
                    if (updates.TryGetValue(it.Path, out double d) && it.Duration <= 0)
                    {
                        it.Duration = d;
                        playlistUpdated = true;
                    }
                }

                bool browseUpdated = false;
                if (string.Equals(_browseDir, capturedBrowseDir, StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var it in _browseVideos)
                    {
                        if (updates.TryGetValue(it.Path, out double d) && it.Duration <= 0)
                        {
                            it.Duration = d;
                            browseUpdated = true;
                        }
                    }
                }

                if (_sortMode == PlaylistSortMode.Duration)
                {
                    if (playlistUpdated)
                    {
                        SortPlaylistItems(_playlist, keepCurrentPath: _hasMedia ? _currentPath : null);
                        ResetShuffleBag();
                    }
                    if (browseUpdated)
                    {
                        SortPlaylistItems(_browseVideos);
                    }
                }

                if ((playlistUpdated || browseUpdated) && _rightOpen && _rightTab == RightPanelTab.Playlist && _showPlaylistDurations)
                {
                    RebuildPlaylistUi();
                }
            });
        });
    }

    private void RemovePlaylistIndex(int idx, bool showOsd = false)
    {
        if (idx < 0 || idx >= _playlist.Count) return;
        string removedName = _playlist[idx].Name;
        bool removingCurrent = idx == _playlistIndex;
        _playlist.RemoveAt(idx);

        if (_playlist.Count == 0)
        {
            ReturnToEmptyState();
            if (showOsd) ShowOsdText(T("toast.removed", ("name", removedName)), 1400);
            return;
        }
        if (removingCurrent)
        {
            int nextIdx = Math.Min(idx, _playlist.Count - 1);
            ResetShuffleBag();
            LoadPlaylistItem(nextIdx);
        }
        else
        {
            if (idx < _playlistIndex) _playlistIndex--;
            _focusedPlaylistIndex = Math.Clamp(_focusedPlaylistIndex, 0, _playlist.Count - 1);
            ResetShuffleBag();
            RebuildPlaylistUi();
        }

        if (showOsd) ShowOsdText(T("toast.removed", ("name", removedName)), 1400);
    }

    private async Task TrashPlaylistIndexAsync(int idx)
    {
        if (_trashingInProgress || idx < 0 || idx >= _playlist.Count) return;
        _trashingInProgress = true;
        var target = _playlist[idx];
        bool wasCurrent = idx == _playlistIndex;

        try
        {
            _playlist.RemoveAt(idx);
            if (wasCurrent)
            {
                _thumbs.SyncFile(null);
                _mpv.Command("stop");
                if (_playlist.Count == 0)
                {
                    ReturnToEmptyState();
                }
                else
                {
                    int nextIdx = Math.Min(idx, _playlist.Count - 1);
                    ResetShuffleBag();
                    LoadPlaylistItem(nextIdx);
                }
            }
            else
            {
                if (idx < _playlistIndex) _playlistIndex--;
                _focusedPlaylistIndex = Math.Clamp(_focusedPlaylistIndex, 0, _playlist.Count - 1);
                ResetShuffleBag();
                RebuildPlaylistUi();
            }

            int[] delays = wasCurrent ? [120, 180, 260, 360, 500] : [0, 150, 300];
            bool trashed = false;
            foreach (int d in delays)
            {
                if (d > 0) await Task.Delay(d);
                if (!File.Exists(target.Path)) { trashed = true; break; }
                if (await Task.Run(() => Win32Native.MoveToRecycleBin(target.Path))) { trashed = true; break; }
            }

            ShowOsdText(T(trashed ? "toast.trashed" : "toast.trashFailed", ("name", target.Name)), 2000);
        }
        finally
        {
            _trashingInProgress = false;
        }
    }

    // =========================================================================
    // Playback Controls: Pause, Seek, Boost, Frame Step, Volume, Tracks, Screenshot
    // =========================================================================

    private void TogglePause()
    {
        if (!_hasMedia || !_mpv.IsInitialized) return;
        if (_eofReached && _isPaused)
        {
            _stepPending.Clear();
            _stepGraceUntil = 0;
            ClearFrameOsd();
            _eofReached = false;
            _isPaused = false;
            _mpv.CommandAsync("seek", "0", "absolute");
            _mpv.SetPropertyFlag("pause", false);
            ScheduleOscHide();
            UpdatePlayPauseUi();
            UpdateSleepPrevention();
            ShowOsdText(T("toast.playing"), 900);
            return;
        }
        bool next = !_isPaused;
        if (!next)
        {
            _stepPending.Clear();
            _stepGraceUntil = 0;
            ClearFrameOsd();
        }
        _isPaused = next;
        _mpv.SetPropertyFlag("pause", next);
        UpdatePlayPauseUi();
        UpdateSleepPrevention();
        ShowOsdText(T(next ? "toast.paused" : "toast.playing"), 900);
    }

    private void UpdateSleepPrevention(bool forceDisable = false)
    {
        bool shouldPrevent = !forceDisable && _hasMedia && !_isPaused && !_eofReached;
        if (_sleepPrevented == shouldPrevent) return;
        _sleepPrevented = shouldPrevent;
        Win32Native.SetThreadExecutionState(shouldPrevent
            ? Win32Native.ES_CONTINUOUS | Win32Native.ES_DISPLAY_REQUIRED | Win32Native.ES_SYSTEM_REQUIRED
            : Win32Native.ES_CONTINUOUS);
    }

    private void UpdatePlayPauseUi()
    {
        PlayGlyph.Visibility = _isPaused ? Visibility.Visible : Visibility.Collapsed;
        PauseGlyph.Visibility = _isPaused ? Visibility.Collapsed : Visibility.Visible;
        ToolTipService.SetToolTip(PlayPauseBtn, T(_isPaused ? "osc.play" : "osc.pause"));
    }

    private void SeekAbsolute(double sec, bool fast)
    {
        if (!_hasMedia || !double.IsFinite(sec)) return;
        _eofReached = false;
        double maxSec = _duration > 0.5 ? _duration - 0.1 : Math.Max(0, _duration);
        double target = Math.Max(0, maxSec > 0 ? Math.Min(maxSec, sec) : sec);
        _pendingSeekTarget = target;
        _pendingSeekUntil = Environment.TickCount64 + 2500;
        _timePos = target;
        UpdateTimeDisplay();
        _queuedSeek = (target, fast);
        _ = DrainSeekQueueAsync();
    }

    private async Task DrainSeekQueueAsync()
    {
        if (_seekInFlight) return;
        _seekInFlight = true;
        try
        {
            while (_queuedSeek.HasValue && _hasMedia && _mpv.IsInitialized)
            {
                var req = _queuedSeek.Value;
                _queuedSeek = null;
                string secStr = req.target.ToString("F3", CultureInfo.InvariantCulture);
                string mode = req.fast ? "absolute+keyframes" : "absolute";
                await Task.Run(() =>
                {
                    int rc = _mpv.Command("seek", secStr, mode);
                    if (rc < 0 && !req.fast)
                        _mpv.Command("seek", secStr, "absolute+keyframes");
                });
            }
        }
        finally
        {
            _seekInFlight = false;
        }
    }

    private void SeekBy(double delta, bool showHint)
    {
        if (!_hasMedia) return;
        _eofReached = false;
        _mpv.CommandAsync("seek", delta.ToString("F3", CultureInfo.InvariantCulture), "relative");
        if (showHint)
        {
            long now = Environment.TickCount64;
            bool sameDir = now < _seekAccUntil && Math.Sign(delta) == Math.Sign(_seekAccDelta);
            _seekAccDelta = sameDir ? _seekAccDelta + (int)Math.Round(delta) : (int)Math.Round(delta);
            _seekAccUntil = now + 1000;
            ShowOsdText(T(_seekAccDelta >= 0 ? "toast.seekFwd" : "toast.seekBack", ("n", Math.Abs(_seekAccDelta))), 1000);
        }
    }

    private void StartBoost(bool forward)
    {
        if (!_hasMedia || !_mpv.IsInitialized) return;
        if (_boostActive) StopBoost();

        _boostActive = true;
        _boostForward = forward;
        int myRun = ++_boostRunId;
        _boostSavedSpeed = _speed > 0 ? _speed : 1.0;
        _boostSavedPause = _isPaused;

        double cfgRate = Math.Max(1.25, _store.Settings.LongPressSpeed);
        if (forward)
        {
            double rate = _boostSavedSpeed >= cfgRate - 0.05 ? Math.Min(8.0, Math.Round(_boostSavedSpeed * 2, 2)) : cfgRate;
            _stepPending.Clear();
            _stepGraceUntil = 0;
            if (_eofReached)
            {
                _eofReached = false;
                _mpv.CommandAsync("seek", "0", "absolute");
            }
            _mpv.SetPropertyDouble("speed", rate);
            if (_boostSavedPause)
            {
                _isPaused = false;
                _mpv.SetPropertyFlag("pause", false);
                UpdatePlayPauseUi();
            }
            ShowBoostOsd(forward: true, rate);
            return;
        }

        _mpv.SetPropertyFlag("pause", true);
        ShowBoostOsd(forward: false, cfgRate);
        const int targetStepMs = 95;
        double stepSec = targetStepMs / 1000.0 * cfgRate;

        _ = Task.Run(async () =>
        {
            while (_boostActive && !_boostForward && _boostRunId == myRun && _hasMedia && _mpv.IsInitialized)
            {
                if (_timePos <= 0.05)
                {
                    _mpv.Command("seek", "0", "absolute");
                    break;
                }
                long t0 = Environment.TickCount64;
                _mpv.Command("seek", (-stepSec).ToString("F3", CultureInfo.InvariantCulture), "relative+exact");
                if (!_boostActive || _boostRunId != myRun) break;
                int wait = Math.Max(16, targetStepMs - (int)(Environment.TickCount64 - t0));
                await Task.Delay(wait);
            }
        });
    }

    private void StopBoost()
    {
        if (!_boostActive) return;
        bool wasFwd = _boostForward;
        _boostActive = false;
        _boostRunId++;

        if (wasFwd)
        {
            _mpv.SetPropertyDouble("speed", _boostSavedSpeed);
            if (_boostSavedPause) _mpv.SetPropertyFlag("pause", true);
        }
        else
        {
            _mpv.SetPropertyFlag("pause", _boostSavedPause);
        }
        if (!_frameOsdActive) HideOsdBadgeAnimated();
    }

    private void EnqueueFrameStep(bool forward)
    {
        if (!_hasMedia || !_mpv.IsInitialized) return;
        if (!forward) _eofReached = false;
        if (!_isPaused)
        {
            _isPaused = true;
            UpdatePlayPauseUi();
        }
        _stepGraceUntil = Math.Max(_stepGraceUntil, Environment.TickCount64 + 1000);
        ShowFrameOsd();
        if (_stepPending.Count < 3) _stepPending.Enqueue(forward);
        _ = DrainFrameStepsAsync();
    }

    private async Task DrainFrameStepsAsync()
    {
        if (_stepInFlight) return;
        _stepInFlight = true;
        try
        {
            while (_stepPending.Count > 0 && _hasMedia && _mpv.IsInitialized && _isPaused)
            {
                bool fwd = _stepPending.Dequeue();
                _stepGraceUntil = Math.Max(_stepGraceUntil, Environment.TickCount64 + 1000);
                if (!fwd) _eofReached = false;

                await Task.Run(async () =>
                {
                    _mpv.Command(fwd ? "frame-step" : "frame-back-step");
                    await Task.Delay(18);
                    for (int i = 0; i < 30; i++)
                    {
                        if (!_isPaused) break;
                        bool paused = _mpv.GetPropertyFlag("pause") ?? true;
                        bool seeking = _mpv.GetPropertyFlag("seeking") ?? false;
                        if (paused && !seeking) break;
                        await Task.Delay(15);
                    }
                    double? pos = _mpv.GetPropertyDouble("time-pos");
                    long? fnum = _mpv.GetPropertyLong("estimated-frame-number");
                    long? fcnt = _mpv.GetPropertyLong("estimated-frame-count");
                    double? fps = _fps <= 0 ? _mpv.GetPropertyDouble("container-fps") : null;

                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (pos.HasValue) _timePos = pos.Value;
                        if (fnum.HasValue) _frameNumber = fnum.Value;
                        if (fcnt.HasValue && fcnt.Value > 0) _frameCount = fcnt.Value;
                        if (fps.HasValue && fps.Value > 0) _fps = fps.Value;
                        _stepGraceUntil = Environment.TickCount64 + 900;
                        UpdateTimeDisplay();
                        if (_isPaused) ShowFrameOsd();
                    });
                });
            }
        }
        finally
        {
            _stepInFlight = false;
        }
    }

    private void SetSpeed(double rate, bool showHint)
    {
        if (!_hasMedia) return;
        double clamped = Math.Clamp(rate, 0.25, 8.0);
        _mpv.SetPropertyDouble("speed", clamped);
        if (showHint) ShowOsdText(T("toast.speed", ("v", $"{clamped:0.##}")), 1100);
    }

    private void SetVolume(int vol)
    {
        _volume = Math.Clamp(vol, 0, 100);
        _mpv.SetPropertyDouble("volume", _volume);
        if (_volume > 0 && _mute)
        {
            _mute = false;
            _mpv.SetPropertyFlag("mute", false);
        }
        UpdateVolumeUi(showNum: true);
    }

    private void VolumeBy(int delta)
    {
        int next = Math.Clamp(_volume + delta, 0, 100);
        SetVolume(next);
        if (_hasMedia)
        {
            ShowOsdText(_mute && next == 0 ? T("toast.muted") : T("toast.volume", ("v", next)), 1000);
        }
    }

    private void ToggleMute(bool showHint)
    {
        _mute = !_mute;
        _mpv.SetPropertyFlag("mute", _mute);
        UpdateVolumeUi(showNum: true);
        if (showHint && _hasMedia)
        {
            ShowOsdText(_mute ? T("toast.muted") : T("toast.volume", ("v", _volume)), 1000);
        }
    }

    private void UpdateVolumeUi(bool showNum = false)
    {
        bool muted = _mute || _volume == 0;
        VolWave1.Visibility = muted ? Visibility.Collapsed : Visibility.Visible;
        VolWave2.Visibility = muted ? Visibility.Collapsed : Visibility.Visible;
        VolMuteX.Visibility = muted ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(MuteBtn, T(_mute ? "osc.unmute" : "osc.mute"));

        double val = muted ? 0 : _volume;
        double trackW = VolumeWrap.Width;
        double fillW = trackW * (val / 100.0);
        VolumeFill.Width = fillW;
        VolumeThumb.Margin = new Thickness(Math.Clamp(fillW - 5, 0, trackW - 10), 0, 0, 0);
        VolNumText.Text = ((int)Math.Round(val)).ToString(CultureInfo.InvariantCulture);

        if (showNum)
        {
            VolNumText.Opacity = 1;
            _volNumTimer.Stop();
            _volNumTimer.Start();
        }
    }

    private void SetAudioTrack(int id) => _mpv.SetPropertyLong("aid", id);
    private void SetSubTrack(int? id)
    {
        if (id.HasValue) _mpv.SetPropertyLong("sid", id.Value);
        else _mpv.SetPropertyString("sid", "no");
    }

    private void SetAudioDelay(double sec)
    {
        _audioDelay = Math.Round(sec, 3);
        _mpv.SetPropertyDouble("audio-delay", _audioDelay);
        UpdateAdjustUi();
    }

    private void SetSubDelay(double sec)
    {
        _subDelay = Math.Round(sec, 3);
        _mpv.SetPropertyDouble("sub-delay", _subDelay);
        UpdateAdjustUi();
    }

    private void SetSubPos(int pos)
    {
        _subPos = Math.Clamp(pos, 0, 150);
        _mpv.SetPropertyDouble("sub-pos", _subPos);
        UpdateAdjustUi();
    }

    private void SetSubScale(double scale)
    {
        _subScale = Math.Round(Math.Clamp(scale, 0.2, 3.0), 2);
        _mpv.SetPropertyDouble("sub-scale", _subScale);
        UpdateAdjustUi();
    }

    private void SetSubBrightness(int pct)
    {
        _subBrightness = Math.Clamp(pct, 20, 100);
        byte ch = (byte)Math.Round(_subBrightness / 100.0 * 255.0);
        _mpv.SetPropertyString("sub-color", $"#{ch:X2}{ch:X2}{ch:X2}");
        UpdateAdjustUi();
    }

    private async Task TakeScreenshotAsync()
    {
        if (!_hasMedia || !_mpv.IsInitialized) return;
        try
        {
            string dir = _store.ResolveScreenshotDir();
            Directory.CreateDirectory(dir);
            string rawBase = Path.GetFileNameWithoutExtension(_currentFilename);
            foreach (char c in Path.GetInvalidFileNameChars()) rawBase = rawBase.Replace(c, '_');
            string stamp = FormatClock(_timePos).Replace(':', '-');
            string outPath = Path.Combine(dir, $"{rawBase}_{stamp}_{Environment.TickCount64 % 10000}.png");

            int rc = await Task.Run(() => _mpv.Command("screenshot-to-file", outPath, "subtitles"));
            if (rc < 0)
            {
                ShowOsdText(T("toast.screenshotFailed"), 1600);
                return;
            }

            try
            {
                if (!File.Exists(outPath)) await Task.Delay(50);
                if (File.Exists(outPath))
                {
                    var sf = await StorageFile.GetFileFromPathAsync(outPath);
                    var pkg = new DataPackage();
                    pkg.SetBitmap(RandomAccessStreamReference.CreateFromFile(sf));
                    Clipboard.SetContent(pkg);
                }
            }
            catch { /* best-effort clipboard write */ }

            ShowOsdText(T("toast.screenshotSaved"), 1500);
        }
        catch
        {
            ShowOsdText(T("toast.screenshotFailed"), 1600);
        }
    }

    // =========================================================================
    // Custom Precision Seekbar & Volume Bar Pointer Interaction
    // =========================================================================

    private double SeekTimeAt(double x)
    {
        double w = SeekWrap.ActualWidth;
        if (w <= 0 || _duration <= 0) return 0;
        return Math.Clamp(x / w, 0, 1) * _duration;
    }

    private void SeekWrap_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateTimeDisplay(force: true);

    private void SeekWrap_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _animSeekHover.AnimateTo(1.0, 120, easeOut: true);
        EnsureMotionLoop();
    }

    private void SeekWrap_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_pointerScrubbing)
        {
            _animSeekHover.AnimateTo(0.0, 140, easeOut: false);
            EnsureMotionLoop();
            _thumbs.Hide();
        }
    }

    private void SeekWrap_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(SeekWrap);
        if (!pt.Properties.IsLeftButtonPressed || _duration <= 0) return;

        _pointerScrubbing = true;
        _didDragSeek = false;
        _seekDownX = pt.Position.X;
        _settleTarget = null;
        _oscScrubbing = true;
        _oscHideTimer.Stop();
        _thumbs.Hide();
        SeekWrap.CapturePointer(e.Pointer);

        double target = SeekTimeAt(pt.Position.X);
        _scrubPos = target;
        _lastSeekSentTicks = Environment.TickCount64;
        UpdateTimeDisplay();
        SeekAbsolute(target, fast: false);
        e.Handled = true;
    }

    private void SeekWrap_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(SeekWrap);
        if (_pointerScrubbing)
        {
            _thumbs.Hide();
            if (!_didDragSeek && Math.Abs(pt.Position.X - _seekDownX) < 3) return;
            _didDragSeek = true;
            double target = SeekTimeAt(pt.Position.X);
            _scrubPos = target;
            UpdateTimeDisplay();

            long now = Environment.TickCount64;
            if (now - _lastSeekSentTicks >= ScrubThrottleMs)
            {
                _lastSeekSentTicks = now;
                SeekAbsolute(target, fast: true);
            }
            e.Handled = true;
            return;
        }

        if (_duration <= 0 || !_hasMedia) return;
        if (_pendingThumbPath is not null) FlushPendingThumbSync();
        double hoverT = SeekTimeAt(pt.Position.X);
        double scale = GetEffectiveDpiScale();
        var rootPt = SeekWrap.TransformToVisual(RootGrid).TransformPoint(new Point(pt.Position.X, 0));
        var oscPt = OscCapsule.TransformToVisual(RootGrid).TransformPoint(new Point(0, 0));

        var scr = new Win32Native.POINT
        {
            X = (int)Math.Round(rootPt.X * scale),
            Y = (int)Math.Round(oscPt.Y * scale)
        };
        Win32Native.ClientToScreen(_mainHwnd, ref scr);
        _thumbs.Seek(hoverT, scr.X, scr.Y, _mainHwnd, _isFullscreen);
    }

    private void SeekWrap_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_pointerScrubbing) return;
        bool dragged = _didDragSeek;
        _pointerScrubbing = false;
        _didDragSeek = false;
        _oscScrubbing = false;
        SeekWrap.ReleasePointerCapture(e.Pointer);

        var pt = e.GetCurrentPoint(SeekWrap);
        double target = SeekTimeAt(pt.Position.X);
        _scrubPos = target;
        _settleTarget = target;
        _settleUntil = Environment.TickCount64 + 1500;
        UpdateTimeDisplay();
        if (dragged) SeekAbsolute(target, fast: false);
        if (pt.Position.X < 0 || pt.Position.X > SeekWrap.ActualWidth ||
            pt.Position.Y < 0 || pt.Position.Y > SeekWrap.ActualHeight)
        {
            _animSeekHover.AnimateTo(0.0, 140, easeOut: false);
            EnsureMotionLoop();
        }
        ScheduleOscHide();
        RefreshFullscreenCursorPolicy();
        e.Handled = true;
    }

    private void VolumeWrap_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _animVolHover.AnimateTo(1.0, 120, easeOut: true);
        EnsureMotionLoop();
    }

    private void VolumeWrap_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!_volumeDragging)
        {
            _animVolHover.AnimateTo(0.0, 130, easeOut: false);
            EnsureMotionLoop();
        }
    }

    private void VolumeWrap_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(VolumeWrap);
        if (!pt.Properties.IsLeftButtonPressed) return;
        _volumeDragging = true;
        _oscScrubbing = true;
        _oscHideTimer.Stop();
        VolumeWrap.CapturePointer(e.Pointer);
        _animVolHover.AnimateTo(1.0, 100, easeOut: true);
        EnsureMotionLoop();
        SetVolume((int)Math.Round(Math.Clamp(pt.Position.X / VolumeWrap.Width, 0, 1) * 100));
        e.Handled = true;
    }

    private void VolumeWrap_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_volumeDragging) return;
        var pt = e.GetCurrentPoint(VolumeWrap);
        SetVolume((int)Math.Round(Math.Clamp(pt.Position.X / VolumeWrap.Width, 0, 1) * 100));
        e.Handled = true;
    }

    private void VolumeWrap_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_volumeDragging) return;
        _volumeDragging = false;
        _oscScrubbing = false;
        VolumeWrap.ReleasePointerCapture(e.Pointer);
        var pt = e.GetCurrentPoint(VolumeWrap).Position;
        if (pt.X < 0 || pt.X > VolumeWrap.Width || pt.Y < 0 || pt.Y > VolumeWrap.ActualHeight)
        {
            _animVolHover.AnimateTo(0.0, 130, easeOut: false);
            EnsureMotionLoop();
        }
        ScheduleOscHide();
        RefreshFullscreenCursorPolicy();
        e.Handled = true;
    }

    // =========================================================================
    // Time Formatting & OSD Rendering
    // =========================================================================

    private double _lastSeekFillW = -1;
    private double _lastSeekThumbX = -1;

    private void UpdateTimeDisplay(bool force = false)
    {
        if (!force && OscHost.Visibility != Visibility.Visible) return;

        double dur = Math.Max(0, _duration);
        double livePos = dur > 0 ? Math.Clamp(_timePos, 0, dur) : Math.Max(0, _timePos);
        double disp = _scrubPos ?? livePos;

        long curFrame = _scrubPos.HasValue && _fps > 0
            ? (long)Math.Floor(_scrubPos.Value * _fps)
            : _frameNumber > 0 ? _frameNumber : _fps > 0 ? (long)Math.Floor(livePos * _fps) : 0;
        long totalFrames = _frameCount > 0 ? _frameCount : _fps > 0 && dur > 0 ? (long)Math.Floor(dur * _fps) : 0;

        string curStr = _timeFormat switch
        {
            TimeFormat.Timecode => FormatTimecode(curFrame, _fps),
            TimeFormat.Frame => curFrame.ToString(CultureInfo.InvariantCulture),
            _ => FormatClock(disp)
        };
        if (!string.Equals(CurTimeText.Text, curStr, StringComparison.Ordinal))
        {
            CurTimeText.Text = curStr;
        }

        string durStr = _timeFormat switch
        {
            TimeFormat.Timecode => FormatTimecode(totalFrames, _fps),
            TimeFormat.Frame => totalFrames.ToString(CultureInfo.InvariantCulture),
            _ => FormatClock(dur)
        };
        if (!string.Equals(DurTimeText.Text, durStr, StringComparison.Ordinal))
        {
            DurTimeText.Text = durStr;
        }

        double w = SeekWrap.ActualWidth;
        if (w > 0)
        {
            double scale = GetEffectiveDpiScale();
            double step = 0.5 / scale;
            double frac = dur > 0 ? Math.Clamp(disp / dur, 0, 1) : 0;
            double fillW = Math.Round(w * frac * scale) / scale;
            if (force || Math.Abs(fillW - _lastSeekFillW) >= step)
            {
                _lastSeekFillW = fillW;
                SeekFill.Width = fillW;
            }
            double thumbX = Math.Round(Math.Clamp(fillW - 5.5, 0, Math.Max(0, w - 11)) * scale) / scale;
            if (force || Math.Abs(thumbX - _lastSeekThumbX) >= step)
            {
                _lastSeekThumbX = thumbX;
                SeekThumb.Margin = new Thickness(thumbX, 0, 0, 0);
            }
        }
    }

    private static string FormatClock(double sec)
    {
        if (!double.IsFinite(sec) || sec < 0) sec = 0;
        var ts = TimeSpan.FromSeconds(sec);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes:D2}:{ts.Seconds:D2}";
    }

    private static string FormatTimecode(long frame, double fps)
    {
        if (frame < 0) frame = 0;
        int rate = fps > 1 ? Math.Max(1, (int)Math.Round(fps)) : 24;
        long f = frame % rate;
        long totalSec = frame / rate;
        long s = totalSec % 60;
        long m = (totalSec / 60) % 60;
        long h = totalSec / 3600;
        return $"{h:D2}:{m:D2}:{s:D2}:{f:D2}";
    }

    private void ShowOsdBadgeAnimated()
    {
        OsdBadge.Visibility = Visibility.Visible;
        _animOsd.AnimateTo(1.0, 130, easeOut: true);
        EnsureMotionLoop();
    }

    private void HideOsdBadgeAnimated()
    {
        if (OsdBadge.Visibility != Visibility.Visible) return;
        _animOsd.AnimateTo(0.0, 165, easeOut: false);
        EnsureMotionLoop();
    }

    private void SetOsdLabel(string text)
    {
        OsdText.Text = text;
        OsdShadowText.Text = text;
    }

    private void ShowOsdText(string text, int durationMs = 1400)
    {
        if (string.IsNullOrEmpty(text)) return;
        ClearFrameOsd();
        _osdTimer.Stop();
        SetOsdLabel(text);
        ShowOsdBadgeAnimated();
        if (durationMs > 0)
        {
            _osdTimer.Interval = TimeSpan.FromMilliseconds(durationMs);
            _osdTimer.Start();
        }
    }

    private void ShowBoostOsd(bool forward, double rate)
    {
        ClearFrameOsd();
        _osdTimer.Stop();
        SetOsdLabel($"{(forward ? "»" : "«")} {rate:0.##}×");
        ShowOsdBadgeAnimated();
    }

    private void ShowFrameOsd()
    {
        _osdTimer.Stop();
        _frameOsdActive = true;
        long f = _frameNumber > 0 ? _frameNumber : _fps > 0 ? (long)Math.Floor(Math.Max(0, _timePos) * _fps) : 0;
        long total = _frameCount > 0 ? _frameCount : _fps > 0 && _duration > 0 ? (long)Math.Floor(_duration * _fps) : 0;
        SetOsdLabel(total > 0 ? $"{f} / {total}" : f.ToString(CultureInfo.InvariantCulture));
        ShowOsdBadgeAnimated();
        _frameOsdTimer.Stop();
        _frameOsdTimer.Start();
    }

    private void ClearFrameOsd()
    {
        _frameOsdTimer.Stop();
        if (!_frameOsdActive) return;
        _frameOsdActive = false;
        if (!_boostActive) HideOsdBadgeAnimated();
    }
}
