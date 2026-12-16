using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PlainFrame.Localization;
using PlainFrame.Models;
using Windows.Foundation;

namespace PlainFrame.Views;

public sealed partial class MainWindow
{
    private int _subtitleMargin = -1;
    private bool _animateTrackChange;

    private void UpdateSubtitleClearance(bool force = false)
    {
        if (!_mediaReady || !_hasMedia || RootGrid.ActualHeight < 100 || !_mpv.IsInitialized) return;
        // mpv's text subtitle margin uses a virtual 720-pixel canvas. Preserve the user's sub-pos.
        var height = RootGrid.ActualHeight;
        double tray = _rightOpen ? SidebarPanel.ActualHeight + SidebarPanel.Margin.Bottom + 12 : 0;
        double transport = _oscShown ? OscHeight + OscCapsule.Margin.Bottom + 8 : 0;
        int margin = Math.Clamp((int)Math.Round(Math.Max(tray, transport) * 720 / height), 22, 566);
        if (!force && _subtitleMargin == margin) return;
        _subtitleMargin = margin;
        _mpv.SetPropertyLong("sub-margin-y", margin);
    }

    // mpv can keep the same track IDs across a file change without sending a new aid/sid event.
    private void ReadTracksFromPlayer()
    {
        _tracks = _mpv.ReadTrackList();
        _aid = _tracks.FirstOrDefault(t => t.Type == "audio" && t.Selected)?.Id;
        _sid = _tracks.FirstOrDefault(t => t.Type == "sub" && t.Selected)?.Id;
        RebuildTracksUi();
    }

    private void RebuildTracksUi()
    {
        if (!_rightOpen || _rightTab != RightPanelTab.Tracks) return;
        var audio = _tracks.Where(t => t.Type == "audio").ToList();
        var subs = _tracks.Where(t => t.Type == "sub").ToList();
        NoAudio.Visibility = VisibleIf(audio.Count == 0);
        AdjAudioDelayRow.Visibility = VisibleIf(audio.Count > 0);
        RenderChoices(AudioTracksStack, audio, true, _aid ?? audio.FirstOrDefault(t => t.Selected)?.Id);
        RenderChoices(SubTracksStack, subs, false, _sid);
        _animateTrackChange = false;
        DispatcherQueue.TryEnqueue(() =>
        {
            FitTrackChoices(AudioTracksStack);
            FitTrackChoices(SubTracksStack);
        });
    }

    private void RenderChoices(StackPanel host, List<TrackInfo> tracks, bool audio, int? selected)
    {
        var template = (DataTemplate)TracksTabHost.Resources["TrackOption"];
        int count = tracks.Count + (audio ? 0 : 1);
        while (host.Children.Count > count) host.Children.RemoveAt(host.Children.Count - 1);
        for (int i = 0; i < count; i++)
        {
            TrackInfo? track = i < tracks.Count ? tracks[i] : null;
            if (i == host.Children.Count) host.Children.Add((Button)template.LoadContent());
            var chip = (Button)host.Children[i];
            bool active = track == null ? selected is not > 0 : selected == track.Id;
            bool changed = active && chip.Background != Ink;
            string title = track == null ? T("panel.none") : TrackTitle(track, i);
            string detail = track == null ? "" : audio ? AudioInfo(track) : track.External ? T("panel.ext") : "";
            chip.Tag = track;
            ApplyChoiceStyle(chip, active);
            var name = (TextBlock)chip.FindName("TrackName");
            var meta = (TextBlock)chip.FindName("TrackCodec");
            name.Text = title;
            name.FontWeight = active ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
            meta.Text = detail;
            meta.Visibility = VisibleIf(detail.Length > 0);
            string hint = string.Join(" · ", new[] { title, detail, track?.Lang, track?.Title }
                .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
            ToolTipService.SetToolTip(chip, hint);
            AutomationProperties.SetName(chip, hint);
            if (active && changed && _animateTrackChange) FilmMotion.Reveal(chip, 145, 0, 2, .58f);
        }
        FitTrackChoices(host);
    }

    private void Tracks_SizeChanged(object sender, SizeChangedEventArgs e) => FitTrackChoices((StackPanel)sender);

    // Keep a contiguous run of whole chips around the active track. The overflow menu
    // shares the row's existing bounds, so opening it never squeezes the captions or Add button.
    private void FitTrackChoices(StackPanel host)
    {
        if (!_rightOpen || _rightTab != RightPanelTab.Tracks || host.ActualWidth <= 0) return;
        var more = host == AudioTracksStack ? AudioMoreBtn : SubMoreBtn;
        double available = host.ActualWidth;
        int count = host.Children.Count;
        double total = Math.Max(0, count - 1) * host.Spacing;
        int active = 0;
        for (int i = 0; i < count; i++)
        {
            var chip = (Button)host.Children[i];
            chip.Visibility = Visibility.Visible;
            chip.MaxWidth = available;
            chip.Measure(new Size(available, 32));
            total += chip.DesiredSize.Width;
            if (chip.Background == Ink) active = i;
        }
        bool overflow = total > available + .5;
        more.Visibility = VisibleIf(overflow);
        if (!overflow) return;

        double space = Math.Max(1, available - more.Width - host.Spacing);
        ((Button)host.Children[active]).MaxWidth = space;
        space -= host.Children[active].DesiredSize.Width;
        int first = active, last = active;
        while (first > 0 && host.Children[first - 1].DesiredSize.Width + host.Spacing <= space)
            space -= host.Children[--first].DesiredSize.Width + host.Spacing;
        while (last + 1 < count && host.Children[last + 1].DesiredSize.Width + host.Spacing <= space)
            space -= host.Children[++last].DesiredSize.Width + host.Spacing;
        for (int i = 0; i < count; i++)
            host.Children[i].Visibility = VisibleIf(i >= first && i <= last);
    }

    private void TrackMenu_Opening(object sender, object args)
    {
        var flyout = (MenuFlyout)sender;
        var host = flyout == AudioOptions ? AudioTracksStack : SubTracksStack;
        var template = (DataTemplate)TracksTabHost.Resources["TrackMenuItem"];
        flyout.Items.Clear();
        foreach (Button chip in host.Children)
        {
            var item = (ToggleMenuFlyoutItem)template.LoadContent();
            item.Text = AutomationProperties.GetName(chip);
            item.Tag = chip.Tag;
            item.IsChecked = chip.Background == Ink;
            flyout.Items.Add(item);
        }
    }

    private void Track_Click(object sender, RoutedEventArgs e)
    {
        _animateTrackChange = true;
        var track = ((FrameworkElement)sender).Tag as TrackInfo;
        if (track?.Type == "audio") SetAudioTrack(track.Id);
        else SetSubTrack(track?.Id);
    }

    private string TrackTitle(TrackInfo track, int index)
    {
        if (!string.IsNullOrWhiteSpace(track.Title)) return track.Title.Trim();
        bool zh = I18n.IsChinese(_store.Settings.UiLanguage);
        string language = track.Lang?.ToLowerInvariant() ?? "";
        return language switch
        {
            "zh-hans" or "chs" or "zh-cn" => zh ? "简体中文" : "Simplified Chinese",
            "zh-hant" or "cht" or "zh-tw" => zh ? "繁體中文" : "Traditional Chinese",
            "chi" or "zho" or "zh" => zh ? "中文" : "Chinese",
            "en" or "eng" => zh && track.Type == "audio" ? "英语" : "English",
            "ja" or "jpn" => zh ? "日语" : "Japanese",
            "ko" or "kor" => zh ? "韩语" : "Korean",
            "" or "und" => T(track.Type == "audio" ? "panel.track" : "panel.sub", ("n", index + 1)),
            _ => language.ToUpperInvariant()
        };
    }

    private static string AudioInfo(TrackInfo track)
    {
        string codec = track.Codec?.ToLowerInvariant() switch
        {
            "ac3" => "AC-3", "eac3" => "E-AC-3", _ => track.CodecBadge()
        };
        string channels = track.Channels switch { 1 => "1.0", 2 => "2.0", 6 => "5.1", 8 => "7.1", > 0 => $"{track.Channels}ch", _ => "" };
        return (codec + " " + channels).Trim();
    }
}
