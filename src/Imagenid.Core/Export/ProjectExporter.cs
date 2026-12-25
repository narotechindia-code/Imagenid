using System.IO;
using Imagenid.Core.Model;
using Imagenid.Core.Rendering;
using SkiaSharp;

namespace Imagenid.Core.Export;

public enum ExportImageFormat
{
    Png,
    Jpeg,
    WebP
}

public sealed class ExportOptions
{
    public ExportImageFormat Format { get; set; } = ExportImageFormat.Png;
    public int Width { get; set; } = 1080;
    public int Height { get; set; } = 1080;
    public int Quality { get; set; } = 95; // 1..100
    public bool TransparentBackground { get; set; }
    public ColorRgba FallbackBackground { get; set; } = ColorRgba.White;
}

public static class ProjectExporter
{
    public static byte[] RenderToBytes(ProjectDocument doc, ExportOptions options)
    {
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
}
