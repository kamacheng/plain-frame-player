using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using PlainFrame.Models;

namespace PlainFrame.Services;

public static class UpdateChecker
{
    public const string RepoUrl = "https://github.com/kamacheng/plain-frame-player";
    private const string LatestReleaseApi = "https://api.github.com/repos/kamacheng/plain-frame-player/releases/latest";
    public static string AppVersion { get; } = typeof(UpdateChecker).Assembly.GetName().Version!.ToString(3);

    private static readonly HttpClient ApiHttp = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly HttpClient DownloadHttp = new() { Timeout = Timeout.InfiniteTimeSpan };

    public static async Task<UpdateCheckResult> CheckAsync()
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi);
            req.Headers.Add("Accept", "application/vnd.github+json");
            req.Headers.Add("User-Agent", $"PlainFrame/{AppVersion}");

            using var res = await ApiHttp.SendAsync(req);
            if ((int)res.StatusCode == 404)
                return new UpdateCheckResult { Status = "latest", CurrentVersion = AppVersion };
            if (!res.IsSuccessStatusCode)
                return new UpdateCheckResult { Status = "error", CurrentVersion = AppVersion };

            string json = await res.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string tag = root.TryGetProperty("tag_name", out var t) ? (t.GetString() ?? "").Trim() : "";
            string htmlUrl = root.TryGetProperty("html_url", out var u) ? (u.GetString() ?? "") : "";
            string latest = tag.TrimStart('v', 'V');

            string? setupUrl = null;
            long setupSize = 0;
            string? setupSha256 = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    string name = asset.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
                    if (!name.EndsWith("-setup.exe", StringComparison.OrdinalIgnoreCase)) continue;
                    string dl = asset.TryGetProperty("browser_download_url", out var d) ? (d.GetString() ?? "") : "";
                    if (!dl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) continue;

                    setupUrl = dl;
                    if (asset.TryGetProperty("size", out var sz) && sz.TryGetInt64(out long bytes))
                        setupSize = bytes;
                    if (asset.TryGetProperty("digest", out var dg))
                    {
                        string rawDigest = dg.GetString() ?? "";
                        if (rawDigest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                            setupSha256 = rawDigest.Substring("sha256:".Length).Trim().ToLowerInvariant();
                    }
                    break;
                }
            }

            if (!string.IsNullOrEmpty(latest) && CompareSemver(latest, AppVersion) > 0)
            {
                return new UpdateCheckResult
                {
                    Status = "available",
                    CurrentVersion = AppVersion,
                    LatestVersion = latest,
                    Url = htmlUrl.StartsWith(RepoUrl, StringComparison.OrdinalIgnoreCase)
                        ? htmlUrl
                        : $"{RepoUrl}/releases/latest",
                    SetupDownloadUrl = setupUrl,
                    SetupFileSize = setupSize,
                    SetupSha256 = setupSha256
                };
            }
            return new UpdateCheckResult { Status = "latest", CurrentVersion = AppVersion };
        }
        catch
        {
            return new UpdateCheckResult { Status = "error", CurrentVersion = AppVersion };
        }
    }

    public static async Task<string> DownloadSetupAsync(
        UpdateCheckResult info,
        IProgress<UpdateDownloadProgress>? progress,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(info.SetupDownloadUrl))
            throw new InvalidOperationException("Missing setup download URL.");

        string updateDir = Path.Combine(Path.GetTempPath(), "PlainFrame-update");
        Directory.CreateDirectory(updateDir);

        string safeVer = string.IsNullOrWhiteSpace(info.LatestVersion) ? "latest" : info.LatestVersion;
        string finalPath = Path.Combine(updateDir, $"PlainFrame-{safeVer}-setup.exe");
        string partPath = finalPath + ".part";

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, info.SetupDownloadUrl);
            req.Headers.Add("User-Agent", $"PlainFrame/{AppVersion}");

            using var res = await DownloadHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            res.EnsureSuccessStatusCode();

            long totalBytes = res.Content.Headers.ContentLength ?? info.SetupFileSize;
            long received = 0;

            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var remoteStream = await res.Content.ReadAsStreamAsync(ct))
            await using (var fileStream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                byte[] buffer = new byte[65536];
                var sw = Stopwatch.StartNew();
                long lastReportMs = 0;
                long lastSampleMs = 0;
                long lastSampleBytes = 0;
                double smoothedSpeed = 0;

                while (true)
                {
                    int read = await remoteStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
                    if (read <= 0) break;

                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                    hasher.AppendData(buffer, 0, read);
                    received += read;

                    long nowMs = sw.ElapsedMilliseconds;
                    if (nowMs - lastSampleMs >= 400)
                    {
                        double dt = (nowMs - lastSampleMs) / 1000.0;
                        double instSpeed = dt > 0 ? (received - lastSampleBytes) / dt : 0;
                        smoothedSpeed = smoothedSpeed <= 0 ? instSpeed : (smoothedSpeed * 0.65 + instSpeed * 0.35);
                        lastSampleMs = nowMs;
                        lastSampleBytes = received;
                    }

                    if (nowMs - lastReportMs >= 100)
                    {
                        lastReportMs = nowMs;
                        double speed = smoothedSpeed > 0 ? smoothedSpeed : (nowMs > 50 ? received * 1000.0 / nowMs : 0);
                        progress?.Report(new UpdateDownloadProgress(received, totalBytes, speed));
                    }
                }
            }

            if (totalBytes > 0 && received != totalBytes)
                throw new IOException("Incomplete download.");

            if (!string.IsNullOrEmpty(info.SetupSha256))
            {
                string actualHash = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
                if (!string.Equals(actualHash, info.SetupSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("SHA-256 verification failed.");
            }

            progress?.Report(new UpdateDownloadProgress(received, totalBytes > 0 ? totalBytes : received, 0));
            File.Move(partPath, finalPath, overwrite: true);
            return finalPath;
        }
        catch
        {
            try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }
            throw;
        }
    }

    public static bool TryResolveSelfUpdateTarget(out string installRoot, out bool isPortable)
    {
        installRoot = "";
        isPortable = false;
        try
        {
            string baseDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
            string folderName = Path.GetFileName(baseDir);
            string? parent = Path.GetDirectoryName(baseDir);
            if (!string.Equals(folderName, "app", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(parent))
                return false;

            if (!File.Exists(Path.Combine(parent, "PlainFrame.exe")))
                return false;

            installRoot = parent;
            isPortable = !File.Exists(Path.Combine(parent, "Uninstall.exe"));
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool LaunchDownloadedUpdater(string setupExePath)
    {
        if (!File.Exists(setupExePath)) return false;

        if (TryResolveSelfUpdateTarget(out string installRoot, out bool isPortable))
        {
            string portableFlag = isPortable ? " --portable" : "";
            string args = $"--update \"{installRoot}\" --wait-pid {Environment.ProcessId} --relaunch --cleanup-self{portableFlag}";
            var psi = new ProcessStartInfo
            {
                FileName = setupExePath,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            Process.Start(psi);
            return true;
        }

        // Dev build fallback: open setup UI normally instead of modifying bin/
        Process.Start(new ProcessStartInfo(setupExePath) { UseShellExecute = true });
        return false;
    }

    private static int CompareSemver(string a, string b)
    {
        int[] pa = a.Split('.').Select(s => int.TryParse(s, out int n) ? n : 0).ToArray();
        int[] pb = b.Split('.').Select(s => int.TryParse(s, out int n) ? n : 0).ToArray();
        int len = Math.Max(pa.Length, pb.Length);
        for (int i = 0; i < len; i++)
        {
            int da = i < pa.Length ? pa[i] : 0;
            int db = i < pb.Length ? pb[i] : 0;
            if (da != db) return da.CompareTo(db);
        }
        return 0;
    }
}
