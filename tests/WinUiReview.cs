// Compiled only by -p:ReviewUI=true. Uses real WinUI, the bundled libmpv and an isolated test profile.
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PlainFrame.Models;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage;
using System.Runtime.InteropServices.WindowsRuntime;
using Path = System.IO.Path;

namespace PlainFrame.Views;

public sealed partial class MainWindow
{
    internal static string ReviewDirectory { get; } = Path.GetFullPath(
        Environment.GetEnvironmentVariable("PLAIN_FRAME_REVIEW_DIR") ?? throw new InvalidOperationException("Set PLAIN_FRAME_REVIEW_DIR"));
    private static string Output => Path.Combine(ReviewDirectory, "renders");
    private static string FilmFolder => Path.Combine(ReviewDirectory, "media", "北欧纪行");

    private static void Record(string text)
    {
        Directory.CreateDirectory(Output);
        File.AppendAllText(Path.Combine(Output, "run.log"), $"{DateTime.Now:HH:mm:ss.fff} {text}\n");
    }

    internal static void ReportFailure(Exception ex)
    {
        Record("FAIL  " + ex);
        Environment.Exit(2);
    }

    private static void Require(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
        Record("OK  " + label);
    }

    internal void StartReview()
    {
        Record("Begin " + typeof(MainWindow).Assembly.GetName().Version);
        _everActivated = true;
        AppWindow.Move(new PointInt32(-27000, -24000));
        AppWindow.Show(false);
        DispatcherQueue.TryEnqueue(ReviewAsync);
    }

    private static async Task WaitUntil(Func<bool> ready, string operation, int limit = 10000)
    {
        long end = Environment.TickCount64 + limit;
        while (!ready() && Environment.TickCount64 < end) await Task.Delay(40);
        Require(ready(), operation);
    }

    private async Task ResizeForReview(int w, int h)
    {
        double scale = GetEffectiveDpiScale();
        int insetX = AppWindow.Size.Width - (int)Math.Round(RootGrid.ActualWidth * scale);
        int insetY = AppWindow.Size.Height - (int)Math.Round(RootGrid.ActualHeight * scale);
        AppWindow.Resize(new SizeInt32((int)(w * scale) + insetX, (int)(h * scale) + insetY));
        await Task.Delay(110);
        RootGrid.UpdateLayout();
        Record($"size {RootGrid.ActualWidth}x{RootGrid.ActualHeight} at {scale}");
    }

    // RenderTargetBitmap captures XAML, while mpv normally presents on a separate D3D HWND.
    // Use mpv's own decoded PNG only as the backing layer for the off-screen XAML captures.
    private async Task DecodedBackground(bool captions)
    {
        string frame = Path.Combine(Output, "proof-" + _subtitleMargin + (captions ? "-sub" : "") + ".png");
        int rc = await Task.Run(() => _mpv.Command("screenshot-to-file", frame, captions ? "subtitles" : "video"));
        Require(rc >= 0 && File.Exists(frame), "Decoded frame " + frame);
        var source = new BitmapImage();
        using var stream = await (await StorageFile.GetFileFromPathAsync(frame)).OpenReadAsync();
        await source.SetSourceAsync(stream);
        RootGrid.Background = new ImageBrush { ImageSource = source, Stretch = Stretch.UniformToFill };
    }

    private async Task Capture(string name, int settle = 260)
    {
        await Task.Delay(settle);
        RootGrid.UpdateLayout();
        var image = new RenderTargetBitmap();
        await image.RenderAsync(RootGrid, (int)RootGrid.ActualWidth, (int)RootGrid.ActualHeight);
        var pixels = (await image.GetPixelsAsync()).ToArray();
        var folder = await StorageFolder.GetFolderFromPathAsync(Output);
        var file = await folder.CreateFileAsync(name + ".png", CreationCollisionOption.ReplaceExisting);
        using var output = await file.OpenAsync(FileAccessMode.ReadWrite);
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)image.PixelWidth, (uint)image.PixelHeight, 96, 96, pixels);
        await encoder.FlushAsync();
        Record($"capture {name} {image.PixelWidth}x{image.PixelHeight} controls={OscCapsule.ActualWidth}, tray={SidebarPanel.ActualWidth}x{SidebarPanel.ActualHeight}, visible={_realized.Count}");
    }

    private async void ReviewAsync()
    {
        try
        {
            await WaitUntil(() => RootGrid.IsLoaded, "Native window loaded");
            if (Environment.GetEnvironmentVariable("PLAIN_FRAME_REVIEW_REOPEN") == "motion")
            {
                await ReviewMotion();
                return;
            }
            if (Environment.GetEnvironmentVariable("PLAIN_FRAME_REVIEW_REOPEN") == "reopen")
            {
                await ReviewReopen();
                return;
            }
            _store.Settings.UiLanguage = "zh-CN";
            _store.Settings.DarkTheme = false;
            _store.Settings.RememberLastVideo = true;
            _store.Window.LastOpenedDir = null;
            ForgetResumePoint();
            RefreshResumeCard();
            ApplyPalette();
            ApplyLocalization();
            UpdateSettingsChoiceVisuals();
            await ResizeForReview(1024, 576);
            await Capture("01-home");
            Require(ResumeLine.Visibility == Visibility.Collapsed && ResumeImage.ImageSource == null, "Neutral home when there is no history");
            Require(_mpv.IsInitialized, "Main mpv initialized");
            OpenPaths([Path.Combine(FilmFolder, "黑沙滩.mkv")], false);
            await WaitUntil(() => _mediaReady && _duration > 10 && _tracks.Count >= 5, "Open real movie with audio and subtitles");
            SetVolume(66);
            _mpv.SetPropertyFlag("pause", true);
            SeekAbsolute(14.8, false);
            await WaitUntil(() => _isPaused && Math.Abs(_timePos - 14.8) < .6, "Pause and seek");
            await ResizeForReview(1024, 576);
            await DecodedBackground(false);
            PeekTitleBar(12000);
            ShowOsc(12000);
            _volNumTimer.Stop();
            VolNumText.Opacity = 0;
            await Capture("02-transport");
            _mpv.SetPropertyFlag("pause", false);
            await WaitUntil(() => !_isPaused, "Show playing controls");
            await Capture("02-playing", 180);
            _mpv.SetPropertyFlag("pause", true);
            SeekAbsolute(14.8, false);
            await WaitUntil(() => _isPaused && Math.Abs(_timePos - 14.8) < .6, "Restore screenshot position");
            SetRightTab(RightPanelTab.Playlist);
            SetRightOpen(true);
            await Capture("03-queue", 1300);
            SetPlaylistSortMode(PlaylistSortMode.Duration);
            await Capture("03-sorted", 480);
            Require(_playlist[0].Path == _currentPath, "Sort by duration preserves playback");
            SetPlaylistSortMode(PlaylistSortMode.Name);
            await WaitUntil(() => _playlist.Count == 5 && _realized.Count >= 5, "Five films after name sort");
            string playing = _currentPath;
            NavigateBrowseDir(FilmFolder);
            await WaitUntil(() => !_browseLoading, "Open current folder");
            await Capture("04-folder", 460);
            var originalQueue = _playlist.ToArray();
            SetPlaylistSortMode(PlaylistSortMode.Modified);
            Require(_playlist.SequenceEqual(originalQueue) && CurrentOrder.Mode == PlaylistSortMode.Modified, "Folder sorting does not reorder the queue");
            NavigateBrowseDir(Path.Combine(FilmFolder, "冰岛", "南岸", "更多", "漫长的夏天"));
            await WaitUntil(() => !_browseLoading, "Open nested folder");
            await Capture("05-nested");
            GoToParent();
            await WaitUntil(() => !_browseLoading && _browseDir!.EndsWith("更多"), "Parent");
            ChangeHistory(-1);
            await WaitUntil(() => !_browseLoading && _browseDir!.EndsWith("漫长的夏天"), "Back history");
            ChangeHistory(1);
            await WaitUntil(() => !_browseLoading && _browseDir!.EndsWith("更多"), "Forward history");
            JumpBackToPlayingDir();
            await Task.Delay(230);
            Require(playing == _currentPath && _playlist.SequenceEqual(originalQueue) && !_browsing &&
                _playingTile != null && CurrentOrder.Mode == PlaylistSortMode.Name, "Return to unchanged playing queue and sort order");
            SetRightTab(RightPanelTab.Tracks);
            SetSubDelay(.2);
            await Task.Delay(420);
            await DecodedBackground(true);
            Record($"Tracks {_aid} {_sid} | {string.Join(", ", _tracks.Select(x => x.Title + "/" + x.Channels + "/" + x.Type))}");
            await Capture("06-tracks");
            Require(AudioTracksStack.Children.Count == 2 && SubTracksStack.Children.Count == 3, "Two audio and two text tracks, plus Off");
            Track_Click(AudioTracksStack.Children[1], new RoutedEventArgs());
            Track_Click(SubTracksStack.Children[1], new RoutedEventArgs());
            await WaitUntil(() => _aid == 2 && _sid == 2, "Switch audio and subtitle");
            AdjustToggleBtn_Click(AdjustToggleBtn, new RoutedEventArgs());
            await Task.Delay(245);
            await DecodedBackground(true);
            await Capture("07-fine");
            await DecodedBackground(false);
            AdjustResetBtn_Click(AdjustResetBtn, new RoutedEventArgs());
            await WaitUntil(() => Math.Abs(_subDelay) < .001, "Reset subtitle delay");
            SetSettingsOpen(true);
            await Capture("08-settings");
            Require(SettingsCard.Width == 540 && SettingsCard.Height == 478, "Full settings size after first resize");
            SetSettingsTab(SettingsTab.Shortcuts);
            await Capture("09-shortcuts");
            SetSettingsTab(SettingsTab.About);
            await Capture("10-about");
            SetSettingsOpen(false);
            await Task.Delay(190);
            ReturnToEmptyState();
            RootGrid.Background = BrushTransparent;
            await ResizeForReview(1024, 576);
            await Capture("11-resume", 1200);
            Require(_store.Window.LastVideo?.Path == playing, "Remember one video");
            Theme_Click(DarkBtn, new RoutedEventArgs());
            await Capture("12-dark");
            foreach (var (w, h) in new[] { (380,360), (496,360), (736,414), (1024,576), (1120,660), (1264,712), (1920,1080) })
            {
                await ResizeForReview(w, h);
                await Capture("resume-" + w, 100);
                Require(BrandBlock.ActualHeight <= HomeSpread.ActualHeight + 1 &&
                    BrandBlock.TransformToVisual(HomeSpread).TransformPoint(default).Y >= -1,
                    "Wordmark and hint are not clipped " + w);
                Require(ResumeDot.Visibility == Visibility.Visible && ResumeDot.ActualWidth > 16 && ResumeBtn.ActualWidth > 90 &&
                   X(HomeOpenBtn, RootGrid) + HomeOpenBtn.ActualWidth < X(ResumeBtn, RootGrid), "Home CTA and resume are distinct " + w);
            }
            await ResizeForReview(1024, 576);
            Resume_Click(ResumeBtn, new RoutedEventArgs());
            await WaitUntil(() => _mediaReady && _timePos is > 14 and < 17, "Resume from home");
            _mpv.SetPropertyFlag("pause", true);
            await Task.Delay(240);
            await DecodedBackground(false);
            var actual = _mpv.ReadTrackList();
            Require(_aid == actual.First(t => t.Type == "audio" && t.Selected).Id &&
                    _sid == actual.FirstOrDefault(t => t.Type == "sub" && t.Selected)?.Id,
                "Resume keeps active track indicators in sync with mpv");
            await ReviewLayouts();
            Record("PASS");
            PerformFastShutdown();
        }
        catch (Exception ex) { ReportFailure(ex); }
    }

    private static double X(FrameworkElement e, UIElement parent) =>
        e.TransformToVisual(parent).TransformPoint(new Windows.Foundation.Point()).X;

    private void CheckTransport()
    {
        double center = X(PlayPauseBtn, RootGrid) + PlayPauseBtn.ActualWidth * .5;
        Require(Math.Abs(center - RootGrid.ActualWidth * .5) < 1.5 &&
                X(OscSpeedBadge, RootGrid) + OscSpeedBadge.ActualWidth <= X(PrevBtn, RootGrid) &&
                X(NextBtn, RootGrid) + NextBtn.ActualWidth <= X(OscTracksBtn, RootGrid) &&
                X(OscFullscreenBtn, RootGrid) + OscFullscreenBtn.ActualWidth <= RootGrid.ActualWidth &&
                SeekWrap.ActualWidth > 130, "Anchored controls, centered Play and usable timeline");
    }

    private async Task ReviewLayouts()
    {
        if (_adjustOpen) AdjustToggleBtn_Click(AdjustToggleBtn, new RoutedEventArgs());
        await Task.Delay(180);
        SetSettingsTab(SettingsTab.Settings);
        var fullList = ScanDirectoryVideos(Path.Combine(FilmFolder, "午夜列车"));
        Require(fullList.Count == 18, "18-item scrolling fixture");
        string current = _currentPath;
        foreach ((int w, int h) in new[] { (380,360), (496,360), (736,414), (1024,576), (1120,660), (1264,712), (1920,1080) })
        {
            foreach (bool dark in new[] { false, true })
            {
                var key = (dark ? "night-" : "day-") + w;
                Theme_Click(dark ? DarkBtn : LightBtn, new RoutedEventArgs());
                await ResizeForReview(w, h);
                Require(Math.Abs(RootGrid.ActualWidth - w) <= 1 && Math.Abs(RootGrid.ActualHeight - h) <= 1, key + " target dimensions");
                PeekTitleBar(50000);
                ShowOsc(50000);
                await Capture(key + "-play", 200);
                CheckTransport();
                await CheckContextMenu(key, true);
                SetRightTab(RightPanelTab.Playlist);
                SetRightOpen(true);
                await Task.Delay(235);
                double anchored = X(CollapseSidebarBtn, RootGrid);
                double height = SidebarPanel.ActualHeight;
                foreach (int count in new[] { 0, 1, 2, 3, 4, 5, 6, 18 })
                {
                    _playlist.Clear();
                    _playlist.AddRange(fullList.Take(count));
                    _playlistIndex = _focusedPlaylistIndex = count - 1;
                    if (count != 0) _currentPath = _playlist[^1].Path;
                    RebuildPlaylistUi();
                    ScrollActivePlaylistIntoView();
                    await Capture(key + "-queue-" + count, count >= 5 ? 185 : 88);
                    Require(Math.Abs(anchored - X(CollapseSidebarBtn, RootGrid)) < .8 &&
                        Math.Abs(SidebarPanel.ActualHeight - height) < .8 &&
                        Math.Abs(X(SidebarPanel, RootGrid) * 2 + SidebarPanel.ActualWidth - RootGrid.ActualWidth) < 2 &&
                        (count == 0 || _playingTile != null), key + " stable header, selected tile " + count);
                }
                _playlist.Clear();
                _playlist.AddRange(ScanDirectoryVideos(FilmFolder));
                _currentPath = current;
                _playlistIndex = _focusedPlaylistIndex = _playlist.FindIndex(m => m.Path == current);
                NavigateBrowseDir(FilmFolder);
                await WaitUntil(() => !_browseLoading, "Open mixed list");
                await Capture(key + "-folders", 275);
                NavigateBrowseDir(Path.Combine(FilmFolder, "空文件夹"));
                await WaitUntil(() => !_browseLoading, "Open empty folder");
                await Capture(key + "-empty", 230);
                JumpBackToPlayingDir();
                SetRightTab(RightPanelTab.Tracks);
                await Capture(key + "-tracks", 215);
                Require(X(AdjSubDelayLabel, RootGrid) >= X(AdjustToggleBtn, RootGrid) + AdjustToggleBtn.ActualWidth - 1 &&
                    X(LoadSubBtn, RootGrid) + LoadSubBtn.ActualWidth <= RootGrid.ActualWidth, key + " mixer bounds");
                await CheckTrackVariants(key);
                AdjustToggleBtn_Click(AdjustToggleBtn, new RoutedEventArgs());
                await Capture(key + "-adjust", 215);
                Require(SidebarPanel.ActualHeight + SidebarPanel.Margin.Bottom <= RootGrid.ActualHeight - 47, key + " advanced mixer fits");
                AdjustToggleBtn_Click(AdjustToggleBtn, new RoutedEventArgs());
                SetRightOpen(false);
                await Task.Delay(180);
            }
        }
        await ReviewPlayback();
    }

    private async Task CheckContextMenu(string key, bool movie)
    {
        OpenContextMenu(RootGrid.ActualWidth - 3, RootGrid.ActualHeight - 4);
        await Capture(key + "-menu", 185);
        Require(Canvas.GetLeft(ContextMenuCard) >= 0 && Canvas.GetTop(ContextMenuCard) >= 0 &&
                Canvas.GetLeft(ContextMenuCard) + ContextMenuCard.ActualWidth <= RootGrid.ActualWidth &&
                Canvas.GetTop(ContextMenuCard) + ContextMenuCard.ActualHeight <= RootGrid.ActualHeight &&
                ContextMenuStack.Children.Count == (movie ? 6 : 4), key + " contextual actions within window");
        CloseContextMenu(immediate: true);
    }

    private async Task CheckTrackVariants(string key)
    {
        var previous = _tracks;
        var previousAudio = _aid;
        var previousSub = _sid;
        double anchor = X(CloseMixerBtn, RootGrid);
        var height = TracksTabHost.ActualHeight;
        foreach (int count in new[] { 0, 1, 3, 12 })
        {
            _tracks = [];
            _aid = count == 0 ? null : count;
            _sid = count == 0 ? null : (count + 1) / 2;
            for (int i = 1; i <= count; ++i)
            {
                _tracks.Add(new TrackInfo { Type = "audio", Id = i, Title = count == 12 ? "法语配音 · 导演评论及未删减的幕后花絮 " + i : "音轨 " + i,
                    Codec = "aac", Channels = 2, Selected = _aid == i });
                _tracks.Add(new TrackInfo { Type = "sub", Id = i, Title = count == 12 ? "English (United Kingdom) / Closed captions " + i : "字幕 " + i, External = i > 2 });
            }
            RebuildTracksUi();
            await Capture(key + "-tracks-" + count, 115);
            Require(Math.Abs(X(CloseMixerBtn, RootGrid) - anchor) < 1 && Math.Abs(TracksTabHost.ActualHeight - height) < 1 &&
                AudioTracksStack.Children.Count == count && SubTracksStack.Children.Count == count + 1 &&
                NoAudio.Visibility == VisibleIf(count == 0), key + " stable mixer " + count);
            foreach (var (host, marker) in new[] { (AudioTracksStack, AudioMoreBtn), (SubTracksStack, SubMoreBtn) })
            {
                double edge = marker.Visibility == Visibility.Visible ? X(marker, RootGrid) : X(host, RootGrid) + host.ActualWidth;
                Require(host.Children.OfType<Button>().Where(b => b.Visibility == Visibility.Visible).All(b =>
                    X(b, RootGrid) >= X(host, RootGrid) - 1 && X(b, RootGrid) + b.ActualWidth <= edge + 1), "No partial chips");
                if (count == 12)
                    Require(host.Children.OfType<Button>().Any(b => b.Background == Ink && b.Visibility == Visibility.Visible), "Active choice in bounds");
            }
            if (count <= 1)
                Require(AudioMoreBtn.Visibility == Visibility.Collapsed && SubMoreBtn.Visibility == Visibility.Collapsed, "No redundant menus");
            if (count == 12)
            {
                Require(AudioMoreBtn.Visibility == Visibility.Visible && SubMoreBtn.Visibility == Visibility.Visible, "Overflow access");
                TrackMenu_Opening(AudioOptions, EventArgs.Empty);
                TrackMenu_Opening(SubOptions, EventArgs.Empty);
                Require(AudioOptions.Items.Count == 12 && SubOptions.Items.Count == 13, "All options and Off reachable");
            }
        }
        _tracks = previous;
        _aid = previousAudio;
        _sid = previousSub;
        RebuildTracksUi();
        await Task.Delay(80);
    }

    private async Task ReviewReopen()
    {
        await ResizeForReview(1024, 576);
        await WaitUntil(() => ResumeLine.Visibility == Visibility.Visible && ResumeArtBtn.IsHitTestVisible, "Resume visible after fresh process launch");
        var point = _store.Window.LastVideo!;
        Require(point.Path == Path.Combine(FilmFolder, "黑沙滩.mkv") && Math.Abs(point.Position - 8.5) < .8, "Correct single point after restart");
        await Capture("reopen", 650);
        Resume_Click(ResumeArtBtn, new RoutedEventArgs());
        await WaitUntil(() => _mediaReady && _timePos > 7.7 && _timePos < 11, "Resume at checkpoint from disk");
        _mpv.SetPropertyFlag("pause", true);
        await WaitUntil(() => _isPaused, "Pause after restart");
        ReturnToEmptyState();
        Forget_Click(ForgetBtn, new RoutedEventArgs());
        Require(new SettingsStore().Window.LastVideo == null && ResumeLine.Visibility == Visibility.Collapsed, "Single click forget persisted");
        OpenPaths([Path.Combine(FilmFolder, "挪威", "夜航.mp4")], false);
        await WaitUntil(() => _mediaReady && _duration > 10, "Single-video folder");
        SeekAbsolute(5, false);
        await WaitUntil(() => _timePos > 4.5, "Seek near start");
        SaveResumePoint();
        Require(new SettingsStore().Window.LastVideo != null, "New video saved");
        SeekAbsolute(_duration - .65, false);
        await WaitUntil(() => _eofReached && new SettingsStore().Window.LastVideo == null, "End of file clears progress");
        Record("PASS reopen");
        PerformFastShutdown();
    }

    private async Task ReviewPlayback()
    {
        await ResizeForReview(1024, 576);
        SetRightTab(RightPanelTab.Playlist);
        SetRightOpen(true);
        NavigateBrowseDir(Path.Combine(FilmFolder, "午夜列车"));
        await WaitUntil(() => !_browseLoading && _browseVideos.Count == 18, "Large directory");
        await Task.Delay(405);
        ScrollTo(5 * TileStride, true);
        await Task.Delay(170);
        double before = PlaylistScroll.HorizontalOffset;
        GoToParent();
        await WaitUntil(() => !_browseLoading, "Back to parent");
        ChangeHistory(-1);
        await WaitUntil(() => !_browseLoading && Math.Abs(PlaylistScroll.HorizontalOffset - before) < 2 && before > 0, "Restored horizontal offset");
        ActivateFilm(8);
        await WaitUntil(() => _mediaReady && !_rightOpen && _playlist.Count == 18, "Change queue only when a video is selected");
        Require(_store.Window.LastVideo == null, "Previous resume data replaced on switch");
        await WaitUntil(() => _timePos >= 1.1, "Playback advances");
        _mpv.SetPropertyFlag("pause", true);
        await WaitUntil(() => _isPaused && _store.Window.LastVideo?.Path == _currentPath, "Pause persists only current video");
        Memory_Click(ResumeOffBtn, new RoutedEventArgs());
        Require(_store.Window.LastVideo == null && new SettingsStore().Window.LastVideo == null, "Disabling memory clears saved path");
        ReturnToEmptyState();
        _store.Settings.UiLanguage = "en";
        ApplyLocalization();
        foreach (var (w, h) in new[] { (380,360), (496,360), (736,414), (1024,576), (1120,660), (1264,712), (1920,1080) })
        {
            await ResizeForReview(w, h);
            await Capture("en-" + w + "-home", 120);
            await CheckContextMenu("en-" + w, false);

            SetSettingsOpen(true);
            await Capture("en-" + w + "-settings", 245);
            Require(SettingsCard.Width == Math.Min(540, w - 24) && SettingsCard.Height == Math.Min(478, h - 60), "Settings size recovers " + w);
            SetSettingsTab(SettingsTab.Shortcuts);
            await Capture("en-" + w + "-shortcuts", 230);
            SetSettingsOpen(false);
            SetSettingsTab(SettingsTab.Settings);
            await Task.Delay(170);
        }
        _store.Settings.UiLanguage = "zh-CN";
        ApplyLocalization();
        _store.Settings.DarkTheme = false;
        Memory_Click(ResumeOnBtn, new RoutedEventArgs());
        OpenPaths([Path.Combine(FilmFolder, "黑沙滩.mkv")], false);
        await WaitUntil(() => _mediaReady && _duration > 10, "Open movie for process restart");
        _mpv.SetPropertyFlag("pause", true);
        SeekAbsolute(8.5, false);
        await WaitUntil(() => _isPaused && Math.Abs(_timePos - 8.5) < .6, "Checkpoint at 8.5 s");
        await Task.Delay(320);
    }
}
