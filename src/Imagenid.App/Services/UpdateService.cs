using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Diagnostics;

namespace Imagenid.App.Services;

public sealed record AppUpdateInfo(
    string LatestVersion,
    string ReleaseTitle,
    string DownloadUrl,
    string FileName,
    long FileSizeBytes,
    string HtmlUrl);

public static class UpdateService
{
    public const string CurrentVersion = "26.12.26";
    public const string RepoOwner = "narotechindia-code";
    public const string RepoName = "Imagenid";
    private const string LatestReleaseUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Imagenid-Updater/1.0");
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }

    public static async Task<AppUpdateInfo?> CheckForUpdateAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await Http.GetAsync(LatestReleaseUrl, ct);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            var latest = NormalizeVersion(tag);
            if (!IsNewerVersion(latest, CurrentVersion)) return null;

            var title = root.TryGetProperty("name", out var n) ? n.GetString() ?? $"Imagenid v{latest}" : $"Imagenid v{latest}";
            var htmlUrl = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "";

            string? dlUrl = null;
            string? fileName = null;
            long size = 0;

            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "";
                    if (name.Contains("setup", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        dlUrl = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                        fileName = name;
                        size = a.TryGetProperty("size", out var s) ? s.GetInt64() : 0;
                        break;
                    }
                }
            }

            if (string.IsNullOrEmpty(dlUrl) || string.IsNullOrEmpty(fileName)) return null;
            return new AppUpdateInfo(latest, title, dlUrl, fileName, size, htmlUrl);
        }
        catch
        {
            return null;
        }
    }

    public static async Task<string> DownloadAndLaunchInstallerAsync(
        AppUpdateInfo update,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        var outPath = Path.Combine(Path.GetTempPath(), update.FileName);
        using var resp = await Http.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        var total = resp.Content.Headers.ContentLength ?? update.FileSizeBytes;
        await using (var src = await resp.Content.ReadAsStreamAsync(ct))
        await using (var dst = File.Create(outPath))
        {
            var buf = new byte[81920];
            long received = 0;
            int read;
            while ((read = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, read), ct);
                received += read;
                if (total > 0)
                    progress?.Report(Math.Clamp((double)received / total, 0, 1));
            }
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = outPath,
            UseShellExecute = true
        });
        return outPath;
    }

    public static string NormalizeVersion(string raw)
    {
        var s = raw.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s[1..];
        return s;
    }

    public static bool IsNewerVersion(string latest, string current)
    {
        var a = ParseSegments(latest);
        var b = ParseSegments(current);
        int len = Math.Max(a.Length, b.Length);
        for (int i = 0; i < len; i++)
        {
            int av = i < a.Length ? a[i] : 0;
            int bv = i < b.Length ? b[i] : 0;
            if (av > bv) return true;
            if (av < bv) return false;
        }
        return false;
    }

    private static int[] ParseSegments(string ver) =>
        NormalizeVersion(ver)
            .Split(['.', '+', '-'], StringSplitOptions.RemoveEmptyEntries)
            .Select(p => int.TryParse(p, out var n) ? n : 0)
            .ToArray();
}
