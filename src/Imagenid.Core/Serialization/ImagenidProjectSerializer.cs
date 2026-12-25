using System.IO;
using System.IO.Compression;
using System.Text.Json;
using Imagenid.Core.Export;
using Imagenid.Core.Model;

namespace Imagenid.Core.Serialization;

public sealed class ImagenidManifest
{
    public string Format { get; set; } = "imagenid";
    public string FormatVersion { get; set; } = "1.0";
    public string AppVersion { get; set; } = "1.0.0";
    public string Title { get; set; } = "Untitled Project";
    public int Width { get; set; }
    public int Height { get; set; }
    public int Dpi { get; set; } = 96;
    public int ObjectCount { get; set; }
    public int AssetCount { get; set; }
    public DateTime SavedUtc { get; set; } = DateTime.UtcNow;
    public Dictionary<string, string> AssetIndex { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public static class ImagenidProjectSerializer
{
    public const string FileExtension = ".imagenid";

    public static void Save(ProjectDocument doc, string filePath, bool includeThumbnail = true)
    {
        doc.Metadata.ModifiedUtc = DateTime.UtcNow;
        doc.Metadata.FormatVersion = "1.0";
        doc.Metadata.AppVersion = "26.12.26";

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var tempPath = filePath + ".saving";
        if (File.Exists(tempPath)) File.Delete(tempPath);

        using (var fs = File.Create(tempPath))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var manifest = new ImagenidManifest
            {
                Title = doc.Metadata.Title,
                Width = doc.Width,
                Height = doc.Height,
                Dpi = doc.Dpi,
                ObjectCount = doc.Objects.Count,
                AssetCount = doc.Assets.Count,
                SavedUtc = DateTime.UtcNow
            };

            foreach (var (id, (ext, bytes)) in doc.Assets)
            {
                var safeExt = ext.StartsWith('.') ? ext : "." + ext;
                var entryPath = $"assets/{id}{safeExt}";
                manifest.AssetIndex[id] = entryPath;
                WriteBytes(zip, entryPath, bytes, CompressionLevel.NoCompression);
            }

            WriteJson(zip, "manifest.json", manifest);
            WriteJson(zip, "document.json", doc);

            if (includeThumbnail)
            {
                try
                {
                    var thumb = ProjectExporter.RenderThumbnailPng(doc, 320);
                    WriteBytes(zip, "thumbnail.png", thumb, CompressionLevel.NoCompression);
                }
                catch { /* Thumbnail is best-effort */ }
            }
        }

        File.Move(tempPath, filePath, overwrite: true);
    }

    public static ProjectDocument Load(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);

        var manifestEntry = zip.GetEntry("manifest.json")
            ?? throw new InvalidDataException("Not a valid .imagenid file: missing manifest.json");
        var docEntry = zip.GetEntry("document.json")
            ?? throw new InvalidDataException("Not a valid .imagenid file: missing document.json");

        ImagenidManifest manifest;
        using (var ms = manifestEntry.Open())
        {
            manifest = JsonSerializer.Deserialize<ImagenidManifest>(ms, DocumentJson.Options)
                ?? throw new InvalidDataException("Invalid manifest.json");
        }

        ProjectDocument doc;
        using (var ds = docEntry.Open())
        {
            doc = JsonSerializer.Deserialize<ProjectDocument>(ds, DocumentJson.Options)
                ?? throw new InvalidDataException("Invalid document.json");
        }

        foreach (var (id, entryPath) in manifest.AssetIndex)
        {
            var entry = zip.GetEntry(entryPath);
            if (entry == null) continue;
            using var es = entry.Open();
            using var ms = new MemoryStream();
            es.CopyTo(ms);
            var ext = Path.GetExtension(entryPath);
            doc.Assets[id] = (string.IsNullOrEmpty(ext) ? ".bin" : ext.ToLowerInvariant(), ms.ToArray());
        }

        return doc;
    }

    public static byte[]? ReadThumbnail(string filePath)
    {
        if (!File.Exists(filePath)) return null;
        try
        {
            using var fs = File.OpenRead(filePath);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
            var entry = zip.GetEntry("thumbnail.png");
            if (entry == null) return null;
            using var es = entry.Open();
            using var ms = new MemoryStream();
            es.CopyTo(ms);
            return ms.ToArray();
        }
        catch { return null; }
    }

    private static void WriteJson<T>(ZipArchive zip, string entryName, T value)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var stream = entry.Open();
        JsonSerializer.Serialize(stream, value, DocumentJson.Options);
    }

    private static void WriteBytes(ZipArchive zip, string entryName, byte[] data, CompressionLevel level)
    {
        var entry = zip.CreateEntry(entryName, level);
        using var stream = entry.Open();
        stream.Write(data, 0, data.Length);
    }
}
