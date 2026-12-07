namespace PlainFrame.Models;

public enum RepeatMode { Off, All, One }
public enum TimeFormat { Time, Timecode, Frame }
public enum RightPanelTab { Playlist, Tracks }
public enum SettingsTab { Settings, Shortcuts, About }
public enum OsdKind { Text, Boost, Frame }
public enum PlaylistSortMode { Name, Modified, Duration }

public sealed class TrackInfo
{
    public int Id { get; init; }
    public string Type { get; init; } = ""; // video | audio | sub
    public string? Title { get; init; }
    public string? Lang { get; init; }
    public string? Codec { get; init; }
    public bool Selected { get; init; }
    public bool External { get; init; }
    public bool Default { get; init; }
    public int? Channels { get; init; }

    public string DisplayLabel(int index)
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(Title)) parts.Add(Title);
        if (!string.IsNullOrWhiteSpace(Lang) &&
            (string.IsNullOrWhiteSpace(Title) || !Title.Contains(Lang, StringComparison.OrdinalIgnoreCase)))
        {
            parts.Add(Lang.ToUpperInvariant());
        }
        if (External) parts.Add("EXT");
        if (parts.Count == 0) parts.Add($"Track {index + 1}");
        return string.Join(" · ", parts);
    }

    public string CodecBadge()
    {
        if (string.IsNullOrWhiteSpace(Codec)) return "";
        return Codec.ToLowerInvariant() switch
        {
            "subrip" => "SRT",
            "ass" => "ASS",
            "hdmv_pgs_subtitle" => "PGS",
            "dvd_subtitle" => "VOB",
            "mov_text" => "TX3G",
            "webvtt" => "VTT",
            "truehd" => "TrueHD",
            "eac3" => "DD+",
            "ac3" => "DD",
            "dts" => "DTS",
            "aac" => "AAC",
            "flac" => "FLAC",
            "opus" => "Opus",
            _ => Codec.ToUpperInvariant()
        };
    }
}

public sealed class PlaylistItem
{
    public string Path { get; init; } = "";
    public string Name { get; init; } = "";
    public long ModifiedTicks { get; set; }
    public double Duration { get; set; }
}

public sealed class BrowseFolderItem
{
    public string Path { get; init; } = "";
    public string Name { get; init; } = "";
    public bool IsDrive { get; init; }
}

public sealed class OsdNotice
{
    public OsdKind Kind { get; init; } = OsdKind.Text;
    public string Text { get; init; } = "";
    public bool BoostForward { get; init; } = true;
    public double BoostRate { get; init; } = 3.0;
    public double TimePos { get; init; }
    public double Duration { get; init; }
    public double FrameNumber { get; init; }
    public double FrameCount { get; init; }
    public double Fps { get; init; }
}

public sealed class UpdateCheckResult
{
    public string Status { get; init; } = "latest"; // latest | available | error
    public string CurrentVersion { get; init; } = "0.3.0";
    public string? LatestVersion { get; init; }
    public string? Url { get; init; }
    public string? SetupDownloadUrl { get; init; }
    public long SetupFileSize { get; init; }
    public string? SetupSha256 { get; init; }
}

public readonly record struct UpdateDownloadProgress(long BytesReceived, long TotalBytes, double BytesPerSecond);
