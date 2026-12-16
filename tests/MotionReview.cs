// Optional off-screen presentation of the real controls on a decoded fixture frame.
// A running stopwatch samples the same rendering events as a normal window. No UI image is tweened.
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using PlainFrame.Models;
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Path = System.IO.Path;

namespace PlainFrame.Views;

public sealed partial class MainWindow
{
    private async Task ReviewMotion()
    {
        _store.Settings.UiLanguage = "zh-CN";
        _store.Settings.DarkTheme = false;
        _store.Settings.RememberLastVideo = true;
        ForgetResumePoint();
        ApplyPalette();
        ApplyLocalization();
        UpdateSettingsChoiceVisuals();
        OpenPaths([Path.Combine(FilmFolder, "黑沙滩.mkv")], false);
        await WaitUntil(() => _mediaReady && _tracks.Count >= 5 && _duration > 20, "Motion fixture ready");
        SetVolume(66);
        _mpv.SetPropertyFlag("pause", true);
        SeekAbsolute(14.1, false);
        await WaitUntil(() => _isPaused && Math.Abs(_timePos - 14.1) < .5, "Motion fixture paused");
        await ResizeForReview(1024, 576);
        await DecodedBackground(false);
        _volNumTimer.Stop();
        VolNumText.Opacity = 0;
        // Warm the same thumbnail provider used for the strip before capturing transitions.
        foreach (var item in _playlist)
            await Services.FilmStills.GetAsync(item.Path, item.ModifiedTicks, () => true);
        ReturnToEmptyState();
        await WaitUntil(() => ResumeImage.ImageSource != null, "Film cover loaded");
        await Task.Delay(430);
        Require(RootGrid.ActualWidth == 1024 && RootGrid.ActualHeight == 576, "Fixed recording canvas");

        const int fps = 30;
        string path = Path.Combine(ReviewDirectory, "PlainFrame-preview.mp4");
        var start = new ProcessStartInfo("ffmpeg")
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true, RedirectStandardError = true
        };
        foreach (var part in new[] { "-hide_banner", "-loglevel", "error", "-y", "-f", "rawvideo",
            "-pixel_format", "bgra", "-video_size", "1024x576", "-framerate", fps.ToString(), "-i", "pipe:0",
            "-an", "-c:v", "libx264", "-threads", "3", "-preset", "veryfast", "-crf", "15", "-pix_fmt", "yuv420p",
            "-movflags", "+faststart", path }) start.ArgumentList.Add(part);
        using var encoder = Process.Start(start) ?? throw new InvalidOperationException("ffmpeg is not available");
        var diagnostic = encoder.StandardError.ReadToEndAsync();
        using var stream = encoder.StandardInput.BaseStream;
        int frames = 0;
        var transitions = new HashSet<string>();
        void CheckMotion(string part, AnimChannel animation)
        {
            if (animation.Active && animation.Current > .001 && animation.Current < .999) transitions.Add(part);
        }

        async Task Show(string name, int milliseconds, bool live = false)
        {
            int target = (int)Math.Round(milliseconds * fps / 1000d);
            int sent = 0;
            byte[]? pixels = null;
            var watch = Stopwatch.StartNew();
            while (sent < target)
            {
                int t = (int)watch.ElapsedMilliseconds;
                if (pixels == null || live || t < 550 || HasActiveAnimation())
                {
                    CheckMotion("home", _animHome);
                    CheckMotion("transport", _animOsc);
                    CheckMotion("trays", _animSidebar);
                    CheckMotion("adjust", _animAdjust);
                    CheckMotion("settings", _animSettings);
                    var image = new RenderTargetBitmap();
                    await image.RenderAsync(RootGrid, 1024, 576);
                    pixels = (await image.GetPixelsAsync()).ToArray();
                    if (pixels.Length != 1024 * 576 * 4) throw new InvalidOperationException("Unexpected video frame bounds.");
                }
                int end = Math.Clamp((int)(watch.Elapsed.TotalSeconds * fps) + 1, sent + 1, target);
                for (; sent < end; sent++)
                {
                    await stream.WriteAsync(pixels);
                    frames++;
                }
                int delay = (int)(sent * 1000d / fps - watch.Elapsed.TotalMilliseconds);
                if (delay > 0) await Task.Delay(delay);
            }
            Record($"Motion {name} at {frames / (double)fps:0.00}s");
        }

        try
        {
            await Show("resume", 1600);
            Resume_Click(ResumeArtBtn, new RoutedEventArgs());
            PeekTitleBar(32000);
            ShowOsc(4500);
            await Show("open", 1700, true);
            _mpv.SetPropertyFlag("pause", true);
            await Show("pause", 800);
            SetRightTab(RightPanelTab.Playlist);
            SetRightOpen(true);
            await Show("queue", 1550);
            NavigateBrowseDir(Path.Combine(FilmFolder, "冰岛", "南岸"));
            await Show("browse", 1350);
            GoToParent();
            await Show("up", 1250);
            JumpBackToPlayingDir();
            await Show("return", 1100);
            SetRightOpen(false);
            ShowOsc(4000);
            await Show("controls", 950);
            SetRightTab(RightPanelTab.Tracks);
            SetRightOpen(true);
            SetSubDelay(.2);
            await Show("tracks in", 300);
            await DecodedBackground(true);
            await Show("tracks", 1150);
            Track_Click(AudioTracksStack.Children[1], new RoutedEventArgs());
            await Show("audio", 850);
            Track_Click(SubTracksStack.Children[1], new RoutedEventArgs());
            await Show("switch subtitles", 210);
            await DecodedBackground(true);
            await Show("subtitles", 920);
            await DecodedBackground(false);
            AdjustToggleBtn_Click(AdjustToggleBtn, new RoutedEventArgs());
            await Show("adjust", 1450);
            AdjustToggleBtn_Click(AdjustToggleBtn, new RoutedEventArgs());
            await Show("collapse", 600);
            SetSettingsOpen(true);
            await Show("settings", 1550);
            Theme_Click(DarkBtn, new RoutedEventArgs());
            await Show("dark", 1300);
            SetSettingsOpen(false);
            SetRightTab(RightPanelTab.Playlist);
            SetRightOpen(true);
            await Show("dark queue", 1500);
            SetRightOpen(false);
            await Show("clear", 550);
            ReturnToEmptyState();
            await Show("home", 1900, true);
        }
        finally
        {
            stream.Close();
            await encoder.WaitForExitAsync();
        }
        Require(encoder.ExitCode == 0, "Video export " + await diagnostic);
        Require(transitions.Count == 5, "Intermediate motion observed in " + string.Join(", ", transitions));
        Record("PASS motion " + path);
        PerformFastShutdown();
    }
}
