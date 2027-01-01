using System.IO;
using Imagenid.Core.Model;
using Imagenid.Core.Rendering;
using SkiaSharp;

namespace Imagenid.Core.Export;

public enum ExportImageFormat
{
    Png,
    Jpeg,
    WebP,
    Ico,
    Pdf
}

public sealed class ExportOptions
{
    public ExportImageFormat Format { get; set; } = ExportImageFormat.Png;
    public int Width { get; set; } = 1080;
    public int Height { get; set; } = 1080;
    public int Quality { get; set; } = 95; // 1..100
    public int Dpi { get; set; } = 96;
    public bool TransparentBackground { get; set; }
    public ColorRgba FallbackBackground { get; set; } = ColorRgba.White;
}

public static class ProjectExporter
{
    public static byte[] RenderToBytes(ProjectDocument doc, ExportOptions options)
    {
        if (options.Format == ExportImageFormat.Ico)
            return RenderIcoBytes(doc, options.TransparentBackground);
        if (options.Format == ExportImageFormat.Pdf)
            return RenderPdfBytes(doc, options);

        int outW = Math.Clamp(options.Width, 16, 16384);
        int outH = Math.Clamp(options.Height, 16, 16384);

        var info = new SKImageInfo(outW, outH, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var surface = SKSurface.Create(info);
        var canvas = surface.Canvas;

        bool allowAlpha = options.Format is ExportImageFormat.Png or ExportImageFormat.WebP;
        if (options.TransparentBackground && allowAlpha)
            canvas.Clear(SKColors.Transparent);
        else if (doc.Background.IsTransparent && !allowAlpha)
            canvas.Clear(options.FallbackBackground.ToSKColor());
        else
            canvas.Clear(SKColors.Transparent);

        float scaleX = (float)outW / Math.Max(1, doc.Width);
        float scaleY = (float)outH / Math.Max(1, doc.Height);
        canvas.Scale(scaleX, scaleY);

        var cloneDoc = doc.CloneStructureOnly();
        if (options.TransparentBackground && allowAlpha)
            cloneDoc.Background.IsTransparent = true;

        using var renderer = new SceneRenderer();
        renderer.RenderDocument(canvas, cloneDoc, new RenderOptions { IsExport = true, ShowCheckerboard = false });

        // For JPEG on a transparent document, composite over fallback color cleanly
        if (!allowAlpha && doc.Background.IsTransparent)
        {
            using var finalSurface = SKSurface.Create(info);
            finalSurface.Canvas.Clear(options.FallbackBackground.ToSKColor());
            using var snap = surface.Snapshot();
            finalSurface.Canvas.DrawImage(snap, 0, 0);
            return Encode(finalSurface, options);
        }

        return Encode(surface, options);
    }

    public static void ExportToFile(ProjectDocument doc, ExportOptions options, string filePath)
    {
        var bytes = RenderToBytes(doc, options);
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllBytes(filePath, bytes);
    }

    public static byte[] RenderThumbnailPng(ProjectDocument doc, int maxSize = 320)
    {
        float scale = Math.Min((float)maxSize / Math.Max(1, doc.Width), (float)maxSize / Math.Max(1, doc.Height));
        int w = Math.Max(16, (int)MathF.Round(doc.Width * scale));
        int h = Math.Max(16, (int)MathF.Round(doc.Height * scale));
        return RenderToBytes(doc, new ExportOptions
        {
            Format = ExportImageFormat.Png,
            Width = w,
            Height = h,
            Quality = 90,
            TransparentBackground = doc.Background.IsTransparent
        });
    }

    private static byte[] Encode(SKSurface surface, ExportOptions options)
    {
        using var image = surface.Snapshot();
        var fmt = options.Format switch
        {
            ExportImageFormat.Jpeg => SKEncodedImageFormat.Jpeg,
            ExportImageFormat.WebP => SKEncodedImageFormat.Webp,
            _ => SKEncodedImageFormat.Png
        };
        using var data = image.Encode(fmt, Math.Clamp(options.Quality, 1, 100));
        return data.ToArray();
    }

    private static byte[] RenderPdfBytes(ProjectDocument doc, ExportOptions options)
    {
        float pageW = Math.Clamp(options.Width, 64, 16384) * 72f / Math.Clamp(options.Dpi, 36, 600);
        float pageH = Math.Clamp(options.Height, 64, 16384) * 72f / Math.Clamp(options.Dpi, 36, 600);
        using var ms = new MemoryStream();
        using (var pdf = SKDocument.CreatePdf(ms, new SKDocumentPdfMetadata
        {
            Title = doc.Metadata.Title,
            Creator = "Imagenid",
            RasterDpi = Math.Clamp(options.Dpi, 72, 600)
        }))
        {
            var canvas = pdf.BeginPage(pageW, pageH);
            if (!options.TransparentBackground && doc.Background.IsTransparent)
                canvas.Clear(options.FallbackBackground.ToSKColor());
            canvas.Scale(pageW / Math.Max(1, doc.Width), pageH / Math.Max(1, doc.Height));
            var cloneDoc = doc.CloneStructureOnly();
            using var renderer = new SceneRenderer();
            renderer.RenderDocument(canvas, cloneDoc, new RenderOptions { IsExport = true, ShowCheckerboard = false });
            pdf.EndPage();
            pdf.Close();
        }
        return ms.ToArray();
    }

    private static byte[] RenderIcoBytes(ProjectDocument doc, bool transparent)
    {
        int[] sizes = [16, 32, 48, 64, 128, 256];
        var pngFrames = new List<(int Size, byte[] Data)>(sizes.Length);
        foreach (var sz in sizes)
        {
            var data = RenderToBytes(doc, new ExportOptions
            {
                Format = ExportImageFormat.Png,
                Width = sz,
                Height = sz,
                Quality = 100,
                TransparentBackground = transparent
            });
            pngFrames.Add((sz, data));
        }

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write((ushort)0); // reserved
        bw.Write((ushort)1); // ICO type
        bw.Write((ushort)pngFrames.Count);

        int offset = 6 + pngFrames.Count * 16;
        foreach (var (sz, data) in pngFrames)
        {
            bw.Write((byte)(sz >= 256 ? 0 : sz));
            bw.Write((byte)(sz >= 256 ? 0 : sz));
            bw.Write((byte)0); // palette
            bw.Write((byte)0); // reserved
            bw.Write((ushort)1); // planes
            bw.Write((ushort)32); // bpp
            bw.Write(data.Length);
            bw.Write(offset);
            offset += data.Length;
        }
        foreach (var (_, data) in pngFrames)
            bw.Write(data);

        bw.Flush();
        return ms.ToArray();
    }
}
