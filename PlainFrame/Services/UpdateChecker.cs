using System.Net.Http;
using System.Text.Json;
using PlainFrame.Models;

namespace PlainFrame.Services;

public static class UpdateChecker
{
    public const string RepoUrl = "https://github.com/kamacheng/plain-frame-player";
    private const string LatestReleaseApi = "https://api.github.com/repos/kamacheng/plain-frame-player/releases/latest";
    public const string AppVersion = "0.2.2";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    public static async Task<UpdateCheckResult> CheckAsync()
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi);
            req.Headers.Add("Accept", "application/vnd.github+json");
            req.Headers.Add("User-Agent", $"PlainFrame/{AppVersion}");

            using var res = await Http.SendAsync(req);
            if ((int)res.StatusCode == 404)
                return new UpdateCheckResult { Status = "latest", CurrentVersion = AppVersion };
            if (!res.IsSuccessStatusCode)
                return new UpdateCheckResult { Status = "error", CurrentVersion = AppVersion };

            string json = await res.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            string tag = doc.RootElement.TryGetProperty("tag_name", out var t) ? (t.GetString() ?? "").Trim() : "";
            string htmlUrl = doc.RootElement.TryGetProperty("html_url", out var u) ? (u.GetString() ?? "") : "";
            string latest = tag.TrimStart('v', 'V');

            if (!string.IsNullOrEmpty(latest) && CompareSemver(latest, AppVersion) > 0)
            {
                return new UpdateCheckResult
                {
                    Status = "available",
                    CurrentVersion = AppVersion,
                    LatestVersion = latest,
                    Url = htmlUrl.StartsWith(RepoUrl, StringComparison.OrdinalIgnoreCase)
                        ? htmlUrl
                        : $"{RepoUrl}/releases/latest"
                };
            }
            return new UpdateCheckResult { Status = "latest", CurrentVersion = AppVersion };
        }
        catch
        {
            return new UpdateCheckResult { Status = "error", CurrentVersion = AppVersion };
        }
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
