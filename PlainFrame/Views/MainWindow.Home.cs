using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PlainFrame.Models;
using PlainFrame.Services;
using Windows.UI;
using Path = System.IO.Path;

namespace PlainFrame.Views;

public sealed partial class MainWindow
{
    private ImageBrush ResumeImage => (ImageBrush)RootGrid.Resources["LastStill"];
    private bool _mediaReady;
    private ResumePoint? _pendingResume;
    private int _artRevision;
    private long _nextCheckpoint;
    private long _currentModifiedTicks;

    private static Visibility VisibleIf(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void BeginResumeSession(PlaylistItem item)
    {
        _mediaReady = false;
        _currentModifiedTicks = item.ModifiedTicks;
        _pendingResume = null;
        _nextCheckpoint = Environment.TickCount64 + 2000;
        ++_artRevision;
        if (_store.Settings.RememberLastVideo && _store.Window.LastVideo is { } point &&
            string.Equals(point.Path, item.Path, StringComparison.OrdinalIgnoreCase) &&
            point.ModifiedTicks == item.ModifiedTicks)
            _pendingResume = point;
    }

    private void OnMediaReady()
    {
        if (!_hasMedia || _shutdownStarted ||
            !string.Equals(_mpv.GetPropertyString("path"), _currentPath, StringComparison.OrdinalIgnoreCase)) return;
        _mediaReady = true;
        ReadTracksFromPlayer();
        // A failed open must not displace the last successfully played file.
        if (_pendingResume == null && _store.Window.LastVideo is { } old &&
            (old.ModifiedTicks != _currentModifiedTicks || !string.Equals(old.Path, _currentPath, StringComparison.OrdinalIgnoreCase)))
            ForgetResumePoint();
        if (_pendingResume is { } point)
        {
            _pendingResume = null;
            _duration = _mpv.GetPropertyDouble("duration") ?? point.Duration;
            if (point.Position < _duration)
            {
                _timePos = point.Position;
                SeekAbsolute(point.Position, fast: false);
                UpdateTimeDisplay(true);
            }
        }
        UpdateSubtitleClearance(force: true);
    }

    // Throttle writes during playback. Closing and pausing also save synchronously.
    private void SaveResumePoint()
    {
        _nextCheckpoint = Environment.TickCount64 + 10000;
        if (!_store.Settings.RememberLastVideo || !_hasMedia || !_mediaReady || _shutdownStarted ||
            _eofReached || _currentPath.Length == 0 || !double.IsFinite(_timePos) || _duration <= 0) return;
        double position = _pendingSeekTarget ?? _timePos;
        if (position < 1 || _duration - position < Math.Min(3, _duration * .015))
        {
            ForgetResumePoint();
            return;
        }
        _store.Window.LastVideo = new ResumePoint
        {
            Path = _currentPath, ModifiedTicks = _currentModifiedTicks, Position = position, Duration = _duration
        };
        _store.Save();
    }

    private void ForgetResumePoint()
    {
        _pendingResume = null;
        if (_store.Window.LastVideo == null) return;
        _store.Window.LastVideo = null;
        _store.Save();
    }

    private static bool FileMatches(ResumePoint point)
    {
        try
        {
            var info = new FileInfo(point.Path);
            return info.Exists && info.LastWriteTimeUtc.Ticks == point.ModifiedTicks;
        }
        catch { return false; }
    }

    private void RefreshResumeCard()
    {
        int revision = ++_artRevision;
        var point = _store.Window.LastVideo;
        if (point != null && !FileMatches(point))
        {
            // A removable drive can be offline. Never show a different file that reused this path.
            if (File.Exists(point.Path)) ForgetResumePoint();
            point = null;
        }
        FilmBlades.ClearValue(Microsoft.UI.Xaml.Shapes.Shape.FillProperty);
        ResumeImage.ImageSource = null;
        ResumeLine.Visibility = VisibleIf(point != null);
        ResumeArtBtn.IsHitTestVisible = ResumeArtBtn.IsTabStop = point != null;
        if (point != null)
        {
            ResumeName.Text = Path.GetFileNameWithoutExtension(point.Path);
            ResumeElapsed.Width = new GridLength(point.Position, GridUnitType.Star);
            ResumeRemaining.Width = new GridLength(point.Duration - point.Position, GridUnitType.Star);
            ToolTipService.SetToolTip(ResumeBtn, point.Path);
            ToolTipService.SetToolTip(ResumeArtBtn, T("empty.resume") + " · " + ResumeName.Text);
            UpdateResumeTime();
            _ = ReadResumeFrameAsync(point, revision);
        }
        else
        {
            ResumeName.Text = ResumeTime.Text = "";
            ToolTipService.SetToolTip(ResumeBtn, null);
            ToolTipService.SetToolTip(ResumeArtBtn, null);
        }
        DispatcherQueue.TryEnqueue(() =>
        {
            RootGrid.UpdateLayout();
            UpdateNativeTitleBarDragRegion();
        });
    }

    private async Task ReadResumeFrameAsync(ResumePoint point, int revision)
    {
        var image = await FilmStills.GetAsync(point.Path, point.ModifiedTicks, () => revision == _artRevision, point.Position);
        if (image == null || _hasMedia || revision != _artRevision || _shutdownStarted) return;
        ResumeImage.ImageSource = image;
        // Offset the square crop slightly toward the broad end of the mark.
        if (image.PixelHeight > 0)
        {
            double overflow = 344d * image.PixelWidth / image.PixelHeight - 335;
            ResumeImage.Transform = new TranslateTransform { X = Math.Clamp(overflow * .32, 0, 100) };
        }
        FilmBlades.Fill = ResumeImage;
        FilmMotion.Reveal(FilmBlades, 240);
    }

    private void UpdateResumeTime()
    {
        if (_store.Window.LastVideo is not { } point) return;
        ResumeTime.Text = FormatClock(point.Position) + (ArtworkColumn.Width >= 312 && point.Duration < 3600
            ? "  /  " + FormatClock(point.Duration) : "");
    }

    private void LeaveHome()
    {
        if (EmptyStatePanel.Visibility == Visibility.Collapsed) return;
        EmptyStatePanel.IsHitTestVisible = false;
        if (!RootGrid.IsLoaded)
        {
            FinishHomeExit();
            return;
        }
        _animHome.SetImmediate(EmptyStatePanel.Opacity);
        _animHome.AnimateTo(0, 175, easeOut: false);
        EnsureMotionLoop();
    }

    private void FinishHomeExit()
    {
        EmptyStatePanel.Opacity = 0;
        EmptyStatePanel.Visibility = Visibility.Collapsed;
        FilmBlades.ClearValue(Microsoft.UI.Xaml.Shapes.Shape.FillProperty);
        ResumeImage.ImageSource = null;
    }

    private void RevealHome()
    {
        FilmMotion.Reveal(BrandBlock, 245, 0, 6);
        FilmMotion.Reveal(ArtworkColumn, 325, 12, 0);
    }

    private void Resume_Click(object sender, RoutedEventArgs e)
    {
        if (_store.Window.LastVideo is { } point && FileMatches(point))
            OpenPaths([point.Path], append: false);
        else
        {
            RefreshResumeCard();
            ShowOsdText(T("empty.missing"));
        }
    }

    private void Forget_Click(object sender, RoutedEventArgs e)
    {
        ForgetResumePoint();
        RefreshResumeCard();
        FilmMotion.Reveal(FilmBlades, 170, from: .45f);
    }

    private void Memory_Click(object sender, RoutedEventArgs e)
    {
        _store.Settings.RememberLastVideo = ReferenceEquals(sender, ResumeOnBtn);
        if (!_store.Settings.RememberLastVideo) ForgetResumePoint();
        else SaveResumePoint();
        _store.Save();
        if (!_hasMedia) RefreshResumeCard();
        UpdateSettingsChoiceVisuals();
        FilmMotion.Reveal((Button)sender, 135, from: .6f);
    }

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        bool dark = ReferenceEquals(sender, DarkBtn);
        if (_store.Settings.DarkTheme == dark) return;
        _store.Settings.DarkTheme = dark;
        ApplyPalette();
        UpdateSettingsChoiceVisuals();
        UpdateAboutButtonUi();
        SyncWindowFrameTheme();
        _store.Save();
        FilmMotion.Reveal(SettingsSheet, 190, from: .7f);
    }

    private void ApplyPalette()
    {
        bool dark = _store.Settings.DarkTheme;
        RootGrid.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        var black = Color.FromArgb(255, 25, 29, 27);
        var white = Color.FromArgb(255, 248, 248, 245);
        Ink.Color = dark ? white : black;
        Paper.Color = dark ? black : white;
        BrushTextMid.Color = dark ? Color.FromArgb(255, 211, 215, 210) : Color.FromArgb(255, 68, 75, 71);
        BrushTextDim.Color = dark ? Color.FromArgb(255, 169, 175, 169) : Color.FromArgb(255, 98, 105, 100);
        BrushSecondaryCtaBg.Color = dark ? Color.FromArgb(26, 255, 255, 255) : Color.FromArgb(20, 20, 24, 22);
        BrushErrorText.Color = dark ? Color.FromArgb(255, 255, 198, 196) : Color.FromArgb(255, 144, 48, 38);
        UpdateCaptionTone();
        UpdateSheetOpacity();
    }

    private void UpdateSheetOpacity()
    {
        // Keep text opaque. Only the paper stock changes above the native acrylic mask.
        double opacity = 1 - Math.Pow(_store.Settings.FrostStrength / 100.0, 3) * .145;
        foreach (var brush in new Brush?[] { PlaylistTabHost.Background, TracksTabHost.Background, SettingsSheet.Background, ContextMenuCard.Background })
            if (brush is LinearGradientBrush gradient) gradient.Opacity = opacity;
    }

    private void UpdateCaptionTone()
    {
        var tone = _hasMedia ? Bright : BrushTextMid;
        TitleMark.Fill = _hasMedia ? Bright : Ink;
        CaptionLine.Fill = IconMaxSquare.BorderBrush = CaptionRestore.Stroke = CaptionClose.Stroke = CaptionSettings.Stroke = tone;
        WinMinBtn.Foreground = WinMaxBtn.Foreground = WinCloseBtn.Foreground = OscSettingsBtn.Foreground = tone;
    }

    private void LocalizeFilmControls()
    {
        ResumeLabel.Text = T("empty.resume");
        ToolTipService.SetToolTip(ForgetBtn, T("empty.forget"));
        SetAppearance.Text = T("set.appearance");
        LightBtn.Content = T("set.light");
        DarkBtn.Content = T("set.dark");
        SetMemory.Text = T("set.memory");
        ResumeOnBtn.Content = T("set.onlyLast");
        ResumeOffBtn.Content = T("set.off");
        ToolTipService.SetToolTip(OscTracksBtn, T("panel.tracks"));
        ToolTipService.SetToolTip(CloseMixerBtn, T("win.close"));
        ToolTipService.SetToolTip(LoadSubBtn, T("panel.loadSub"));
        ToolTipService.SetToolTip(DelayResetBtn, T("panel.resetDelay"));
        ToolTipService.SetToolTip(AudioCaption, T("panel.audio"));
        ToolTipService.SetToolTip(AudioMoreBtn, T("panel.allAudio"));
        ToolTipService.SetToolTip(SubMoreBtn, T("panel.allSubs"));
        ToolTipService.SetToolTip(SubCaption, T("panel.subtitles"));
        ToolTipService.SetToolTip(ScrollLeft, T("pl.left"));
        ToolTipService.SetToolTip(ScrollRight, T("pl.right"));
        NoAudio.Text = T("panel.noAudio");
        JumpLabel.Text = MoreLocate.Text = T("pl.return");
        MoreParent.Text = T("pl.up");
        MoreRemove.Text = T("pl.removeFromList");
        ToolTipService.SetToolTip(MoreBtn, T("pl.more"));
        ToolTipService.SetToolTip(BrowseBackBtn, T("pl.back") + " · Alt+←");
        ToolTipService.SetToolTip(BrowseForwardBtn, T("pl.forward") + " · Alt+→");
        ToolTipService.SetToolTip(ParentBtn, T("pl.up") + " · Backspace");
    }

    private void SettingsCard_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < 475;
        double w = e.NewSize.Width;
        ShotDirShortText.MaxWidth = Math.Clamp(w - 264, 70, 207);
        SetBoostSpeedLabel.MaxWidth = Math.Max(64, w - 243);
        SetHwdecLabel.MaxWidth = SetLangLabel.MaxWidth = Math.Max(64, w - 252);
        SetShotDirLabel.MaxWidth = Math.Max(64, w - ShotDirShortText.MaxWidth - 150);
        for (int i = 0; i < ShortcutsGrid.Children.Count; i++)
        {
            Grid.SetColumn((FrameworkElement)ShortcutsGrid.Children[i], compact ? 0 : i % 2);
            Grid.SetRow((FrameworkElement)ShortcutsGrid.Children[i], compact ? i : i / 2);
        }
        ShortcutsGrid.ColumnDefinitions[1].Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        ShortcutsGrid.ColumnSpacing = compact ? 0 : 24;
        ShortcutsGrid.RowSpacing = compact ? 10 : 18;
        UpdateFrostBarUi();
    }
}
