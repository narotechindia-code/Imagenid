using System.Net.Http;
using System.Text.Json;

namespace Imagenid.App.Services;

public sealed record ImageSearchResult(
    string Title,
    string ImageUrl,
    string ThumbnailUrl,
    int Width,
    int Height,
    string Source);

public static class ImageSearchService
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Imagenid/1.1 (NaroTech Studio; Windows 11)");
        return c;
    }

    public static bool HasGoogleApiConfig() =>
        !string.IsNullOrWhiteSpace(App.Database.GetPreference("google_cse_key")) &&
        !string.IsNullOrWhiteSpace(App.Database.GetPreference("google_cse_cx"));

    public static async Task<(List<ImageSearchResult> Results, string ProviderUsed)> SearchAsync(string query, int limit = 20, CancellationToken ct = default)
    {
        query = query.Trim();
        if (string.IsNullOrEmpty(query)) return ([], "None");

        var apiKey = App.Database.GetPreference("google_cse_key")?.Trim();
        var cx = App.Database.GetPreference("google_cse_cx")?.Trim();

        if (!string.IsNullOrEmpty(apiKey) && !string.IsNullOrEmpty(cx))
        {
            try
            {
                var gResults = await SearchGoogleCseAsync(query, apiKey, cx, Math.Clamp(limit, 1, 10), ct);
                if (gResults.Count > 0) return (gResults, "Google Images API");
            }
            catch { /* Fall through cleanly to built-in provider */ }
        }

        var wResults = await SearchWikimediaAsync(query, limit, ct);
        return (wResults, "Wikimedia Commons");
    }

    private static async Task<List<ImageSearchResult>> SearchGoogleCseAsync(string query, string apiKey, string cx, int num, CancellationToken ct)
    {
        var url = $"https://www.googleapis.com/customsearch/v1?key={Uri.EscapeDataString(apiKey)}&cx={Uri.EscapeDataString(cx)}&q={Uri.EscapeDataString(query)}&searchType=image&num={num}&safe=active";
        var json = await Http.GetStringAsync(url, ct);
        using var doc = JsonDocument.Parse(json);
        var list = new List<ImageSearchResult>();
        if (!doc.RootElement.TryGetProperty("items", out var items)) return list;

        foreach (var item in items.EnumerateArray())
        {
            var title = item.TryGetProperty("title", out var t) ? t.GetString() ?? "Image" : "Image";
            var link = item.TryGetProperty("link", out var l) ? l.GetString() ?? "" : "";
            var thumb = link;
            int w = 0, h = 0;
            if (item.TryGetProperty("image", out var img))
            {
                if (img.TryGetProperty("thumbnailLink", out var tl)) thumb = tl.GetString() ?? link;
                if (img.TryGetProperty("width", out var wv)) w = wv.GetInt32();
                if (img.TryGetProperty("height", out var hv)) h = hv.GetInt32();
            }
            if (!string.IsNullOrEmpty(link))
                list.Add(new ImageSearchResult(title, link, thumb, w, h, "Google Images"));
        }
        return list;
    }

    private static async Task<List<ImageSearchResult>> SearchWikimediaAsync(string query, int limit, CancellationToken ct)
    {
        var url =
            $"https://commons.wikimedia.org/w/api.php?action=query&format=json&generator=search" +
            $"&gsrsearch={Uri.EscapeDataString(query + " filetype:bitmap")}" +
            $"&gsrnamespace=6&gsrlimit={Math.Clamp(limit, 1, 24)}" +
            $"&prop=imageinfo&iiprop=url|size|mime&iiurlwidth=360";

        var json = await Http.GetStringAsync(url, ct);
        using var doc = JsonDocument.Parse(json);
        var list = new List<ImageSearchResult>();
        if (!doc.RootElement.TryGetProperty("query", out var q) || !q.TryGetProperty("pages", out var pages))
            return list;

        foreach (var prop in pages.EnumerateObject())
        {
            var page = prop.Value;
            if (!page.TryGetProperty("imageinfo", out var infoArr) || infoArr.GetArrayLength() == 0) continue;
            var info = infoArr[0];
            var mime = info.TryGetProperty("mime", out var m) ? m.GetString() ?? "" : "";
            if (!mime.StartsWith("image/") || mime.Contains("svg")) continue;

            var fullUrl = info.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
            var thumbUrl = info.TryGetProperty("thumburl", out var tu) ? tu.GetString() ?? fullUrl : fullUrl;
            int w = info.TryGetProperty("width", out var wv) ? wv.GetInt32() : 0;
            int h = info.TryGetProperty("height", out var hv) ? hv.GetInt32() : 0;
            var rawTitle = page.TryGetProperty("title", out var t) ? t.GetString() ?? "Image" : "Image";
            if (rawTitle.StartsWith("File:", StringComparison.OrdinalIgnoreCase))
                rawTitle = rawTitle[5..];

            if (!string.IsNullOrEmpty(fullUrl))
                list.Add(new ImageSearchResult(rawTitle, fullUrl, thumbUrl, w, h, "Wikimedia"));
        }
        return list;
    }

    public static async Task<byte[]> DownloadImageBytesAsync(string url, CancellationToken ct = default)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        if (resp.Content.Headers.ContentLength is long len && len > 25 * 1024 * 1024)
            throw new InvalidOperationException("Image exceeds 25 MB limit.");
        var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
        if (bytes.Length > 25 * 1024 * 1024)
            throw new InvalidOperationException("Image exceeds 25 MB limit.");
        return bytes;
    }
}
