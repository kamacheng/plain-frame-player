using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Editing;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace PlainFrame.Services;

/// <summary>UI-thread, bounded in-memory stills. No extra process or Plain Frame image cache on disk.</summary>
internal static class FilmStills
{
    private const int Capacity = 48;
    private static readonly Dictionary<string, BitmapImage> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> Keys = new();
    private static readonly SemaphoreSlim Slots = new(2);

    public static async Task<BitmapImage?> GetAsync(string path, long ticks, Func<bool> current, double? position = null)
    {
        var key = $"{path}|{ticks}";
        if (position == null && Cache.TryGetValue(key, out var hit)) return hit;
        await Slots.WaitAsync();
        try
        {
            if (!current()) return null;
            if (position == null && Cache.TryGetValue(key, out hit)) return hit;
            var file = await StorageFile.GetFileFromPathAsync(path);
            if (!current()) return null;
            var image = new BitmapImage();
            if (position == null)
            {
                try
                {
                    using var thumbnail = await file.GetThumbnailAsync(ThumbnailMode.VideosView, 384, ThumbnailOptions.ResizeThumbnail);
                    if (thumbnail is { Type: ThumbnailType.Image, Size: > 0 })
                    {
                        await image.SetSourceAsync(thumbnail);
                        return Remember(key, image);
                    }
                }
                catch { /* An unregistered shell handler can still have a working media decoder. */ }
            }
            if (!current()) return null;
            try
            {
                var clip = await MediaClip.CreateFromFileAsync(file);
                var composition = new MediaComposition();
                composition.Clips.Add(clip);
                double length = clip.OriginalDuration.TotalSeconds;
                var time = TimeSpan.FromSeconds(Math.Clamp(position ?? length * .15, 0, Math.Max(0, length - .1)));
                int width = position != null ? 960 : 384;
                using var frame = await composition.GetThumbnailAsync(time, width, 0, VideoFramePrecision.NearestFrame);
                await image.SetSourceAsync(frame);
                return position != null ? image : Remember(key, image);
            }
            catch when (position != null)
            {
                using var thumbnail = await file.GetThumbnailAsync(ThumbnailMode.VideosView, 768, ThumbnailOptions.ResizeThumbnail);
                if (thumbnail is not { Type: ThumbnailType.Image, Size: > 0 }) return null;
                await image.SetSourceAsync(thumbnail);
                return image;
            }
        }
        catch { return null; } // Inaccessible media retains the neutral film mark.
        finally { Slots.Release(); }
    }

    private static BitmapImage Remember(string key, BitmapImage image)
    {
        if (!Cache.ContainsKey(key)) Keys.Enqueue(key);
        Cache[key] = image;
        while (Keys.Count > Capacity) Cache.Remove(Keys.Dequeue());
        return image;
    }
}
