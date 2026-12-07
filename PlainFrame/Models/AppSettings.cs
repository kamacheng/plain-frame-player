using System.Text.Json;
using System.Text.Json.Serialization;

namespace PlainFrame.Models;

public sealed class UserSettings
{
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
    public int RightPanelWidth { get; set; } = 296;
    public string? LastOpenedDir { get; set; }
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
/// Pure local & stateless by design: persists only preferences and window geometry/volume/repeat/sidebar width.
/// NEVER records playback history or resume positions.
/// </summary>
public sealed class SettingsStore
{
    private readonly string _filePath;
    private StoredData _data;

    public UserSettings Settings => _data.Settings;
    public WindowMemory Window => _data.Window;

    public SettingsStore()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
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
        try
        {
            string? dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(_filePath, JsonSerializer.Serialize(_data, AppSettingsJsonContext.Default.StoredData));
        }
        catch { /* ignore transient I/O errors */ }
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
        d.Window.RightPanelWidth = Math.Clamp(d.Window.RightPanelWidth, 220, 480);
        if (d.Window.RepeatMode is not ("off" or "all" or "one")) d.Window.RepeatMode = "off";
        if (string.IsNullOrWhiteSpace(d.Window.LastOpenedDir)) d.Window.LastOpenedDir = null;
    }
}
