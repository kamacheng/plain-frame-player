using System.Text.Json;
using System.Text.Json.Serialization;

namespace PlainFrame.Models;

public sealed class UserSettings
{
    public bool DarkTheme { get; set; }
    public bool RememberLastVideo { get; set; } = true;
    public int FrostStrength { get; set; } = 50;
    public double LongPressSpeed { get; set; } = 3.0;
    public string ScreenshotDir { get; set; } = "";
    public string Hwdec { get; set; } = "auto"; // auto | auto-copy | no
    public string UiLanguage { get; set; } = "system"; // system | zh-CN | en
    public bool AlwaysOnTop { get; set; }
}

public sealed class WindowMemory
{
    public int Width { get; set; } = 1120;
    public int Height { get; set; } = 660;
    public int? X { get; set; }
    public int? Y { get; set; }
    public int Volume { get; set; } = 100;
    public bool Mute { get; set; }
    public string RepeatMode { get; set; } = "off"; // off | all | one
    public ResumePoint? LastVideo { get; set; }
    public string? LastOpenedDir { get; set; }
}

public sealed class ResumePoint
{
    public string Path { get; init; } = "";
    public double Position { get; init; }
    public double Duration { get; init; }
    public long ModifiedTicks { get; init; }
}

public sealed class StoredData
{
    public UserSettings Settings { get; set; } = new();
    public WindowMemory Window { get; set; } = new();
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(StoredData))]
internal sealed partial class AppSettingsJsonContext : JsonSerializerContext
{
}

/// <summary>
/// The single local resume point is replaced on file changes and discarded when disabled.
/// </summary>
public sealed class SettingsStore
{
    private readonly string _filePath;
    private StoredData _data;

    public UserSettings Settings => _data.Settings;
    public WindowMemory Window => _data.Window;

    public SettingsStore()
    {
#if REVIEW_UI
        string appData = Path.Combine(Views.MainWindow.ReviewDirectory, "preferences");
#else
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
#endif
        _filePath = Path.Combine(appData, "Plain Frame", "settings.json");
        _data = Load();
    }

    public static string DefaultScreenshotDir()
    {
        string pics = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        return Path.Combine(pics, "Plain Frame");
    }

    public string ResolveScreenshotDir()
    {
        return string.IsNullOrWhiteSpace(_data.Settings.ScreenshotDir)
            ? DefaultScreenshotDir()
            : _data.Settings.ScreenshotDir.Trim();
    }

    public RepeatMode GetRepeatMode() => _data.Window.RepeatMode switch
    {
        "all" => RepeatMode.All,
        "one" => RepeatMode.One,
        _ => RepeatMode.Off
    };

    public void SetRepeatMode(RepeatMode mode)
    {
        _data.Window.RepeatMode = mode switch
        {
            RepeatMode.All => "all",
            RepeatMode.One => "one",
            _ => "off"
        };
        Save();
    }

    public void Save()
    {
        Sanitize(_data);
        string pending = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            // Never truncate the existing profile if the process exits during a checkpoint.
            File.WriteAllText(pending, JsonSerializer.Serialize(_data, AppSettingsJsonContext.Default.StoredData));
            File.Move(pending, _filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            try { File.Delete(pending); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private StoredData Load()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                string json = File.ReadAllText(_filePath);
                var parsed = JsonSerializer.Deserialize(json, AppSettingsJsonContext.Default.StoredData);
                if (parsed is not null)
                {
                    parsed.Settings ??= new UserSettings();
                    parsed.Window ??= new WindowMemory();
                    Sanitize(parsed);
                    return parsed;
                }
            }
        }
        catch { /* fall back to defaults */ }

        var fresh = new StoredData();
        Sanitize(fresh);
        return fresh;
    }

    private static void Sanitize(StoredData d)
    {
        d.Settings.FrostStrength = Math.Clamp(d.Settings.FrostStrength, 0, 100);
        if (d.Settings.LongPressSpeed is < 1.25 or > 3.0) d.Settings.LongPressSpeed = 3.0;
        if (d.Settings.Hwdec is not ("auto" or "auto-copy" or "no")) d.Settings.Hwdec = "auto";
        if (d.Settings.UiLanguage is not ("system" or "zh-CN" or "en")) d.Settings.UiLanguage = "system";

        d.Window.Width = Math.Clamp(d.Window.Width, 380, 7680);
        d.Window.Height = Math.Clamp(d.Window.Height, 360, 4320);
        d.Window.Volume = Math.Clamp(d.Window.Volume, 0, 100);
        if (!d.Settings.RememberLastVideo || d.Window.LastVideo is not { } last ||
            string.IsNullOrWhiteSpace(last.Path) || !Path.IsPathFullyQualified(last.Path) ||
            !double.IsFinite(last.Position) || !double.IsFinite(last.Duration) ||
            last.Position < 1 || last.Duration <= last.Position)
            d.Window.LastVideo = null;
        if (d.Window.RepeatMode is not ("off" or "all" or "one")) d.Window.RepeatMode = "off";
        if (string.IsNullOrWhiteSpace(d.Window.LastOpenedDir)) d.Window.LastOpenedDir = null;
    }
}
