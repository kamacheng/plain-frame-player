using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using PlainFrame.Interop;
using PlainFrame.Models;
using PlainFrame.Services;
using Path = System.IO.Path;

namespace PlainFrame.Views;

public sealed partial class MainWindow
{
    // The queue can span folders or contain a hand-picked subset of the current directory.
    // Navigation never aliases it, even when both paths happen to match.
    private bool _browsing;
    private bool _browseLoading;
    private bool _browseUnavailable;
    private readonly List<string> _history = [];
    private readonly List<string> _crumbs = [];
    private readonly Dictionary<string, double> _offsets = new(StringComparer.OrdinalIgnoreCase);
    private int _historyIndex = -1;
    private int _browseFocus = -1;
    private object[] _stripItems = [];
    private double _tileWidth = 170;
    private double _tileHeight = 124;
    private double _restoreOffset;
    private readonly HashSet<FilmTile> _realized = [];
    private FilmTile? _playingTile;
    private const double TileSpacing = 4;
    private double TileStride => _tileWidth + TileSpacing;
    private string CurrentFolder => _playingDir ?? NormalizeDir(Path.GetDirectoryName(_currentPath)) ?? ThisPcSentinel;

    private void ResetBrowsing()
    {
        _browseScanId++;
        _durationProbeId++;
        _browsing = _browseLoading = _browseUnavailable = false;
        _browseDir = _playingDir;
        _browseVideos.Clear();
        _browseFolders.Clear();
        _history.Clear();
        _historyIndex = -1;
        _offsets.Clear();
        _browseFocus = -1;
        _restoreOffset = 0;
    }

    private void NavigateBrowseDir(string targetDir, bool fromHistory = false, int direction = 1)
    {
        var dir = NormalizeDir(targetDir);
        if (dir == null) return;
        CloseSortPopover();
        if (_browsing && _browseDir != null && !_browseLoading)
            _offsets[_browseDir] = PlaylistScroll.HorizontalOffset / TileStride;

        if (!fromHistory && (_historyIndex < 0 || !string.Equals(_history[_historyIndex], dir, StringComparison.OrdinalIgnoreCase)))
        {
            if (_historyIndex + 1 < _history.Count)
                _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
            if (_history.Count == 100)
            {
                _offsets.Remove(_history[0]);
                _history.RemoveAt(0);
            }
            _history.Add(dir);
            _historyIndex = _history.Count - 1;
        }
        if (!_browsing) _folderOrder = _queueOrder;
        _browsing = true;
        _browseLoading = true;
        _browseUnavailable = false;
        _browseDir = dir;
        _browseFocus = -1;
        _browseFolders.Clear();
        _browseVideos.Clear();
        _durationProbeId++;
        _restoreOffset = _offsets.GetValueOrDefault(dir);
        RebuildPlaylistUi();
        _ = ReadDirectoryAsync(dir, ++_browseScanId, direction);
    }

    private async Task ReadDirectoryAsync(string dir, int generation, int direction)
    {
        var folders = new List<BrowseFolderItem>();
        var videos = new List<PlaylistItem>();
        var localDisk = T("pl.localDisk");
        bool unavailable = false;
        await Task.Run(() =>
        {
            try
            {
                if (dir == ThisPcSentinel)
                {
                    foreach (var drive in DriveInfo.GetDrives())
                    {
                        if (generation != _browseScanId) return;
                        try
                        {
                            if (!drive.IsReady) continue;
                            string root = drive.RootDirectory.FullName;
                            string label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? localDisk : drive.VolumeLabel;
                            folders.Add(new() { Path = root, Name = $"{label} ({root[..2]})", IsDrive = true });
                        }
                        catch { /* A removable volume may go offline independently. */ }
                    }
                    return;
                }

                // Only enumerate the current level. Empty and deeply nested folders must remain reachable.
                foreach (var child in new DirectoryInfo(dir).EnumerateDirectories())
                {
                    if (generation != _browseScanId) return;
                    if (!ShouldSkipBrowseDirectory(child))
                        folders.Add(new() { Path = child.FullName, Name = child.Name });
                }
                folders.Sort((a, b) => Win32Native.StrCmpLogicalW(a.Name, b.Name));
                videos = ScanDirectoryVideos(dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                unavailable = true;
            }
        });
        if (_shutdownStarted || generation != _browseScanId || !_browsing) return;
        _browseUnavailable = unavailable;
        _browseLoading = false;
        _browseFolders.AddRange(folders);
        _browseVideos.AddRange(videos);
        SortPlaylistItems(_browseVideos);
        RebuildPlaylistUi();
        if (_rightOpen && _rightTab == RightPanelTab.Playlist)
        {
            FilmMotion.Reveal(StripViewport, 185, 22 * direction, 0, .3f);
            PopulateDisplayedDurationsAsync();
        }
    }

    private void JumpBackToPlayingDir()
    {
        if (!_hasMedia) return;
        ResetBrowsing();
        _focusedPlaylistIndex = _playlistIndex;
        RebuildPlaylistUi();
        ScrollActivePlaylistIntoView();
        FilmMotion.Reveal(StripViewport, 165, -14, 0, .4f);
        PopulateDisplayedDurationsAsync();
    }

    private void ActivateFilm(int index)
    {
        if (index < 0 || index >= _stripItems.Length) return;
        if (_stripItems[index] is BrowseFolderItem folder)
        {
            NavigateBrowseDir(folder.Path);
            return;
        }
        if (_stripItems[index] is not PlaylistItem item) return;

        bool same = _hasMedia && string.Equals(item.Path, _currentPath, StringComparison.OrdinalIgnoreCase);
        if (_browsing && same)
        {
            JumpBackToPlayingDir();
            return;
        }
        if (_browsing)
        {
            _playingDir = _browseDir;
            _queueOrder = _folderOrder;
            _playlist.Clear();
            _playlist.AddRange(_browseVideos);
            ResetBrowsing();
            ResetShuffleBag();
        }
        int match = _playlist.IndexOf(item);
        if (match < 0) return;
        _focusedPlaylistIndex = match;
        if (!same) LoadPlaylistItem(match);
        else if (_isPaused) TogglePause();
        SetRightOpen(false);
    }

    private void ChangeHistory(int delta)
    {
        int target = _historyIndex + delta;
        if (!_browsing || target < 0 || target >= _history.Count) return;
        _historyIndex = target;
        NavigateBrowseDir(_history[target], true, delta);
    }

    private void GoToParent()
    {
        string? source = _browsing ? _browseDir : CurrentFolder;
        if (GetParentBrowseTarget(source) is { } parent)
            NavigateBrowseDir(parent, direction: -1);
    }

    private void DirectoryTrail_ItemClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Index >= 0 && args.Index < _crumbs.Count - 1)
            NavigateBrowseDir(_crumbs[args.Index], direction: -1);
    }

    private void DirectoryBtn_Click(object sender, RoutedEventArgs e) => NavigateBrowseDir(CurrentFolder);
    private void Parent_Click(object sender, RoutedEventArgs e) => GoToParent();
    private void JumpToQueue_Click(object sender, RoutedEventArgs e) => JumpBackToPlayingDir();
    private void BrowseBack_Click(object sender, RoutedEventArgs e) => ChangeHistory(-1);
    private void BrowseForward_Click(object sender, RoutedEventArgs e) => ChangeHistory(1);
    private void RemoveFocused_Click(object sender, RoutedEventArgs e)
    {
        if (!_browsing) RemovePlaylistIndex(_focusedPlaylistIndex);
    }

    private void RefreshDirectoryHeader()
    {
        var dir = _browseDir;
        if (dir is null) return;
        _crumbs.Clear();
        for (string? at = dir; at != null; at = GetParentBrowseTarget(at)) _crumbs.Add(at);
        _crumbs.Reverse();
        int max = SidebarPanel.Width < 480 ? 9 : 26;
        DirectoryTrail.ItemsSource = _crumbs.Select(path =>
        {
            string name = path == ThisPcSentinel ? T("pl.thisPc") : FormatFolderShortName(path);
            return name.Length > max ? name[..(max - 1)] + "…" : name;
        }).ToArray();
        ToolTipService.SetToolTip(DirectoryTrail, dir == ThisPcSentinel ? T("pl.thisPc") : dir);
        ParentBtn.IsEnabled = dir != ThisPcSentinel;
        BrowseBackBtn.IsEnabled = _historyIndex > 0;
        BrowseForwardBtn.IsEnabled = _historyIndex + 1 < _history.Count;
        NowPlayingJumpBar.Visibility = VisibleIf(_hasMedia);
        if (_hasMedia) ToolTipService.SetToolTip(NowPlayingJumpBar, T("pl.backToPlaying") + " · " + _currentFilename);
    }

    private void RebuildPlaylistUi()
    {
        UpdateNavButtonStates();
        if (!_rightOpen || _rightTab != RightPanelTab.Playlist) return;
        UpdateSortPopoverUi();
        QueueHeading.Visibility = VisibleIf(!_browsing);
        BrowseHeading.Visibility = VisibleIf(_browsing);
        if (_browsing) RefreshDirectoryHeader();
        else
        {
            QueueCount.Text = _playlist.Count.ToString();
            DirectoryLabel.Text = _playingDir == null ? T("pl.mixed") : FormatFolderShortName(_playingDir);
            ToolTipService.SetToolTip(DirectoryBtn, T("pl.browse") + " · " + CurrentFolder);
        }
        _playingTile = null;
        object[] items = _browsing ? [.._browseFolders, .._browseVideos] : [.._playlist];
        bool reset = !_stripItems.SequenceEqual(items);
        if (reset)
        {
            double restore = _browsing ? _restoreOffset : PlaylistScroll.HorizontalOffset / TileStride;
            _stripItems = items;
            PlaylistItems.ItemsSource = items;
            if (_browsing && items.Length > 0)
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!ReferenceEquals(items, _stripItems)) return;
                    PlaylistScroll.UpdateLayout();
                    ScrollTo(restore * TileStride, true);
                });
        }
        else foreach (var tile in _realized) UpdateTile(tile);
        PlaylistEmptyText.Text = T(_browseLoading ? "pl.loading" : _browseUnavailable ? "pl.unavailable" :
            _browsing ? "pl.emptyFolder" : "pl.empty");
        PlaylistEmptyText.Visibility = VisibleIf(items.Length == 0);
        UpdateTrayControls();
        UpdateStripArrows();
        DispatcherQueue.TryEnqueue(() => { PlaylistScroll.UpdateLayout(); UpdateStripArrows(); });
    }

    private void Tile_Prepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is not FilmTile tile || args.Index >= _stripItems.Length) return;
        _realized.Add(tile);
        tile.Clear();
        tile.Invoked += OnFilmInvoked;
        tile.Show(_stripItems[args.Index], !_browsing, T("pl.removeFromList"));
        UpdateTile(tile, args.Index);
    }

    private void Tile_Clearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        if (args.Element is not FilmTile tile) return;
        _realized.Remove(tile);
        if (tile == _playingTile) _playingTile = null;
        tile.Clear();
    }

    private void OnFilmInvoked(FilmTile tile, bool remove)
    {
        int index = PlaylistItems.GetElementIndex(tile);
        if (index < 0 || index >= _stripItems.Length) return;
        if (remove && !_browsing) RemovePlaylistIndex(index);
        else if (!remove) ActivateFilm(index);
    }

    private void UpdateTile(FilmTile tile, int? knownIndex = null)
    {
        int index = knownIndex ?? PlaylistItems.GetElementIndex(tile);
        if (index < 0 || index >= _stripItems.Length) return;
        tile.Width = _tileWidth;
        tile.Height = _tileHeight;
        var item = _stripItems[index] as PlaylistItem;
        var active = item != null && string.Equals(_currentPath, item.Path, StringComparison.OrdinalIgnoreCase);
        if (active) _playingTile = tile;
        string duration = item == null ? "" : item.Duration > 0 ? FormatClock(item.Duration) : "–:–";
        tile.Update(active, index == (_browsing ? _browseFocus : _focusedPlaylistIndex), duration, _duration > 0 ? _timePos / _duration : 0);
    }

    private void ScrollActivePlaylistIntoView()
    {
        if (_browsing || !_rightOpen || _playlistIndex < 0) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_rightOpen || _browsing) return;
            PlaylistScroll.UpdateLayout();
            int slots = Math.Max(1, (int)Math.Round((PlaylistScroll.ViewportWidth + TileSpacing) / TileStride));
            ScrollTo(Math.Max(0, _playlistIndex - (slots - 1) / 2) * TileStride, true);
        });
    }

    private void FocusFilm(int delta)
    {
        if (_stripItems.Length == 0) return;
        int index = Math.Clamp((_browsing ? _browseFocus : _focusedPlaylistIndex) + delta, 0, _stripItems.Length - 1);
        if (_browsing) _browseFocus = index;
        else _focusedPlaylistIndex = index;
        foreach (var tile in _realized) UpdateTile(tile);
        double x = index * TileStride;
        if (x < PlaylistScroll.HorizontalOffset) ScrollTo(x);
        else if (x + _tileWidth > PlaylistScroll.HorizontalOffset + PlaylistScroll.ViewportWidth)
            ScrollTo(x + _tileWidth - PlaylistScroll.ViewportWidth);
    }

    private void ScrollTo(double offset, bool immediate = false) =>
        PlaylistScroll.ChangeView(Math.Clamp(offset, 0, PlaylistScroll.ScrollableWidth), null, null, immediate);

    private void ScrollLeft_Click(object sender, RoutedEventArgs e) => ScrollTo(PlaylistScroll.HorizontalOffset - TileStride);
    private void ScrollRight_Click(object sender, RoutedEventArgs e) => ScrollTo(PlaylistScroll.HorizontalOffset + TileStride);

    private void PlaylistScroll_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_browsing && !_browseLoading && _stripItems.Length != 0)
            _restoreOffset = PlaylistScroll.HorizontalOffset / TileStride;
        UpdateStripArrows();
    }

    private void UpdateStripArrows()
    {
        ScrollLeft.Visibility = VisibleIf(PlaylistScroll.HorizontalOffset > 1);
        ScrollRight.Visibility = VisibleIf(PlaylistScroll.ScrollableWidth - PlaylistScroll.HorizontalOffset > 1);
    }

    private void HorizontalWheel(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not ScrollViewer scroll || scroll.ScrollableWidth < 1) return;
        var props = e.GetCurrentPoint(scroll).Properties;
        if (props.IsHorizontalMouseWheel) return;
        double distance = -props.MouseWheelDelta / 120.0 * TileStride;
        scroll.ChangeView(Math.Clamp(scroll.HorizontalOffset + distance, 0, scroll.ScrollableWidth), null, null, false);
        e.Handled = true;
    }

    private void UpdateAdaptiveSidebarWidth()
    {
        double w = RootGrid.ActualWidth, h = RootGrid.ActualHeight;
        if (w < 200 || h < 200) return;
        bool compact = w < 600;
        var max = _rightTab == RightPanelTab.Playlist ? 914 : 552;
        SidebarPanel.Width = Math.Min(max, w - (compact ? 24 : 46));
        SidebarPanel.Margin = new Thickness(0, 0, 0, Math.Clamp(Math.Round(h * .045), 12, 36));
        double padding = SidebarPanel.Width < 500 ? 10 : 16;
        PlaylistTabHost.Padding = new Thickness(padding, 13, padding, 14);
        int slots = SidebarPanel.Width switch { >= 790 => 5, >= 633 => 4, >= 466 => 3, _ => 2 };
        var inner = SidebarPanel.Width - padding * 2 - 2;
        _tileWidth = Math.Floor((inner + TileSpacing) / slots) - TileSpacing;
        _tileHeight = Math.Round((_tileWidth - 6) * 9 / 16) + 32;
        StripViewport.Height = _tileHeight;
        foreach (var tile in _realized.ToArray()) UpdateTile(tile);
        if (_browsing) RefreshDirectoryHeader();
        UpdateTrayControls();

        bool slim = SidebarPanel.Width < 470;
        TracksTabHost.Padding = new Thickness(slim ? 12 : 20, 12, slim ? 12 : 20, 12);
        AudioCaption.Width = SubCaption.Width = slim ? 28 : 86;
        SecAudioLabel.Visibility = SecSubLabel.Visibility = LoadSubText.Visibility = VisibleIf(!slim);
        AdjSubDelayLabel.Visibility = VisibleIf(!slim || SidebarPanel.Width >= 350);
        AdjustBody.MaxHeight = AvailableAdjustHeight() * _animAdjust.Current;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_rightOpen || _rightTab != RightPanelTab.Playlist) return;
            PlaylistScroll.UpdateLayout();
            if (!_browsing && _playlistIndex >= 0 && _playlistIndex * TileStride > PlaylistScroll.HorizontalOffset + PlaylistScroll.ViewportWidth)
                ScrollActivePlaylistIntoView();
            UpdateStripArrows();
        });
    }

    private double AvailableAdjustHeight()
    {
        // End the viewport in the gap between rows, including when the user makes the window shorter.
        double room = RootGrid.ActualHeight - SidebarPanel.Margin.Bottom - 258;
        return room switch { >= 189 => 189, >= 149 => 149, >= 112 => 112, _ => 75 };
    }

    private void UpdateTrayControls()
    {
        double w = SidebarPanel.Width;
        bool small = w < 580;
        bool verySmall = w < 439;
        RepeatBtn.Visibility = ShuffleBtn.Visibility = VisibleIf(!small && !_browsing);
        MoreRepeat.Visibility = MoreShuffle.Visibility = VisibleIf(small && !_browsing);
        SortLabel.Visibility = RepeatLabel.Visibility = VisibleIf(w >= 690 && !_browsing);
        MoreBtn.Visibility = AddFilesBtn.Visibility = VisibleIf(!_browsing);
        SortBtn.Visibility = VisibleIf(!_browsing || w >= 550);
        QueueCount.Visibility = VisibleIf(!verySmall);
        MoreRemove.IsEnabled = _focusedPlaylistIndex >= 0 && _focusedPlaylistIndex < _playlist.Count;
        MoreParent.IsEnabled = CurrentFolder != ThisPcSentinel;
        BrowseForwardBtn.Visibility = VisibleIf(w >= 518);
        BrowseBackBtn.Visibility = VisibleIf(!verySmall);
        JumpLabel.Visibility = VisibleIf(w >= 470);
        DirectoryLabel.Visibility = VisibleIf(w >= 400);
    }

    private void Tray_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateSubtitleClearance();

    private void UpdateRepeatShuffleUi()
    {
        string repeat = T(_repeatMode switch
        {
            RepeatMode.All => "pl.repeatAll",
            RepeatMode.One => "pl.repeatOne",
            _ => "pl.repeatOff"
        });
        RepeatLabel.Text = MoreRepeat.Text = repeat;
        MoreShuffle.Text = (_shuffle ? "✓  " : "") + T("pl.shuffle");
        ToolTipService.SetToolTip(RepeatBtn, repeat);
        RepeatOne.Visibility = VisibleIf(_repeatMode == RepeatMode.One);
        RepeatBtn.Background = _repeatMode != RepeatMode.Off ? BrushSecondaryCtaBg : BrushTransparent;
        ShuffleBtn.Background = _shuffle ? BrushSecondaryCtaBg : BrushTransparent;
        UpdateNavButtonStates();
    }

    private void UpdateSortPopoverUi()
    {
        string arrow = CurrentOrder.Ascending ? "  ↑" : "  ↓";
        SortNameOption.Text = T("pl.sortName") + (CurrentOrder.Mode == PlaylistSortMode.Name ? arrow : "");
        SortTimeOption.Text = T("pl.sortTime") + (CurrentOrder.Mode == PlaylistSortMode.Modified ? arrow : "");
        SortDurOption.Text = T("pl.sortDuration") + (CurrentOrder.Mode == PlaylistSortMode.Duration ? arrow : "");
        SortLabel.Text = T(CurrentOrder.Mode switch
        {
            PlaylistSortMode.Modified => "pl.sortTime",
            PlaylistSortMode.Duration => "pl.sortDuration",
            _ => "pl.sortName"
        });
        SortUpGlyph.Visibility = VisibleIf(CurrentOrder.Ascending);
        SortDownGlyph.Visibility = VisibleIf(!CurrentOrder.Ascending);
    }

    private void CloseSortPopover()
    {
        if (SortMenu.IsOpen) SortMenu.Hide();
        if (MoreBtn.Flyout is { IsOpen: true } menu) menu.Hide();
    }
}
