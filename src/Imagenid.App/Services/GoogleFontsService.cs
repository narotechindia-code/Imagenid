using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Imagenid.App.Services;

public sealed record GoogleFontInfo(string Family, string Category, bool IsInstalled);

public static class GoogleFontsService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(18) };
    private static List<(string Family, string Category)>? _remoteCatalog;

    private static readonly (string Family, string Category)[] CuratedFonts =
    [
        ("Poppins", "Sans Serif"),
        ("Montserrat", "Sans Serif"),
        ("Inter", "Sans Serif"),
        ("Roboto", "Sans Serif"),
        ("Open Sans", "Sans Serif"),
        ("Lato", "Sans Serif"),
        ("Plus Jakarta Sans", "Sans Serif"),
        ("DM Sans", "Sans Serif"),
        ("Space Grotesk", "Sans Serif"),
        ("Outfit", "Sans Serif"),
        ("Manrope", "Sans Serif"),
        ("Raleway", "Sans Serif"),
        ("Nunito", "Sans Serif"),
        ("Work Sans", "Sans Serif"),
        ("Sora", "Sans Serif"),
        ("Urbanist", "Sans Serif"),
        ("Bebas Neue", "Display"),
        ("Anton", "Display"),
        ("Oswald", "Display"),
        ("Archivo Black", "Display"),
        ("Syne", "Display"),
        ("Righteous", "Display"),
        ("Bangers", "Display"),
        ("Titan One", "Display"),
        ("Russo One", "Display"),
        ("Alfa Slab One", "Display"),
        ("Bungee", "Display"),
        ("Luckiest Guy", "Display"),
        ("Playfair Display", "Serif"),
        ("Merriweather", "Serif"),
        ("Lora", "Serif"),
        ("Cinzel", "Serif"),
        ("Cormorant Garamond", "Serif"),
        ("Bodoni Moda", "Serif"),
        ("Fraunces", "Serif"),
        ("Abril Fatface", "Display"),
        ("DM Serif Display", "Serif"),
        ("Libre Baskerville", "Serif"),
        ("Pacifico", "Handwriting"),
        ("Dancing Script", "Handwriting"),
        ("Caveat", "Handwriting"),
        ("Great Vibes", "Handwriting"),
        ("Permanent Marker", "Handwriting"),
        ("Lobster", "Display"),
        ("Satisfy", "Handwriting"),
        ("Sacramento", "Handwriting"),
        ("Kalam", "Handwriting"),
        ("Shadows Into Light", "Handwriting"),
        ("JetBrains Mono", "Monospace"),
        ("Fira Code", "Monospace"),
        ("Space Mono", "Monospace"),
        ("Source Code Pro", "Monospace"),
        ("IBM Plex Mono", "Monospace"),
        ("Roboto Mono", "Monospace")
    ];

    public static string SanitizeFileName(string family)
    {
        var s = family.Trim();
        foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return s.Replace(' ', '_');
    }

    public static string GetFontFilePath(string family) =>
        Path.Combine(AppPaths.CustomFontsDir, SanitizeFileName(family) + ".ttf");

    public static List<string> GetInstalledFontFamilies()
    {
        var list = new List<string>();
        try
        {
            foreach (var f in Directory.GetFiles(AppPaths.CustomFontsDir, "*.*"))
            {
                var ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext is ".ttf" or ".otf")
                    list.Add(Path.GetFileNameWithoutExtension(f).Replace('_', ' '));
            }
        }
        catch { }
        return list.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
    }

    public static byte[]? TryReadInstalledFontBytes(string family)
    {
        var ttf = GetFontFilePath(family);
        if (File.Exists(ttf)) return File.ReadAllBytes(ttf);
        var otf = Path.ChangeExtension(ttf, ".otf");
        if (File.Exists(otf)) return File.ReadAllBytes(otf);
        return null;
    }

    public static async Task<IReadOnlyList<GoogleFontInfo>> SearchFontsAsync(string query, string category = "All")
    {
        var installed = new HashSet<string>(GetInstalledFontFamilies(), StringComparer.OrdinalIgnoreCase);

        if (_remoteCatalog == null)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, "https://fonts.google.com/metadata/fonts");
                req.Headers.UserAgent.ParseAdd("Mozilla/5.0");
                var resp = await Http.SendAsync(req);
                resp.EnsureSuccessStatusCode();
                var raw = await resp.Content.ReadAsStringAsync();
                // Google strips XSS prefix ")]}'"
                int idx = raw.IndexOf('{');
                if (idx >= 0)
                {
                    using var doc = JsonDocument.Parse(raw[idx..]);
                    if (doc.RootElement.TryGetProperty("familyMetadataList", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        var fetched = new List<(string Family, string Category)>(arr.GetArrayLength());
                        foreach (var item in arr.EnumerateArray())
                        {
                            var fam = item.TryGetProperty("family", out var fp) ? fp.GetString() : null;
                            var cat = item.TryGetProperty("category", out var cp) ? cp.GetString() ?? "Sans Serif" : "Sans Serif";
                            if (!string.IsNullOrWhiteSpace(fam))
                                fetched.Add((fam, cat));
                        }
                        if (fetched.Count > 50) _remoteCatalog = fetched;
                    }
                }
            }
            catch
            {
                // Graceful fallback to curated offline catalog
            }
        }

        var source = _remoteCatalog ?? CuratedFonts.ToList();
        var q = (query ?? "").Trim();

        IEnumerable<(string Family, string Category)> filtered = source;
        if (!string.IsNullOrEmpty(category) && !string.Equals(category, "All", StringComparison.OrdinalIgnoreCase))
            filtered = filtered.Where(f => f.Category.Contains(category, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(q))
            filtered = filtered.Where(f => f.Family.Contains(q, StringComparison.OrdinalIgnoreCase));

        return filtered
            .OrderByDescending(f => installed.Contains(f.Family))
            .ThenBy(f => string.IsNullOrEmpty(q) ? 0 : (f.Family.StartsWith(q, StringComparison.OrdinalIgnoreCase) ? 0 : 1))
            .Take(80)
            .Select(f => new GoogleFontInfo(f.Family, f.Category, installed.Contains(f.Family)))
            .ToList();
    }

    public static async Task<(string Family, byte[] Bytes, string FilePath)> DownloadAndInstallAsync(string family)
    {
        var encoded = Uri.EscapeDataString(family).Replace("%20", "+");
        var cssUrls = new[]
        {
            $"https://fonts.googleapis.com/css2?family={encoded}:wght@700&display=swap",
            $"https://fonts.googleapis.com/css2?family={encoded}&display=swap"
        };

        string? fontUrl = null;
        foreach (var cssUrl in cssUrls)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, cssUrl);
                // Older / non-woff2 UA instructs Google Fonts CSS to return direct .ttf font files
                req.Headers.UserAgent.ParseAdd("python-requests/2.31.0");
                var resp = await Http.SendAsync(req);
                if (!resp.IsSuccessStatusCode) continue;
                var css = await resp.Content.ReadAsStringAsync();
                var m = Regex.Match(css, @"url\((https://[^)]+\.(?:ttf|otf))\)", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    fontUrl = m.Groups[1].Value;
                    break;
                }
            }
            catch { }
        }

        if (string.IsNullOrEmpty(fontUrl))
            throw new InvalidOperationException($"Could not locate a downloadable TTF file for '{family}'.");

        var bytes = await Http.GetByteArrayAsync(fontUrl);
        if (bytes.Length < 1024)
            throw new InvalidOperationException($"Downloaded font data for '{family}' was empty.");

        var ext = fontUrl.EndsWith(".otf", StringComparison.OrdinalIgnoreCase) ? ".otf" : ".ttf";
        var dest = Path.Combine(AppPaths.CustomFontsDir, SanitizeFileName(family) + ext);
        await File.WriteAllBytesAsync(dest, bytes);
        return (family, bytes, dest);
    }

    public static void DeleteInstalledFont(string family)
    {
        var ttf = GetFontFilePath(family);
        if (File.Exists(ttf)) File.Delete(ttf);
        var otf = Path.ChangeExtension(ttf, ".otf");
        if (File.Exists(otf)) File.Delete(otf);
    }
}
