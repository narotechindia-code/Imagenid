using System.IO;
using System.Text;
using Imagenid.Core.Assets;
using Imagenid.Core.BackgroundRemoval;
using Imagenid.Core.Geometry;
using Imagenid.Core.Model;
using SkiaSharp;
using Svg.Skia;

namespace Imagenid.Core.Rendering;

public sealed record SnapGuide(bool IsVertical, float Position);
public sealed record DistanceBadge(float X1, float Y1, float X2, float Y2, string Label);

public sealed class RenderOptions
{
    public bool IsExport { get; init; }
    public bool InteractiveQuality { get; init; }
    public bool IncludeOverlays { get; init; } = true;
    public bool ShowCheckerboard { get; init; } = true;
    public IReadOnlyCollection<string> SelectedIds { get; init; } = [];
    public string? ActivePerspectiveObjectId { get; init; }
    public SKRect? MarqueeSelection { get; init; }
    public IReadOnlyList<SnapGuide> ActiveGuides { get; init; } = [];
    public IReadOnlyList<DistanceBadge> DistanceBadges { get; init; } = [];
    public (SKPoint DocPoint, float Radius, ColorRgba Color)? BrushCursorPreview { get; init; }
    public SKRect? ActiveCropRect { get; init; }
    public (SKPoint DocPoint, SKColor SampledColor, SKImage? DocImage)? EyedropperState { get; init; }
    public (IReadOnlyList<BezierNode> Nodes, SKPoint? CursorDoc, bool Closed)? ActivePenState { get; init; }
    public (SKImage Overlay, SKRect TargetBounds)? MagicWandPreview { get; init; }
    public float ViewportZoom { get; init; } = 1f;
}

public sealed class SceneRenderer : IDisposable
{
    private const int MaxTextCacheEntries = 128;
    private const int MaxBlurCacheEntries = 64;
    private const int MaxColorFilterEntries = 48;
    private const int MaxEmbossCacheEntries = 32;
    private const int MaxSystemFontEntries = 64;

    private readonly Dictionary<string, SKBitmap> _bitmapCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SKImage> _fullImageCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SKImage> _previewImageCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SKBitmap> _processedImageCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SKImage> _processedSkImageCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SKTypeface> _customFontCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Family, bool Bold, bool Italic), SKTypeface> _systemFontCache = new();
    private readonly Dictionary<string, SKSvg> _svgCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CachedTextLayout> _textCache = new();
    private readonly Dictionary<int, SKMaskFilter> _blurCache = new();
    private readonly Dictionary<string, SKColorFilter?> _colorFilterCache = new();
    private readonly Dictionary<string, SKImageFilter> _embossCache = new();

    private SKBitmap? _noisePattern;
    private SKShader? _noiseShader;
    private SKBitmap? _checkerPattern;
    private SKShader? _checkerShader;
    private SKTypeface? _emojiTypeface;
    private bool _ownsEmojiTypeface;
    private int _previewMaxDim = 1600;
    private static SKBitmap? _sharedLoupeBmp;

    private static readonly SKSamplingOptions HighSampling = new(SKFilterMode.Linear, SKMipmapMode.Linear);
    private static readonly SKSamplingOptions FastSampling = new(SKFilterMode.Linear, SKMipmapMode.None);

    private sealed class CachedTextLayout : IDisposable
    {
        public required List<string> Lines { get; init; }
        public required float LineHeight { get; init; }
        public required float TotalHeight { get; init; }
        public required float MaxLineWidth { get; init; }
        public required float Ascent { get; init; }
        public SKPath? Path { get; init; }

        public void Dispose() => Path?.Dispose();
    }

    public int PreviewMaxDimension => _previewMaxDim;

    public void SetPreviewMaxDimension(int maxDim)
    {
        int clamped = Math.Clamp(maxDim, 512, 4096);
        if (_previewMaxDim == clamped) return;
        _previewMaxDim = clamped;
        foreach (var img in _previewImageCache.Values) img.Dispose();
        _previewImageCache.Clear();
    }

    public void InvalidateAssetCaches()
    {
        foreach (var b in _bitmapCache.Values) b.Dispose();
        _bitmapCache.Clear();
        foreach (var i in _fullImageCache.Values) i.Dispose();
        _fullImageCache.Clear();
        foreach (var i in _previewImageCache.Values) i.Dispose();
        _previewImageCache.Clear();
        foreach (var b in _processedImageCache.Values) b.Dispose();
        _processedImageCache.Clear();
        foreach (var i in _processedSkImageCache.Values) i.Dispose();
        _processedSkImageCache.Clear();
        foreach (var f in _customFontCache.Values) f.Dispose();
        _customFontCache.Clear();
        ClearTextCache();
    }

    public void InvalidateAsset(string assetId)
    {
        if (string.IsNullOrEmpty(assetId)) return;
        if (_bitmapCache.Remove(assetId, out var b)) b.Dispose();
        if (_fullImageCache.Remove(assetId, out var fi)) fi.Dispose();
        if (_previewImageCache.Remove(assetId, out var pi)) pi.Dispose();
        if (_customFontCache.Remove(assetId, out var tf)) tf.Dispose();
        ClearTextCache();

        var pKeys = _processedImageCache.Keys.Where(k => k.Contains($"|{assetId}|", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var k in pKeys)
        {
            if (_processedImageCache.Remove(k, out var pb)) pb.Dispose();
            if (_processedSkImageCache.Remove(k, out var psi)) psi.Dispose();
        }
    }

    public void InvalidateProcessedImage(string objectId)
    {
        var keys = _processedImageCache.Keys.Where(k => k.StartsWith(objectId + "|", StringComparison.Ordinal)).ToList();
        foreach (var k in keys)
        {
            if (_processedImageCache.Remove(k, out var pb)) pb.Dispose();
            if (_processedSkImageCache.Remove(k, out var psi)) psi.Dispose();
        }
    }

    public void InvalidateObjectCache(string objectId)
    {
        InvalidateProcessedImage(objectId);
    }

    private void ClearTextCache()
    {
        foreach (var entry in _textCache.Values) entry.Dispose();
        _textCache.Clear();
    }

    public void RenderDocument(SKCanvas canvas, ProjectDocument doc, RenderOptions? options = null)
    {
        options ??= new RenderOptions();
        var docRect = SKRect.Create(0, 0, doc.Width, doc.Height);

        canvas.Save();
        canvas.ClipRect(docRect);

        // Apply global canvas rotation if configured
        if (MathF.Abs(doc.Effects.RotationDegrees) > 0.01f)
        {
            canvas.Translate(doc.Width * 0.5f, doc.Height * 0.5f);
            canvas.RotateDegrees(doc.Effects.RotationDegrees);
            canvas.Translate(-doc.Width * 0.5f, -doc.Height * 0.5f);
        }

        // Apply global color adjustments via layer if needed
        var globalFilter = ResolveColorFilter(
            doc.Effects.Brightness, doc.Effects.Contrast, doc.Effects.Saturation,
            doc.Effects.Hue, doc.Effects.Temperature, doc.Effects.Exposure, doc.Effects.Preset);

        using var globalLayerPaint = globalFilter != null ? new SKPaint { ColorFilter = globalFilter } : null;
        if (globalLayerPaint != null)
            canvas.SaveLayer(docRect, globalLayerPaint);

        // 1. Background
        DrawBackground(canvas, doc, docRect, options);

        // 2. Scene objects (bottom -> top) with ClipToPrevious support
        for (int i = 0; i < doc.Objects.Count; i++)
        {
            var obj = doc.Objects[i];
            if (!obj.Visible) continue;

            // Check if next visible object(s) clip to this base layer
            if (i + 1 < doc.Objects.Count && doc.Objects[i + 1].Visible && doc.Objects[i + 1].ClipToPrevious)
            {
                canvas.SaveLayer(docRect, null);
                DrawObject(canvas, doc, obj, options);
                int j = i + 1;
                while (j < doc.Objects.Count && doc.Objects[j].ClipToPrevious)
                {
                    if (doc.Objects[j].Visible)
                    {
                        using var clipPaint = new SKPaint { BlendMode = SKBlendMode.SrcATop };
                        canvas.SaveLayer(docRect, clipPaint);
                        DrawObject(canvas, doc, doc.Objects[j], options);
                        canvas.Restore();
                    }
                    j++;
                }
                canvas.Restore();
                i = j - 1;
            }
            else
            {
                DrawObject(canvas, doc, obj, options);
            }
        }

        // 3. Global canvas overlay effects (vignette, noise, stripes)
        DrawCanvasEffects(canvas, doc.Effects, docRect);

        if (globalLayerPaint != null)
            canvas.Restore();

        canvas.Restore();

        // 4. Editor-only overlays (grid, guides, selection handles, marquee)
        if (!options.IsExport && options.IncludeOverlays)
        {
            if (doc.ShowGrid && doc.GridSpacing >= 8)
                DrawGrid(canvas, docRect, doc.GridSpacing);

            DrawPersistentGuides(canvas, doc, docRect, options.ViewportZoom);

            for (int i = 0; i < options.ActiveGuides.Count; i++)
                DrawSnapGuide(canvas, docRect, options.ActiveGuides[i], options.ViewportZoom);

            for (int i = 0; i < options.DistanceBadges.Count; i++)
                DrawDistanceBadge(canvas, options.DistanceBadges[i], options.ViewportZoom);

            if (options.SelectedIds.Count > 0)
                DrawSelectionChrome(canvas, doc, options);

            if (options.MarqueeSelection is SKRect mr)
                DrawMarquee(canvas, mr, options.ViewportZoom);

            if (options.BrushCursorPreview is var (bp, br, bc))
                DrawBrushCursorPreview(canvas, bp, br, bc, options.ViewportZoom);

            if (options.MagicWandPreview is var (wandImg, wandRect))
            {
                using var wp = new SKPaint { IsAntialias = true };
                canvas.DrawImage(wandImg, wandRect, FastSampling, wp);
            }

            if (options.ActiveCropRect is SKRect cropRect)
                DrawCropOverlay(canvas, docRect, cropRect, options.ViewportZoom);

            if (options.ActivePenState is var (penNodes, penCursor, penClosed))
                DrawPenOverlay(canvas, penNodes, penCursor, penClosed, options.ViewportZoom);

            if (options.EyedropperState is var (ep, ecol, esnap))
                DrawEyedropperLoupe(canvas, ep, ecol, esnap, doc, options.ViewportZoom);
        }
    }

    public void RenderLayerRange(
        SKCanvas canvas,
        ProjectDocument doc,
        int startIndex,
        int endIndexExclusive,
        bool includeBackground,
        bool includeCanvasEffects,
        RenderOptions options)
    {
        var docRect = SKRect.Create(0, 0, doc.Width, doc.Height);
        canvas.Save();
        canvas.ClipRect(docRect);

        if (includeBackground)
            DrawBackground(canvas, doc, docRect, options);

        int s = Math.Max(0, startIndex);
        int e = Math.Min(doc.Objects.Count, endIndexExclusive);
        for (int i = s; i < e; i++)
        {
            var obj = doc.Objects[i];
            if (!obj.Visible) continue;
            if (i + 1 < e && doc.Objects[i + 1].Visible && doc.Objects[i + 1].ClipToPrevious)
            {
                canvas.SaveLayer(docRect, null);
                DrawObject(canvas, doc, obj, options);
                int j = i + 1;
                while (j < e && doc.Objects[j].ClipToPrevious)
                {
                    if (doc.Objects[j].Visible)
                    {
                        using var clipPaint = new SKPaint { BlendMode = SKBlendMode.SrcATop };
                        canvas.SaveLayer(docRect, clipPaint);
                        DrawObject(canvas, doc, doc.Objects[j], options);
                        canvas.Restore();
                    }
                    j++;
                }
                canvas.Restore();
                i = j - 1;
            }
            else
            {
                DrawObject(canvas, doc, obj, options);
            }
        }

        if (includeCanvasEffects)
            DrawCanvasEffects(canvas, doc.Effects, docRect);

        canvas.Restore();
    }

    public void RenderSingleObject(SKCanvas canvas, ProjectDocument doc, SceneObject obj, RenderOptions options)
    {
        var docRect = SKRect.Create(0, 0, doc.Width, doc.Height);
        canvas.Save();
        canvas.ClipRect(docRect);
        if (obj.Visible) DrawObject(canvas, doc, obj, options);
        canvas.Restore();
    }

    public void RenderOverlaysOnly(SKCanvas canvas, ProjectDocument doc, RenderOptions options)
    {
        var docRect = SKRect.Create(0, 0, doc.Width, doc.Height);
        if (doc.ShowGrid && doc.GridSpacing >= 8)
            DrawGrid(canvas, docRect, doc.GridSpacing);

        DrawPersistentGuides(canvas, doc, docRect, options.ViewportZoom);

        for (int i = 0; i < options.ActiveGuides.Count; i++)
            DrawSnapGuide(canvas, docRect, options.ActiveGuides[i], options.ViewportZoom);

        for (int i = 0; i < options.DistanceBadges.Count; i++)
            DrawDistanceBadge(canvas, options.DistanceBadges[i], options.ViewportZoom);

        if (options.SelectedIds.Count > 0)
            DrawSelectionChrome(canvas, doc, options);

        if (options.MarqueeSelection is SKRect mr)
            DrawMarquee(canvas, mr, options.ViewportZoom);

        if (options.BrushCursorPreview is var (bp, br, bc))
            DrawBrushCursorPreview(canvas, bp, br, bc, options.ViewportZoom);

        if (options.MagicWandPreview is var (wandImg, wandRect))
        {
            using var wp = new SKPaint { IsAntialias = true };
            canvas.DrawImage(wandImg, wandRect, FastSampling, wp);
        }

        if (options.ActiveCropRect is SKRect cropRect)
            DrawCropOverlay(canvas, docRect, cropRect, options.ViewportZoom);

        if (options.ActivePenState is var (penNodes, penCursor, penClosed))
            DrawPenOverlay(canvas, penNodes, penCursor, penClosed, options.ViewportZoom);

        if (options.EyedropperState is var (ep, ecol, esnap))
            DrawEyedropperLoupe(canvas, ep, ecol, esnap, doc, options.ViewportZoom);
    }

    private void DrawBackground(SKCanvas canvas, ProjectDocument doc, SKRect docRect, RenderOptions options)
    {
        if (doc.Background.IsTransparent)
        {
            canvas.Clear(SKColors.Transparent);
            if (!options.IsExport && options.ShowCheckerboard)
                DrawCheckerboard(canvas, docRect);
            return;
        }

        if (!string.IsNullOrEmpty(doc.Background.ImageAssetId))
        {
            var img = ResolveRenderImage(doc, doc.Background.ImageAssetId, options);
            if (img != null)
            {
                DrawCroppedImage(canvas, img, doc.Background.ImageCropNormalized, docRect,
                    cover: doc.Background.ImageCoverMode, options.InteractiveQuality);
                return;
            }
        }

        using var bgPaint = new SKPaint { IsAntialias = true };
        BrushShaderBuilder.ApplyBrush(bgPaint, doc.Background.Fill, docRect, id => ResolveBitmap(doc, id));
        canvas.DrawRect(docRect, bgPaint);
    }

    private void DrawCheckerboard(SKCanvas canvas, SKRect rect)
    {
        EnsureCheckerPattern();
        if (_checkerShader == null) return;
        using var paint = new SKPaint { Shader = _checkerShader, IsAntialias = false };
        canvas.DrawRect(rect, paint);
    }

    private void EnsureCheckerPattern()
    {
        if (_checkerShader != null) return;
        const int tile = 16;
        const int size = tile * 2;
        _checkerPattern = new SKBitmap(size, size, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var c = new SKCanvas(_checkerPattern))
        {
            c.Clear(new SKColor(235, 238, 243));
            using var dark = new SKPaint { Color = new SKColor(203, 210, 219) };
            c.DrawRect(SKRect.Create(tile, 0, tile, tile), dark);
            c.DrawRect(SKRect.Create(0, tile, tile, tile), dark);
        }
        _checkerShader = SKShader.CreateBitmap(_checkerPattern, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat);
    }

    private void DrawCanvasEffects(SKCanvas canvas, CanvasEffects fx, SKRect rect)
    {
        if (fx.StripesEnabled && fx.StripesOpacity > 0.005f)
        {
            canvas.Save();
            canvas.ClipRect(rect);
            int count = Math.Clamp(fx.StripesCount, 4, 120);
            float diag = MathF.Sqrt(rect.Width * rect.Width + rect.Height * rect.Height);
            float step = diag / count;
            using var sp = new SKPaint
            {
                Color = new SKColor(255, 255, 255, (byte)Math.Clamp(fx.StripesOpacity * 255, 0, 255)),
                IsAntialias = true
            };
            canvas.Translate(rect.MidX, rect.MidY);
            canvas.RotateDegrees(fx.StripesAngleDegrees);
            for (float x = -diag; x < diag; x += step * 2f)
                canvas.DrawRect(SKRect.Create(x, -diag, step, diag * 2f), sp);
            canvas.Restore();
        }

        if (fx.NoiseEnabled && fx.NoiseOpacity > 0.005f)
        {
            EnsureNoisePattern();
            if (_noiseShader != null)
            {
                using var np = new SKPaint
                {
                    Shader = _noiseShader,
                    Color = new SKColor(255, 255, 255, (byte)Math.Clamp(fx.NoiseOpacity * 255, 0, 255)),
                    BlendMode = SKBlendMode.Overlay
                };
                canvas.DrawRect(rect, np);
            }
        }

        if (fx.VignetteEnabled && fx.VignetteIntensity > 0.005f)
        {
            float rad = MathF.Sqrt(rect.Width * rect.Width + rect.Height * rect.Height) * 0.56f;
            var outer = fx.VignetteColor.ToSKColor(Math.Clamp(fx.VignetteIntensity, 0f, 1f));
            using var vp = new SKPaint
            {
                Shader = SKShader.CreateRadialGradient(
                    new SKPoint(rect.MidX, rect.MidY),
                    rad,
                    [SKColors.Transparent, SKColors.Transparent, outer],
                    [0f, 0.42f, 1f],
                    SKShaderTileMode.Clamp)
            };
            canvas.DrawRect(rect, vp);
        }
    }

    private void EnsureNoisePattern()
    {
        if (_noiseShader != null) return;
        const int size = 128;
        _noisePattern = new SKBitmap(size, size, SKColorType.Bgra8888, SKAlphaType.Premul);
        var rng = new Random(1337);
        var px = new SKColor[size * size];
        for (int i = 0; i < px.Length; i++)
        {
            byte v = (byte)rng.Next(0, 256);
            px[i] = new SKColor(v, v, v, 255);
        }
        _noisePattern.Pixels = px;
        _noiseShader = SKShader.CreateBitmap(_noisePattern, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat);
    }

    private void DrawObject(SKCanvas canvas, ProjectDocument doc, SceneObject obj, RenderOptions options)
    {
        var bounds = SKRect.Create(obj.X - obj.Width * 0.5f, obj.Y - obj.Height * 0.5f, obj.Width, obj.Height);

        canvas.Save();

        // 2D rotation & flip around object center
        canvas.Translate(obj.X, obj.Y);
        if (MathF.Abs(obj.Rotation) > 0.01f)
            canvas.RotateDegrees(obj.Rotation);
        if (obj.FlipHorizontal || obj.FlipVertical)
            canvas.Scale(obj.FlipHorizontal ? -1f : 1f, obj.FlipVertical ? -1f : 1f);
        canvas.Translate(-obj.X, -obj.Y);

        // 3D X/Y tilt projection
        if (obj.ThreeD.Enabled && (MathF.Abs(obj.ThreeD.RotationX) > 0.05f || MathF.Abs(obj.ThreeD.RotationY) > 0.05f))
        {
            var m3d = PerspectiveWarp.Create3DRotationMatrix(obj.ThreeD.RotationX, obj.ThreeD.RotationY, obj.X, obj.Y);
            canvas.Concat(in m3d);
        }

        // 4-point Perspective Homography
        if (obj.Perspective.Enabled && options.ActivePerspectiveObjectId != obj.Id)
        {
            var h = PerspectiveWarp.ComputeHomography(bounds, obj.Perspective);
            canvas.Concat(in h);
        }

        // Bezier Mask clipping
        if (obj.BezierMask.Enabled && obj.BezierMask.NormalizedPoints.Count >= 3)
        {
            using var maskPath = new SKPath();
            var pts = obj.BezierMask.NormalizedPoints
                .Select(p => new SKPoint(bounds.Left + p.X * bounds.Width, bounds.Top + p.Y * bounds.Height))
                .ToList();
            ShapePathBuilder.BuildSmoothPath(maskPath, pts, closed: true);
            canvas.ClipPath(maskPath, obj.BezierMask.Invert ? SKClipOperation.Difference : SKClipOperation.Intersect, true);
        }

        // Opacity & Blend Mode layer
        bool needLayer = obj.Opacity < 0.999f || obj.BlendMode != LayerBlendMode.Normal;
        if (needLayer)
        {
            using var lp = new SKPaint
            {
                Color = new SKColor(255, 255, 255, (byte)Math.Clamp(MathF.Round(obj.Opacity * 255), 0, 255)),
                BlendMode = ToSKBlendMode(obj.BlendMode)
            };
            canvas.SaveLayer(lp);
        }

        switch (obj)
        {
            case TextObject text:
                DrawTextObject(canvas, doc, text, bounds, options);
                break;
            case ShapeObject shape:
                DrawShapeObject(canvas, doc, shape, bounds, options);
                break;
            case ImageObject img:
                DrawImageObject(canvas, doc, img, bounds, options);
                break;
            case StickerObject sticker:
                DrawStickerObject(canvas, doc, sticker, bounds, options);
                break;
            case DrawingObject drawing:
                DrawDrawingObject(canvas, drawing);
                break;
            case GroupObject grp:
                for (int i = 0; i < grp.Children.Count; i++)
                {
                    if (grp.Children[i].Visible) DrawObject(canvas, doc, grp.Children[i], options);
                }
                break;
            case FrameObject frame:
                DrawFrameObject(canvas, doc, frame, bounds, options);
                break;
        }

        if (needLayer)
            canvas.Restore();

        canvas.Restore();
    }

    private void DrawTextObject(SKCanvas canvas, ProjectDocument doc, TextObject text, SKRect bounds, RenderOptions options)
    {
        var content = text.AllCaps ? (text.Text ?? "").ToUpperInvariant() : (text.Text ?? "");
        if (string.IsNullOrEmpty(content)) return;

        var typeface = ResolveTypeface(doc, text.FontFamily, text.CustomFontAssetId, text.Bold, text.Italic);
        float maxW = Math.Max(40f, text.MaxWidth > 0 ? text.MaxWidth : text.Width);
        bool isCurved = MathF.Abs(text.CurveAngleDegrees) > 1f;
        float effectiveFontSize = Math.Max(6f, text.FontSize);
        float scriptOffsetY = 0f;
        if (text.ScriptMode == TextScriptMode.Superscript)
        {
            effectiveFontSize *= 0.62f;
            scriptOffsetY = -text.FontSize * 0.34f;
        }
        else if (text.ScriptMode == TextScriptMode.Subscript)
        {
            effectiveFontSize *= 0.62f;
            scriptOffsetY = text.FontSize * 0.2f;
        }
        if (text.AutoFitFontSize && text.Width > 30f && !isCurved)
        {
            float probeSize = effectiveFontSize;
            using var probe = new SKFont(typeface, probeSize);
            float measured = MeasureSpacedText(content, probe, text.LetterSpacing);
            if (measured > text.Width * 0.96f)
                effectiveFontSize = Math.Max(6f, probeSize * (text.Width * 0.94f / Math.Max(1f, measured)));
        }

        var layout = GetOrBuildTextLayout(text, content, typeface, maxW, effectiveFontSize, needPath: !isCurved || content.Contains('\n'));
        var lines = layout.Lines;
        float lineHeight = layout.LineHeight;
        float totalHeight = layout.TotalHeight;
        float maxLineW = layout.MaxLineWidth;

        // Optional Background pill/box
        if (text.Background.Enabled)
        {
            var bgRect = SKRect.Create(
                text.X - maxLineW * 0.5f - text.Background.PaddingLeft,
                text.Y - totalHeight * 0.5f - text.Background.PaddingTop,
                maxLineW + text.Background.PaddingLeft + text.Background.PaddingRight,
                totalHeight + text.Background.PaddingTop + text.Background.PaddingBottom);
            using var bgPaint = new SKPaint { IsAntialias = true };
            BrushShaderBuilder.ApplyBrush(bgPaint, text.Background.Fill, bgRect, id => ResolveBitmap(doc, id));
            canvas.DrawRoundRect(bgRect, text.Background.BorderRadius, text.Background.BorderRadius, bgPaint);
        }

        var textBounds = SKRect.Create(text.X - maxLineW * 0.5f, text.Y - totalHeight * 0.5f, Math.Max(10, maxLineW), Math.Max(10, totalHeight));

        // Optional Reflection (mirrored below text with vertical alpha gradient fade)
        if (text.Reflection.Enabled && layout.Path != null)
        {
            DrawTextReflection(canvas, doc, text, layout.Path, textBounds);
        }

        // Ground 3D Shadow
        if (text.ThreeD.Enabled && text.ThreeD.GroundShadowEnabled)
        {
            Draw3DGroundShadow(canvas, textBounds, text.ThreeD);
        }

        // Curved text path mode
        if (isCurved && lines.Count == 1)
        {
            using var font = new SKFont(typeface, Math.Max(6f, text.FontSize)) { Edging = SKFontEdging.Antialias, Subpixel = true };
            DrawCurvedText(canvas, doc, text, font, lines[0], textBounds);
            return;
        }

        // Cached path is built in local coordinates centered at (0,0), translated cleanly to (text.X, text.Y)
        var textPath = layout.Path;
        if (textPath == null) return;

        canvas.Save();
        canvas.Translate(text.X, text.Y + scriptOffsetY);
        var localBounds = SKRect.Create(-maxLineW * 0.5f, -totalHeight * 0.5f, Math.Max(10, maxLineW), Math.Max(10, totalHeight));

        // 1. 3D Extrusion pass
        if (text.ThreeD.Enabled && text.ThreeD.Depth >= 1f)
        {
            Draw3DExtrusion(canvas, doc, textPath, localBounds, text.Fill, text.Stroke, text.ThreeD, options.InteractiveQuality);
        }

        // 2. Outer Shadow / Glow
        if (text.Shadow.Enabled)
        {
            using var sp = new SKPaint
            {
                IsAntialias = true,
                Style = text.Shadow.Spread > 0.2f ? SKPaintStyle.StrokeAndFill : SKPaintStyle.Fill,
                StrokeWidth = text.Shadow.Spread * 2f,
                StrokeJoin = SKStrokeJoin.Round,
                Color = text.Shadow.Color.ToSKColor(),
                MaskFilter = text.Shadow.BlurRadius > 0.2f ? ResolveBlurFilter(text.Shadow.BlurRadius * 0.5f) : null
            };
            canvas.Save();
            canvas.Translate(text.Shadow.OuterGlowEnabled ? 0 : text.Shadow.OffsetX, text.Shadow.OuterGlowEnabled ? 0 : text.Shadow.OffsetY);
            canvas.DrawPath(textPath, sp);
            canvas.Restore();
        }

        // 3. Stroke (behind fill for bold poster readability)
        if (text.Stroke.Enabled && text.Stroke.Width > 0.2f)
        {
            using var stp = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = text.Stroke.Width * 2f,
                StrokeJoin = ToSKStrokeJoin(text.Stroke.Join),
                StrokeCap = ToSKStrokeCap(text.Stroke.Cap),
                PathEffect = text.Stroke.Dashed ? SKPathEffect.CreateDash([Math.Max(2f, text.Stroke.DashLength), Math.Max(2f, text.Stroke.DashGap)], 0) : null
            };
            BrushShaderBuilder.ApplyBrush(stp, text.Stroke.Fill, localBounds, id => ResolveBitmap(doc, id));
            if (text.BlurRadius > 0.2f)
                stp.MaskFilter = ResolveBlurFilter(text.BlurRadius * 0.5f);
            canvas.DrawPath(textPath, stp);
        }

        // 4. Primary Fill
        using var fillPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        BrushShaderBuilder.ApplyBrush(fillPaint, text.Fill, localBounds, id => ResolveBitmap(doc, id));
        if (text.BlurRadius > 0.2f)
            fillPaint.MaskFilter = ResolveBlurFilter(text.BlurRadius * 0.5f);

        if (text.Emboss.Enabled)
        {
            fillPaint.ImageFilter = ResolveEmbossFilter(text.Emboss);
        }

        canvas.DrawPath(textPath, fillPaint);

        // 5. Inner Shadow clipped to glyphs
        if (text.InnerShadow.Enabled)
        {
            DrawInnerShadowOnPath(canvas, textPath, localBounds, text.InnerShadow);
        }

        canvas.Restore();
    }

    private CachedTextLayout GetOrBuildTextLayout(
        TextObject text, string content, SKTypeface typeface, float maxW, float fontSize, bool needPath)
    {
        var fontKey = !string.IsNullOrEmpty(text.CustomFontAssetId) ? $"custom:{text.CustomFontAssetId}" : $"sys:{text.FontFamily}";
        var key = $"{fontKey}|{text.Bold}|{text.Italic}|{fontSize:F1}|{maxW:F0}|{text.LetterSpacing:F2}|{text.LineSpacingMultiplier:F2}|{text.Alignment}|{text.Underline}|{text.Strikethrough}|{text.WarpKind}|{needPath}|{content}";

        if (_textCache.TryGetValue(key, out var cached))
            return cached;

        if (_textCache.Count >= MaxTextCacheEntries)
            ClearTextCache();

        using var font = new SKFont(typeface, Math.Max(6f, fontSize)) { Edging = SKFontEdging.Antialias, Subpixel = true };
        var lines = WrapText(content, font, maxW, text.LetterSpacing);
        var metrics = font.Metrics;
        float lineHeight = (metrics.Descent - metrics.Ascent) * Math.Clamp(text.LineSpacingMultiplier, 0.5f, 4f);
        float totalHeight = lines.Count * lineHeight;
        float maxLineW = lines.Count > 0 ? lines.Max(l => MeasureSpacedText(l, font, text.LetterSpacing)) : 0f;

        SKPath? path = needPath
            ? BuildTextPath(lines, font, 0f, 0f, totalHeight, lineHeight, metrics.Ascent, text.Alignment, text.LetterSpacing, text.Underline, text.Strikethrough)
            : null;
        if (path != null && text.WarpKind != TextWarpKind.None)
            ApplyTextWarp(path, text.WarpKind, maxLineW, totalHeight);

        var entry = new CachedTextLayout
        {
            Lines = lines,
            LineHeight = lineHeight,
            TotalHeight = totalHeight,
            MaxLineWidth = maxLineW,
            Ascent = metrics.Ascent,
            Path = path
        };
        _textCache[key] = entry;
        return entry;
    }

    private void DrawCurvedText(SKCanvas canvas, ProjectDocument doc, TextObject text, SKFont font, string line, SKRect textBounds)
    {
        float angleDeg = Math.Clamp(text.CurveAngleDegrees, -355f, 355f);
        float textW = MeasureSpacedText(line, font, text.LetterSpacing);
        if (textW < 2f) return;

        float sweepRad = MathF.Abs(angleDeg) * MathF.PI / 180f;
        float radius = Math.Clamp(textW / Math.Max(0.15f, sweepRad), 40f, 2000f);
        bool downward = angleDeg < 0;

        float cx = text.X;
        float cy = downward ? text.Y - radius : text.Y + radius;
        float startAngle = downward ? 90f - MathF.Abs(angleDeg) * 0.5f : -90f - MathF.Abs(angleDeg) * 0.5f;

        using var arcPath = new SKPath();
        var oval = SKRect.Create(cx - radius, cy - radius, radius * 2f, radius * 2f);
        arcPath.AddArc(oval, startAngle, MathF.Abs(angleDeg));

        if (text.Shadow.Enabled)
        {
            using var sp = new SKPaint
            {
                IsAntialias = true,
                Color = text.Shadow.Color.ToSKColor(),
                MaskFilter = text.Shadow.BlurRadius > 0.2f ? ResolveBlurFilter(text.Shadow.BlurRadius * 0.5f) : null
            };
            canvas.Save();
            canvas.Translate(text.Shadow.OffsetX, text.Shadow.OffsetY);
            canvas.DrawTextOnPath(line, arcPath, SKPoint.Empty, false, font, sp);
            canvas.Restore();
        }

        if (text.Stroke.Enabled && text.Stroke.Width > 0.2f)
        {
            using var stp = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = text.Stroke.Width * 2f, StrokeJoin = SKStrokeJoin.Round };
            BrushShaderBuilder.ApplyBrush(stp, text.Stroke.Fill, textBounds, id => ResolveBitmap(doc, id));
            canvas.DrawTextOnPath(line, arcPath, SKPoint.Empty, false, font, stp);
        }

        using var fp = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        BrushShaderBuilder.ApplyBrush(fp, text.Fill, textBounds, id => ResolveBitmap(doc, id));
        canvas.DrawTextOnPath(line, arcPath, SKPoint.Empty, false, font, fp);
    }

    private void DrawTextReflection(SKCanvas canvas, ProjectDocument doc, TextObject text, SKPath localPath, SKRect textBounds)
    {
        var mirrorY = textBounds.Bottom + text.Reflection.OffsetY;
        var localBounds = SKRect.Create(-textBounds.Width * 0.5f, -textBounds.Height * 0.5f, textBounds.Width, textBounds.Height);

        canvas.Save();
        canvas.Translate(text.X, mirrorY + textBounds.Height * 0.5f + text.Reflection.OffsetY * 0.5f);
        canvas.Scale(1f, -1f);

        using var maskLayer = new SKPaint { BlendMode = SKBlendMode.SrcOver };
        var reflBounds = SKRect.Create(localBounds.Left - 20, localBounds.Top - 20, localBounds.Width + 40, localBounds.Height + 40);
        canvas.SaveLayer(reflBounds, maskLayer);

        using var fp = new SKPaint { IsAntialias = true };
        BrushShaderBuilder.ApplyBrush(fp, text.Fill, localBounds, id => ResolveBitmap(doc, id), Math.Clamp(text.Reflection.Opacity, 0f, 1f));
        canvas.DrawPath(localPath, fp);

        // Vertical fade mask
        float fadeTop = localBounds.Bottom;
        float fadeBottom = localBounds.Bottom - localBounds.Height * Math.Clamp(text.Reflection.FadeLength, 0.15f, 1f);
        using var fadePaint = new SKPaint
        {
            BlendMode = SKBlendMode.DstIn,
            Shader = SKShader.CreateLinearGradient(
                new SKPoint(0, fadeTop),
                new SKPoint(0, fadeBottom),
                [SKColors.White, SKColors.Transparent],
                [0f, 1f],
                SKShaderTileMode.Clamp)
        };
        canvas.DrawRect(reflBounds, fadePaint);
        canvas.Restore();
        canvas.Restore();
    }

    private void Draw3DGroundShadow(SKCanvas canvas, SKRect bounds, ThreeDSettings threeD)
    {
        var expand = threeD.GroundShadowExpand;
        var shadowRect = SKRect.Create(
            bounds.Left - expand,
            bounds.Bottom + threeD.GroundShadowOffsetY - 8f,
            bounds.Width + expand * 2f,
            Math.Max(16f, bounds.Height * 0.28f));

        using var paint = new SKPaint
        {
            IsAntialias = true,
            Color = threeD.GroundShadowColor.ToSKColor(Math.Clamp(threeD.GroundShadowOpacity, 0f, 1f)),
            MaskFilter = threeD.GroundShadowBlur > 0.5f ? ResolveBlurFilter(threeD.GroundShadowBlur * 0.6f) : null
        };
        canvas.DrawOval(shadowRect, paint);
    }

    private void Draw3DExtrusion(
        SKCanvas canvas,
        ProjectDocument doc,
        SKPath basePath,
        SKRect bounds,
        BrushDefinition frontFill,
        StrokeEffect stroke,
        ThreeDSettings threeD,
        bool interactiveQuality)
    {
        int rawSteps = Math.Clamp((int)MathF.Ceiling(threeD.Depth * Math.Clamp(threeD.Quality, 8, 48) / 24f), 2, 72);
        int steps = interactiveQuality ? Math.Min(rawSteps, 14) : rawSteps;
        float maxDepth = Math.Clamp(threeD.Depth, 1f, 120f);
        float angleRad = threeD.ObliqueAngleDegrees * MathF.PI / 180f;
        float lightRad = threeD.LightAngleDegrees * MathF.PI / 180f;

        ColorRgba baseSide = threeD.DepthFillMode switch
        {
            ThreeDFillMode.SolidColor => threeD.DepthFill.SolidColor,
            ThreeDFillMode.Gradient => BrushShaderBuilder.GetRepresentativeColor(threeD.DepthFill),
            _ => BrushShaderBuilder.GetRepresentativeColor(frontFill).Darken(Math.Clamp(threeD.Darken, 0.1f, 0.9f))
        };

        using var layerPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        using var st = (threeD.IncludeStroke && stroke.Enabled && stroke.Width > 0.2f)
            ? new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = stroke.Width * 2f, StrokeJoin = SKStrokeJoin.Round }
            : null;

        for (int i = steps; i >= 1; i--)
        {
            float t = (float)i / steps;
            float shadeFactor = threeD.LightingEnabled
                ? Math.Clamp(1f - t * threeD.LightShadow + MathF.Cos(angleRad - lightRad) * 0.18f * threeD.LightIntensity, 0.18f, 1.15f)
                : 1f - t * 0.35f;

            var c = new SKColor(
                (byte)Math.Clamp(baseSide.R * shadeFactor, 0, 255),
                (byte)Math.Clamp(baseSide.G * shadeFactor, 0, 255),
                (byte)Math.Clamp(baseSide.B * shadeFactor, 0, 255),
                baseSide.A);

            canvas.Save();
            if (threeD.ViewType == ThreeDViewType.Perspective)
            {
                float scale = 1f - t * (maxDepth / 260f);
                float shiftX = MathF.Cos(angleRad) * maxDepth * t * 0.45f;
                float shiftY = MathF.Sin(angleRad) * maxDepth * t * 0.45f;
                canvas.Translate(bounds.MidX + shiftX, bounds.MidY + shiftY);
                canvas.Scale(Math.Max(0.45f, scale), Math.Max(0.45f, scale));
                canvas.Translate(-bounds.MidX, -bounds.MidY);
            }
            else
            {
                canvas.Translate(MathF.Cos(angleRad) * maxDepth * t, MathF.Sin(angleRad) * maxDepth * t);
            }

            layerPaint.Shader = null;
            layerPaint.Color = c;
            if (threeD.DepthFillMode == ThreeDFillMode.Gradient && i == steps)
            {
                BrushShaderBuilder.ApplyBrush(layerPaint, threeD.DepthFill, bounds, id => ResolveBitmap(doc, id));
            }
            canvas.DrawPath(basePath, layerPaint);

            if (st != null)
            {
                st.Color = c;
                canvas.DrawPath(basePath, st);
            }

            canvas.Restore();
        }
    }

    private void DrawShapeObject(SKCanvas canvas, ProjectDocument doc, ShapeObject shape, SKRect bounds, RenderOptions options)
    {
        using var path = ShapePathBuilder.BuildPath(shape, bounds);

        if (shape.ThreeD.Enabled && shape.ThreeD.GroundShadowEnabled)
            Draw3DGroundShadow(canvas, bounds, shape.ThreeD);

        if (shape.ThreeD.Enabled && shape.ThreeD.Depth >= 1f)
            Draw3DExtrusion(canvas, doc, path, bounds, shape.Fill, shape.Stroke, shape.ThreeD, options.InteractiveQuality);

        if (shape.Shadow.Enabled)
        {
            using var sp = new SKPaint
            {
                IsAntialias = true,
                Style = shape.Shadow.Spread > 0.2f ? SKPaintStyle.StrokeAndFill : SKPaintStyle.Fill,
                StrokeWidth = shape.Shadow.Spread * 2f,
                StrokeJoin = SKStrokeJoin.Round,
                Color = shape.Shadow.Color.ToSKColor(),
                MaskFilter = shape.Shadow.BlurRadius > 0.2f ? ResolveBlurFilter(shape.Shadow.BlurRadius * 0.5f) : null
            };
            canvas.Save();
            canvas.Translate(shape.Shadow.OuterGlowEnabled ? 0 : shape.Shadow.OffsetX, shape.Shadow.OuterGlowEnabled ? 0 : shape.Shadow.OffsetY);
            canvas.DrawPath(path, sp);
            canvas.Restore();
        }

        using var fillPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        BrushShaderBuilder.ApplyBrush(fillPaint, shape.Fill, bounds, id => ResolveBitmap(doc, id));
        if (shape.Emboss.Enabled)
        {
            fillPaint.ImageFilter = ResolveEmbossFilter(shape.Emboss);
        }
        canvas.DrawPath(path, fillPaint);

        if (shape.InnerShadow.Enabled)
            DrawInnerShadowOnPath(canvas, path, bounds, shape.InnerShadow);

        if (shape.Stroke.Enabled && shape.Stroke.Width > 0.2f)
        {
            using var stp = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = shape.Stroke.Width,
                StrokeJoin = ToSKStrokeJoin(shape.Stroke.Join),
                StrokeCap = ToSKStrokeCap(shape.Stroke.Cap),
                PathEffect = shape.Stroke.Dashed ? SKPathEffect.CreateDash([Math.Max(2f, shape.Stroke.DashLength), Math.Max(2f, shape.Stroke.DashGap)], 0) : null
            };
            BrushShaderBuilder.ApplyBrush(stp, shape.Stroke.Fill, bounds, id => ResolveBitmap(doc, id));
            canvas.DrawPath(path, stp);
        }
    }

    private void DrawImageObject(SKCanvas canvas, ProjectDocument doc, ImageObject img, SKRect bounds, RenderOptions options)
    {
        if (string.IsNullOrEmpty(img.AssetId)) return;
        var baseImg = ResolveRenderImage(doc, img.AssetId, options);
        if (baseImg == null) return;

        SKImage renderImg = baseImg;
        if (img.ChromaKey.Enabled || !string.IsNullOrEmpty(img.EraseMaskAssetId))
        {
            var baseBmp = ResolveBitmap(doc, img.AssetId);
            if (baseBmp != null)
            {
                var processed = ResolveProcessedImage(doc, img, baseBmp);
                if (processed != null) renderImg = processed;
            }
        }

        using var clipPath = new SKPath();
        if (img.CircularCrop)
            clipPath.AddOval(bounds);
        else if (img.CornerRadius > 0.5f)
            clipPath.AddRoundRect(bounds, img.CornerRadius, img.CornerRadius);
        else
            clipPath.AddRect(bounds);

        if (img.Shadow.Enabled)
        {
            using var sp = new SKPaint
            {
                IsAntialias = true,
                Color = img.Shadow.Color.ToSKColor(),
                MaskFilter = img.Shadow.BlurRadius > 0.2f ? ResolveBlurFilter(img.Shadow.BlurRadius * 0.5f) : null
            };
            canvas.Save();
            canvas.Translate(img.Shadow.OffsetX, img.Shadow.OffsetY);
            canvas.DrawPath(clipPath, sp);
            canvas.Restore();
        }

        canvas.Save();
        canvas.ClipPath(clipPath, SKClipOperation.Intersect, true);

        using var imgPaint = new SKPaint { IsAntialias = true };
        var adj = img.Adjustments;
        float effBri = adj.Brightness + (adj.Highlights - adj.Shadows) * 0.22f;
        float effCon = adj.Contrast + adj.Clarity * 0.35f + (adj.Highlights + adj.Shadows) * 0.14f;
        SKColorFilter? ownedDuotone = null;
        if (adj.DuotoneEnabled)
        {
            ownedDuotone = ColorFilterBuilder.CreateDuotone(adj.DuotoneDark, adj.DuotoneLight);
            imgPaint.ColorFilter = ownedDuotone;
        }
        else
        {
            var cf = ResolveColorFilter(effBri, effCon, adj.Saturation, adj.Hue, adj.Temperature, adj.Exposure, adj.Preset);
            if (cf != null) imgPaint.ColorFilter = cf;
        }
        if (adj.Blur > 0.2f)
        {
            float sigma = adj.Blur * 0.6f;
            imgPaint.ImageFilter = SKImageFilter.CreateBlur(sigma, sigma);
        }
        else if ((adj.Sharpen > 1f || adj.Clarity > 2f) && !options.InteractiveQuality)
        {
            float amt = (adj.Sharpen / 100f * 1.4f) + (adj.Clarity / 100f * 0.65f);
            float[] kernel = [0, -amt, 0, -amt, 1 + 4 * amt, -amt, 0, -amt, 0];
            imgPaint.ImageFilter = SKImageFilter.CreateMatrixConvolution(new SKSizeI(3, 3), kernel, 1f, 0f, new SKPointI(1, 1), SKShaderTileMode.Clamp, true);
        }

        var src = SKRect.Create(
            img.CropNormalized.X * renderImg.Width,
            img.CropNormalized.Y * renderImg.Height,
            Math.Max(1, img.CropNormalized.Width * renderImg.Width),
            Math.Max(1, img.CropNormalized.Height * renderImg.Height));

        var sampling = options.InteractiveQuality ? FastSampling : HighSampling;

        if (adj.Pixelate > 2f)
        {
            int factor = Math.Clamp((int)MathF.Round(2 + adj.Pixelate * 0.28f), 2, 32);
            int pw = Math.Max(4, (int)(bounds.Width / factor));
            int ph = Math.Max(4, (int)(bounds.Height / factor));
            using var pxSurf = SKSurface.Create(new SKImageInfo(pw, ph, SKColorType.Bgra8888, SKAlphaType.Premul));
            pxSurf.Canvas.DrawImage(renderImg, src, SKRect.Create(0, 0, pw, ph), FastSampling, imgPaint);
            using var pxSnap = pxSurf.Snapshot();
            canvas.DrawImage(pxSnap, bounds, new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None));
        }
        else if (adj.ChromaticAberration > 1f && !options.InteractiveQuality)
        {
            float shift = adj.ChromaticAberration * 0.14f;
            canvas.DrawImage(renderImg, src, bounds, sampling, imgPaint);
            using var rCf = SKColorFilter.CreateColorMatrix([1,0,0,0,0, 0,0,0,0,0, 0,0,0,0,0, 0,0,0,0.45f,0]);
            using var bCf = SKColorFilter.CreateColorMatrix([0,0,0,0,0, 0,0,0,0,0, 0,0,1,0,0, 0,0,0,0.45f,0]);
            using var rp = new SKPaint { ColorFilter = rCf, BlendMode = SKBlendMode.Screen };
            using var bp = new SKPaint { ColorFilter = bCf, BlendMode = SKBlendMode.Screen };
            canvas.DrawImage(renderImg, src, SKRect.Create(bounds.Left - shift, bounds.Top, bounds.Width, bounds.Height), FastSampling, rp);
            canvas.DrawImage(renderImg, src, SKRect.Create(bounds.Left + shift, bounds.Top, bounds.Width, bounds.Height), FastSampling, bp);
        }
        else
        {
            canvas.DrawImage(renderImg, src, bounds, sampling, imgPaint);
        }
        ownedDuotone?.Dispose();

        if (adj.HalftoneEnabled && !options.InteractiveQuality)
        {
            EnsureNoisePattern();
            using var hp = new SKPaint { Color = new SKColor(0, 0, 0, 46), BlendMode = SKBlendMode.Multiply };
            float step = Math.Max(8f, Math.Min(bounds.Width, bounds.Height) / 36f);
            for (float y = bounds.Top; y < bounds.Bottom; y += step)
                for (float x = bounds.Left; x < bounds.Right; x += step)
                    canvas.DrawCircle(x + step * 0.5f, y + step * 0.5f, step * 0.19f, hp);
        }

        if (adj.Grain > 1f)
        {
            EnsureNoisePattern();
            if (_noiseShader != null)
            {
                using var gp = new SKPaint
                {
                    Shader = _noiseShader,
                    Color = new SKColor(255, 255, 255, (byte)Math.Clamp(adj.Grain * 1.4f, 0, 140)),
                    BlendMode = SKBlendMode.Overlay
                };
                canvas.DrawRect(bounds, gp);
            }
        }

        if (img.Adjustments.ColorOverlayEnabled)
        {
            using var ovp = new SKPaint { IsAntialias = true, BlendMode = SKBlendMode.SrcATop };
            BrushShaderBuilder.ApplyBrush(ovp, img.Adjustments.ColorOverlay, bounds, id => ResolveBitmap(doc, id));
            canvas.DrawRect(bounds, ovp);
        }

        if (img.Adjustments.Vignette > 1f)
        {
            float rad = MathF.Sqrt(bounds.Width * bounds.Width + bounds.Height * bounds.Height) * 0.56f;
            using var vp = new SKPaint
            {
                Shader = SKShader.CreateRadialGradient(
                    new SKPoint(bounds.MidX, bounds.MidY), rad,
                    [SKColors.Transparent, new SKColor(0, 0, 0, (byte)Math.Clamp(img.Adjustments.Vignette * 2.2f, 0, 220))],
                    [0.4f, 1f], SKShaderTileMode.Clamp)
            };
            canvas.DrawRect(bounds, vp);
        }

        canvas.Restore();

        if (img.Stroke.Enabled && img.Stroke.Width > 0.2f)
        {
            using var stp = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = img.Stroke.Width };
            BrushShaderBuilder.ApplyBrush(stp, img.Stroke.Fill, bounds, id => ResolveBitmap(doc, id));
            canvas.DrawPath(clipPath, stp);
        }
    }

    private SKImage? ResolveProcessedImage(ProjectDocument doc, ImageObject img, SKBitmap baseBmp)
    {
        bool needsChroma = img.ChromaKey.Enabled;
        bool needsMask = !string.IsNullOrEmpty(img.EraseMaskAssetId);
        if (!needsChroma && !needsMask) return null;

        var key = $"{img.Id}|{img.AssetId}|{img.ChromaKey.Enabled}|{img.ChromaKey.TargetColor.ToHex()}|{img.ChromaKey.Tolerance:F1}|{img.ChromaKey.SmoothEdge:F1}|{img.ChromaKey.SpillSuppression}|{img.EraseMaskAssetId}";
        if (_processedSkImageCache.TryGetValue(key, out var cachedImg)) return cachedImg;

        InvalidateProcessedImage(img.Id);
        SKBitmap current = baseBmp;
        bool ownsCurrent = false;

        if (needsChroma)
        {
            current = BackgroundRemover.ApplyChromaKey(current, img.ChromaKey);
            ownsCurrent = true;
        }

        if (needsMask)
        {
            var maskBmp = ResolveBitmap(doc, img.EraseMaskAssetId!);
            if (maskBmp != null)
            {
                var masked = BackgroundRemover.ApplyMask(current, maskBmp);
                if (ownsCurrent) current.Dispose();
                current = masked;
                ownsCurrent = true;
            }
        }

        if (ownsCurrent)
        {
            _processedImageCache[key] = current;
            var skImg = SKImage.FromBitmap(current);
            _processedSkImageCache[key] = skImg;
            return skImg;
        }
        return null;
    }

    private void DrawStickerObject(SKCanvas canvas, ProjectDocument doc, StickerObject sticker, SKRect bounds, RenderOptions options)
    {
        if (sticker.Shadow.Enabled)
        {
            using var sp = new SKPaint
            {
                IsAntialias = true,
                ColorFilter = SKColorFilter.CreateBlendMode(sticker.Shadow.Color.ToSKColor(), SKBlendMode.SrcIn),
                MaskFilter = sticker.Shadow.BlurRadius > 0.2f ? ResolveBlurFilter(sticker.Shadow.BlurRadius * 0.5f) : null
            };
            canvas.Save();
            canvas.Translate(sticker.Shadow.OffsetX, sticker.Shadow.OffsetY);
            canvas.SaveLayer(bounds, sp);
            DrawStickerContent(canvas, doc, sticker, bounds, options);
            canvas.Restore();
            canvas.Restore();
        }

        if (sticker.UseTint)
        {
            using var tp = new SKPaint
            {
                ColorFilter = SKColorFilter.CreateBlendMode(
                    BrushShaderBuilder.GetRepresentativeColor(sticker.TintFill).ToSKColor(), SKBlendMode.SrcIn)
            };
            canvas.SaveLayer(bounds, tp);
            DrawStickerContent(canvas, doc, sticker, bounds, options);
            canvas.Restore();
        }
        else
        {
            DrawStickerContent(canvas, doc, sticker, bounds, options);
        }
    }

    private void DrawStickerContent(SKCanvas canvas, ProjectDocument doc, StickerObject sticker, SKRect bounds, RenderOptions options)
    {
        if (!string.IsNullOrEmpty(sticker.EmojiText))
        {
            float size = Math.Min(bounds.Width, bounds.Height) * 0.82f;
            var tf = ResolveEmojiTypeface();
            using var font = new SKFont(tf, size) { Edging = SKFontEdging.Antialias };
            using var p = new SKPaint { IsAntialias = true };
            float w = font.MeasureText(sticker.EmojiText);
            var fm = font.Metrics;
            float baseline = bounds.MidY - (fm.Ascent + fm.Descent) * 0.5f;
            canvas.DrawText(sticker.EmojiText, bounds.MidX - w * 0.5f, baseline, font, p);
            return;
        }

        if (!string.IsNullOrEmpty(sticker.AssetId))
        {
            var img = ResolveRenderImage(doc, sticker.AssetId, options);
            if (img != null)
            {
                using var bmpPaint = new SKPaint { IsAntialias = true };
                var sampling = options.InteractiveQuality ? FastSampling : HighSampling;
                canvas.DrawImage(img, bounds, sampling, bmpPaint);
                return;
            }
        }

        var svgXml = sticker.SvgContent ?? BuiltInCatalog.Stickers.FirstOrDefault(s => s.Id == sticker.StickerId)?.SvgContent;
        if (string.IsNullOrEmpty(svgXml)) return;

        if (!_svgCache.TryGetValue(svgXml, out var svg))
        {
            svg = new SKSvg();
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(svgXml));
            svg.Load(ms);
            _svgCache[svgXml] = svg;
        }

        if (svg.Picture != null)
        {
            var cull = svg.Picture.CullRect;
            if (cull.Width > 0 && cull.Height > 0)
            {
                canvas.Save();
                canvas.Translate(bounds.Left, bounds.Top);
                canvas.Scale(bounds.Width / cull.Width, bounds.Height / cull.Height);
                canvas.DrawPicture(svg.Picture);
                canvas.Restore();
            }
        }
    }

    private void DrawDrawingObject(SKCanvas canvas, DrawingObject drawing)
    {
        if (drawing.Strokes.Count == 0) return;

        bool hasEraser = drawing.Strokes.Any(s => s.Mode == DrawingPenMode.Eraser);
        if (hasEraser) canvas.SaveLayer(null);

        void RenderPass()
        {
            foreach (var stroke in drawing.Strokes)
            {
                if (stroke.Points.Count == 0) continue;

                if (stroke.Mode == DrawingPenMode.Spray)
                {
                    var rng = new Random(stroke.Id.GetHashCode());
                    using var sp = new SKPaint { IsAntialias = true, Color = stroke.Color.ToSKColor(stroke.Opacity * 0.55f) };
                    float rad = Math.Max(4f, stroke.Width * 1.6f);
                    int dots = Math.Clamp((int)(stroke.Width * 1.4f), 4, 24);
                    foreach (var p in stroke.Points)
                    {
                        for (int d = 0; d < dots; d++)
                        {
                            double a = rng.NextDouble() * Math.PI * 2;
                            double r = Math.Sqrt(rng.NextDouble()) * rad;
                            canvas.DrawCircle(p.X + (float)(Math.Cos(a) * r), p.Y + (float)(Math.Sin(a) * r), Math.Max(0.8f, stroke.Width * 0.08f), sp);
                        }
                    }
                    continue;
                }

                if (stroke.Mode == DrawingPenMode.Dotted)
                {
                    using var dp = new SKPaint { IsAntialias = true, Color = stroke.Color.ToSKColor(stroke.Opacity) };
                    float step = Math.Max(stroke.Width * 1.8f, 6f);
                    float dist = 0f;
                    var ptsD = stroke.Points;
                    canvas.DrawCircle(ptsD[0].X, ptsD[0].Y, stroke.Width * 0.5f, dp);
                    for (int i = 1; i < ptsD.Count; i++)
                    {
                        float seg = MathF.Sqrt(MathF.Pow(ptsD[i].X - ptsD[i - 1].X, 2) + MathF.Pow(ptsD[i].Y - ptsD[i - 1].Y, 2));
                        dist += seg;
                        if (dist >= step)
                        {
                            canvas.DrawCircle(ptsD[i].X, ptsD[i].Y, stroke.Width * 0.5f, dp);
                            dist = 0f;
                        }
                    }
                    continue;
                }

                using var path = new SKPath();
                var pts = stroke.Points.Select(p => p.ToSKPoint()).ToList();
                if (drawing.SmoothStrokes)
                    ShapePathBuilder.BuildSmoothPath(path, pts, stroke.Filled);
                else
                {
                    path.MoveTo(pts[0]);
                    for (int i = 1; i < pts.Count; i++) path.LineTo(pts[i]);
                    if (stroke.Filled) path.Close();
                }

                using var paint = new SKPaint
                {
                    IsAntialias = true,
                    StrokeWidth = Math.Max(1f, stroke.Width),
                    StrokeCap = stroke.Mode is DrawingPenMode.Calligraphy or DrawingPenMode.Marker ? SKStrokeCap.Butt : SKStrokeCap.Round,
                    StrokeJoin = SKStrokeJoin.Round,
                    Style = stroke.Filled ? SKPaintStyle.Fill : SKPaintStyle.Stroke,
                    Color = stroke.Color.ToSKColor(stroke.Mode == DrawingPenMode.Marker ? stroke.Opacity * 0.48f : stroke.Opacity)
                };

                switch (stroke.Mode)
                {
                    case DrawingPenMode.Eraser:
                        paint.BlendMode = SKBlendMode.Clear;
                        paint.Color = SKColors.Transparent;
                        break;
                    case DrawingPenMode.Brush:
                        paint.MaskFilter = ResolveBlurFilter(Math.Max(1f, stroke.BlurRadius > 0 ? stroke.BlurRadius : stroke.Width * 0.35f));
                        break;
                    case DrawingPenMode.Calligraphy:
                        paint.StrokeWidth = Math.Max(2f, stroke.Width * 1.4f);
                        paint.StrokeCap = SKStrokeCap.Square;
                        break;
                    case DrawingPenMode.Marker:
                        paint.StrokeWidth = Math.Max(4f, stroke.Width * 1.8f);
                        paint.BlendMode = SKBlendMode.Multiply;
                        break;
                    case DrawingPenMode.Dashed:
                        paint.PathEffect = SKPathEffect.CreateDash([Math.Max(2f, stroke.DashLength), Math.Max(2f, stroke.DashGap)], 0);
                        break;
                    case DrawingPenMode.Neon:
                        using (var glow = paint.Clone())
                        {
                            glow.StrokeWidth = stroke.Width * 2.2f;
                            glow.MaskFilter = ResolveBlurFilter(stroke.Width * 0.9f);
                            canvas.DrawPath(path, glow);
                        }
                        paint.Color = stroke.Color.Lighten(0.65f).ToSKColor(stroke.Opacity);
                        break;
                }

                if (stroke.BlurRadius > 0.2f && stroke.Mode != DrawingPenMode.Brush)
                    paint.MaskFilter = ResolveBlurFilter(stroke.BlurRadius * 0.5f);

                canvas.DrawPath(path, paint);
            }
        }

        RenderPass();
        if (drawing.SymmetryMode != DrawingSymmetryMode.None)
        {
            float cx = drawing.X, cy = drawing.Y;
            if (drawing.SymmetryMode is DrawingSymmetryMode.Horizontal or DrawingSymmetryMode.Quad)
            {
                canvas.Save(); canvas.Translate(cx, cy); canvas.Scale(-1f, 1f); canvas.Translate(-cx, -cy); RenderPass(); canvas.Restore();
            }
            if (drawing.SymmetryMode is DrawingSymmetryMode.Vertical or DrawingSymmetryMode.Quad)
            {
                canvas.Save(); canvas.Translate(cx, cy); canvas.Scale(1f, -1f); canvas.Translate(-cx, -cy); RenderPass(); canvas.Restore();
            }
            if (drawing.SymmetryMode == DrawingSymmetryMode.Quad)
            {
                canvas.Save(); canvas.Translate(cx, cy); canvas.Scale(-1f, -1f); canvas.Translate(-cx, -cy); RenderPass(); canvas.Restore();
            }
            if (drawing.SymmetryMode == DrawingSymmetryMode.Radial6)
            {
                for (int k = 1; k < 6; k++)
                {
                    canvas.Save(); canvas.Translate(cx, cy); canvas.RotateDegrees(k * 60f); canvas.Translate(-cx, -cy); RenderPass(); canvas.Restore();
                }
            }
        }

        if (hasEraser) canvas.Restore();
    }

    private SKMaskFilter? ResolveBlurFilter(float sigma)
    {
        if (sigma <= 0.1f) return null;
        int bucket = (int)MathF.Round(sigma * 4f); // 0.25px quantization
        if (_blurCache.TryGetValue(bucket, out var cached)) return cached;
        if (_blurCache.Count >= MaxBlurCacheEntries)
        {
            foreach (var f in _blurCache.Values) f.Dispose();
            _blurCache.Clear();
        }
        var filter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, bucket / 4f);
        _blurCache[bucket] = filter;
        return filter;
    }

    private SKColorFilter? ResolveColorFilter(
        float brightness, float contrast, float saturation,
        float hue, float temperature, float exposure, ImageFilterPreset preset)
    {
        if (!ColorFilterBuilder.HasAdjustments(brightness, contrast, saturation, hue, temperature, exposure, preset))
            return null;

        var key = $"{brightness:F1}|{contrast:F1}|{saturation:F1}|{hue:F1}|{temperature:F1}|{exposure:F1}|{preset}";
        if (_colorFilterCache.TryGetValue(key, out var cached)) return cached;

        if (_colorFilterCache.Count >= MaxColorFilterEntries)
        {
            foreach (var cf in _colorFilterCache.Values) cf?.Dispose();
            _colorFilterCache.Clear();
        }

        var created = ColorFilterBuilder.Create(brightness, contrast, saturation, hue, temperature, exposure, preset);
        _colorFilterCache[key] = created;
        return created;
    }

    private SKImageFilter ResolveEmbossFilter(EmbossEffect emboss)
    {
        var key = $"{emboss.LightAngleDegrees:F1}|{emboss.Bevel:F2}|{emboss.Intensity:F2}|{emboss.Ambient:F2}|{emboss.SpecularHardness:F2}";
        if (_embossCache.TryGetValue(key, out var cached)) return cached;
        if (_embossCache.Count >= MaxEmbossCacheEntries)
        {
            foreach (var f in _embossCache.Values) f.Dispose();
            _embossCache.Clear();
        }

        var rad = emboss.LightAngleDegrees * MathF.PI / 180f;
        var lightDir = new SKPoint3(MathF.Cos(rad), MathF.Sin(rad), 0.85f);
        float surfaceScale = Math.Max(0.5f, emboss.Bevel * 12f);
        float kd = Math.Clamp(emboss.Intensity * 1.4f, 0.1f, 2f);
        float ks = Math.Clamp(emboss.Ambient * 1.2f, 0.05f, 2f);
        float shininess = Math.Clamp(emboss.SpecularHardness * 24f, 1f, 64f);

        using var diffuse = SKImageFilter.CreateDistantLitDiffuse(lightDir, SKColors.White, surfaceScale, kd);
        using var specular = SKImageFilter.CreateDistantLitSpecular(lightDir, SKColors.White, surfaceScale, ks, shininess);
        var combined = SKImageFilter.CreateBlendMode(SKBlendMode.Screen, diffuse, specular);
        _embossCache[key] = combined;
        return combined;
    }

    private void DrawInnerShadowOnPath(SKCanvas canvas, SKPath path, SKRect bounds, InnerShadowEffect inner)
    {
        canvas.Save();
        canvas.ClipPath(path, SKClipOperation.Intersect, true);
        using var outerFrame = new SKPath();
        outerFrame.AddRect(SKRect.Inflate(bounds, 200, 200));
        outerFrame.Op(path, SKPathOp.Difference, outerFrame);
        canvas.Translate(inner.OffsetX, inner.OffsetY);
        using var sp = new SKPaint
        {
            IsAntialias = true,
            Color = inner.Color.ToSKColor(),
            MaskFilter = inner.BlurRadius > 0.2f ? ResolveBlurFilter(inner.BlurRadius * 0.55f) : null
        };
        canvas.DrawPath(outerFrame, sp);
        canvas.Restore();
    }

    private static void DrawGrid(SKCanvas canvas, SKRect rect, int spacing)
    {
        using var gp = new SKPaint { Color = new SKColor(255, 255, 255, 55), StrokeWidth = 1f, IsAntialias = false };
        for (float x = rect.Left + spacing; x < rect.Right; x += spacing)
            canvas.DrawLine(x, rect.Top, x, rect.Bottom, gp);
        for (float y = rect.Top + spacing; y < rect.Bottom; y += spacing)
            canvas.DrawLine(rect.Left, y, rect.Right, y, gp);

        using var center = new SKPaint { Color = new SKColor(96, 165, 250, 110), StrokeWidth = 1.2f };
        canvas.DrawLine(rect.MidX, rect.Top, rect.MidX, rect.Bottom, center);
        canvas.DrawLine(rect.Left, rect.MidY, rect.Right, rect.MidY, center);
    }

    private static void DrawPersistentGuides(SKCanvas canvas, ProjectDocument doc, SKRect rect, float zoom)
    {
        if (doc.VerticalGuides.Count == 0 && doc.HorizontalGuides.Count == 0) return;
        using var gp = new SKPaint
        {
            Color = new SKColor(14, 165, 233, 210),
            StrokeWidth = Math.Max(1f, 1.2f / Math.Max(0.1f, zoom))
        };
        foreach (var x in doc.VerticalGuides)
            canvas.DrawLine(x, rect.Top, x, rect.Bottom, gp);
        foreach (var y in doc.HorizontalGuides)
            canvas.DrawLine(rect.Left, y, rect.Right, y, gp);
    }

    private static void DrawDistanceBadge(SKCanvas canvas, DistanceBadge b, float zoom)
    {
        float invZ = 1f / Math.Max(0.1f, zoom);
        using var lp = new SKPaint { Color = new SKColor(236, 72, 153, 230), StrokeWidth = 1.4f * invZ, IsAntialias = true };
        canvas.DrawLine(b.X1, b.Y1, b.X2, b.Y2, lp);
        float mx = (b.X1 + b.X2) * 0.5f, my = (b.Y1 + b.Y2) * 0.5f;
        using var font = new SKFont(SKTypeface.Default, 11f * invZ) { Edging = SKFontEdging.Antialias };
        float tw = font.MeasureText(b.Label);
        var pill = SKRect.Create(mx - tw * 0.5f - 5 * invZ, my - 8 * invZ, tw + 10 * invZ, 16 * invZ);
        using var bg = new SKPaint { Color = new SKColor(219, 39, 119, 240), IsAntialias = true };
        using var fg = new SKPaint { Color = SKColors.White, IsAntialias = true };
        canvas.DrawRoundRect(pill, 4 * invZ, 4 * invZ, bg);
        canvas.DrawText(b.Label, mx - tw * 0.5f, my + 4 * invZ, font, fg);
    }

    private void DrawFrameObject(SKCanvas canvas, ProjectDocument doc, FrameObject frame, SKRect bounds, RenderOptions options)
    {
        using var photoClip = ShapePathBuilder.BuildFramePath(frame.Kind, bounds, frame.CornerRadius);

        // Optional Polaroid / Device / Film exterior shell
        if (frame.Kind is FrameKind.Polaroid or FrameKind.PhoneMockup or FrameKind.LaptopMockup or FrameKind.FilmStrip)
        {
            if (frame.Shadow.Enabled)
            {
                using var sp = new SKPaint { IsAntialias = true, Color = frame.Shadow.Color.ToSKColor(), MaskFilter = frame.Shadow.BlurRadius > 0.2f ? ResolveBlurFilter(frame.Shadow.BlurRadius * 0.5f) : null };
                canvas.Save(); canvas.Translate(frame.Shadow.OffsetX, frame.Shadow.OffsetY);
                canvas.DrawRoundRect(bounds, frame.Kind == FrameKind.PhoneMockup ? 36 : 10, frame.Kind == FrameKind.PhoneMockup ? 36 : 10, sp);
                canvas.Restore();
            }
            var shellColor = frame.Kind == FrameKind.Polaroid ? SKColors.White : new SKColor(18, 22, 30);
            using var shellPaint = new SKPaint { IsAntialias = true, Color = shellColor };
            if (frame.Kind == FrameKind.LaptopMockup)
            {
                canvas.DrawRoundRect(SKRect.Create(bounds.Left + bounds.Width * 0.05f, bounds.Top, bounds.Width * 0.9f, bounds.Height * 0.85f), 16, 16, shellPaint);
                canvas.DrawRoundRect(SKRect.Create(bounds.Left, bounds.Top + bounds.Height * 0.85f, bounds.Width, bounds.Height * 0.1f), 8, 8, shellPaint);
            }
            else if (frame.Kind == FrameKind.PhoneMockup)
            {
                canvas.DrawRoundRect(bounds, Math.Min(bounds.Width, bounds.Height) * 0.15f, Math.Min(bounds.Width, bounds.Height) * 0.15f, shellPaint);
            }
            else
            {
                canvas.DrawRoundRect(bounds, 6, 6, shellPaint);
            }
        }
        else if (frame.Shadow.Enabled)
        {
            using var sp = new SKPaint { IsAntialias = true, Color = frame.Shadow.Color.ToSKColor(), MaskFilter = frame.Shadow.BlurRadius > 0.2f ? ResolveBlurFilter(frame.Shadow.BlurRadius * 0.5f) : null };
            canvas.Save(); canvas.Translate(frame.Shadow.OffsetX, frame.Shadow.OffsetY);
            canvas.DrawPath(photoClip, sp);
            canvas.Restore();
        }

        // Photo area inside frame clip
        canvas.Save();
        canvas.ClipPath(photoClip, SKClipOperation.Intersect, true);
        var cb = photoClip.Bounds;
        var img = !string.IsNullOrEmpty(frame.ImageAssetId) ? ResolveRenderImage(doc, frame.ImageAssetId, options) : null;
        if (img != null)
        {
            float baseScale = Math.Max(cb.Width / Math.Max(1, img.Width), cb.Height / Math.Max(1, img.Height)) * Math.Clamp(frame.ImageScale, 0.2f, 6f);
            float dw = img.Width * baseScale, dh = img.Height * baseScale;
            var dest = SKRect.Create(cb.MidX - dw * 0.5f + frame.ImageOffsetX, cb.MidY - dh * 0.5f + frame.ImageOffsetY, dw, dh);
            using var ip = new SKPaint { IsAntialias = true };
            canvas.DrawImage(img, dest, options.InteractiveQuality ? FastSampling : HighSampling, ip);
        }
        else
        {
            // Clean sky/hills Canva-style placeholder inside empty frame
            using var sky = new SKPaint { IsAntialias = true, Shader = SKShader.CreateLinearGradient(new SKPoint(cb.Left, cb.Top), new SKPoint(cb.Left, cb.Bottom), [new SKColor(186, 230, 253), new SKColor(224, 242, 254)], null, SKShaderTileMode.Clamp) };
            canvas.DrawRect(cb, sky);
            using var sun = new SKPaint { IsAntialias = true, Color = new SKColor(253, 224, 71) };
            canvas.DrawCircle(cb.Left + cb.Width * 0.7f, cb.Top + cb.Height * 0.3f, Math.Min(cb.Width, cb.Height) * 0.1f, sun);
            using var hill1 = new SKPaint { IsAntialias = true, Color = new SKColor(74, 222, 128) };
            using var hPath = new SKPath();
            hPath.MoveTo(cb.Left, cb.Bottom);
            hPath.QuadTo(cb.Left + cb.Width * 0.32f, cb.Top + cb.Height * 0.52f, cb.Left + cb.Width * 0.66f, cb.Bottom);
            hPath.Close();
            canvas.DrawPath(hPath, hill1);
            using var hill2 = new SKPaint { IsAntialias = true, Color = new SKColor(22, 163, 74) };
            using var hPath2 = new SKPath();
            hPath2.MoveTo(cb.Left + cb.Width * 0.35f, cb.Bottom);
            hPath2.QuadTo(cb.Left + cb.Width * 0.72f, cb.Top + cb.Height * 0.45f, cb.Right, cb.Bottom);
            hPath2.Close();
            canvas.DrawPath(hPath2, hill2);
        }
        canvas.Restore();

        // Film strip sprockets
        if (frame.Kind == FrameKind.FilmStrip)
        {
            using var hole = new SKPaint { IsAntialias = true, Color = SKColors.White };
            for (int i = 0; i < 6; i++)
            {
                float y = bounds.Top + bounds.Height * (0.12f + i * 0.145f);
                canvas.DrawRoundRect(SKRect.Create(bounds.Left + 6, y, bounds.Width * 0.045f, bounds.Height * 0.075f), 2, 2, hole);
                canvas.DrawRoundRect(SKRect.Create(bounds.Right - bounds.Width * 0.045f - 6, y, bounds.Width * 0.045f, bounds.Height * 0.075f), 2, 2, hole);
            }
        }

        // Crisp border stroke
        if (frame.FrameBorderWidth > 0.2f && frame.Kind != FrameKind.Polaroid)
        {
            using var bp = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = frame.FrameBorderWidth, Color = frame.FrameBorderColor.ToSKColor() };
            canvas.DrawPath(photoClip, bp);
        }
    }

    private static void DrawCropOverlay(SKCanvas canvas, SKRect docRect, SKRect crop, float zoom)
    {
        float invZ = 1f / Math.Max(0.1f, zoom);
        using var scrim = new SKPaint { Color = new SKColor(0, 0, 0, 145) };
        using var outside = new SKPath();
        outside.AddRect(docRect);
        using var hole = new SKPath();
        hole.AddRect(crop);
        using var diff = outside.Op(hole, SKPathOp.Difference);
        if (diff != null) canvas.DrawPath(diff, scrim);

        // Rule of thirds lines
        using var grid = new SKPaint { Color = new SKColor(255, 255, 255, 140), StrokeWidth = 1f * invZ };
        canvas.DrawLine(crop.Left + crop.Width / 3f, crop.Top, crop.Left + crop.Width / 3f, crop.Bottom, grid);
        canvas.DrawLine(crop.Left + crop.Width * 2f / 3f, crop.Top, crop.Left + crop.Width * 2f / 3f, crop.Bottom, grid);
        canvas.DrawLine(crop.Left, crop.Top + crop.Height / 3f, crop.Right, crop.Top + crop.Height / 3f, grid);
        canvas.DrawLine(crop.Left, crop.Top + crop.Height * 2f / 3f, crop.Right, crop.Top + crop.Height * 2f / 3f, grid);

        using var border = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 2f * invZ };
        canvas.DrawRect(crop, border);

        // Bold corner L-handles
        float hl = 18f * invZ;
        using var corner = new SKPaint { Color = new SKColor(56, 189, 248), Style = SKPaintStyle.Stroke, StrokeWidth = 4f * invZ, StrokeCap = SKStrokeCap.Square };
        canvas.DrawLine(crop.Left, crop.Top, crop.Left + hl, crop.Top, corner);
        canvas.DrawLine(crop.Left, crop.Top, crop.Left, crop.Top + hl, corner);
        canvas.DrawLine(crop.Right, crop.Top, crop.Right - hl, crop.Top, corner);
        canvas.DrawLine(crop.Right, crop.Top, crop.Right, crop.Top + hl, corner);
        canvas.DrawLine(crop.Left, crop.Bottom, crop.Left + hl, crop.Bottom, corner);
        canvas.DrawLine(crop.Left, crop.Bottom, crop.Left, crop.Bottom - hl, corner);
        canvas.DrawLine(crop.Right, crop.Bottom, crop.Right - hl, crop.Bottom, corner);
        canvas.DrawLine(crop.Right, crop.Bottom, crop.Right, crop.Bottom - hl, corner);
    }

    private static void DrawPenOverlay(SKCanvas canvas, IReadOnlyList<BezierNode> nodes, SKPoint? cursorDoc, bool closed, float zoom)
    {
        if (nodes.Count == 0) return;
        float invZ = 1f / Math.Max(0.1f, zoom);
        var path = new SKPath();
        path.MoveTo(nodes[0].X, nodes[0].Y);
        for (int i = 0; i < nodes.Count - 1; i++)
        {
            var a = nodes[i]; var b = nodes[i + 1];
            path.CubicTo(a.X + a.OutX, a.Y + a.OutY, b.X + b.InX, b.Y + b.InY, b.X, b.Y);
        }
        if (closed && nodes.Count >= 2)
        {
            var a = nodes[^1]; var b = nodes[0];
            path.CubicTo(a.X + a.OutX, a.Y + a.OutY, b.X + b.InX, b.Y + b.InY, b.X, b.Y);
            path.Close();
        }
        using var stroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2f * invZ, Color = new SKColor(56, 189, 248) };
        canvas.DrawPath(path, stroke);
        path.Dispose();

        if (cursorDoc is SKPoint cur && !closed)
        {
            using var rubber = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f * invZ, Color = new SKColor(56, 189, 248, 170), PathEffect = SKPathEffect.CreateDash([6 * invZ, 4 * invZ], 0) };
            var last = nodes[^1];
            canvas.DrawLine(last.X, last.Y, cur.X, cur.Y, rubber);
        }

        using var handleLine = new SKPaint { IsAntialias = true, Color = new SKColor(244, 114, 182, 200), StrokeWidth = 1.2f * invZ };
        using var nodeFill = new SKPaint { IsAntialias = true, Color = SKColors.White };
        using var nodeStroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.8f * invZ, Color = new SKColor(37, 99, 235) };
        float r = 5f * invZ;
        for (int i = 0; i < nodes.Count; i++)
        {
            var n = nodes[i];
            if (MathF.Abs(n.InX) > 0.5f || MathF.Abs(n.InY) > 0.5f)
            {
                canvas.DrawLine(n.X, n.Y, n.X + n.InX, n.Y + n.InY, handleLine);
                canvas.DrawCircle(n.X + n.InX, n.Y + n.InY, r * 0.7f, handleLine);
            }
            if (MathF.Abs(n.OutX) > 0.5f || MathF.Abs(n.OutY) > 0.5f)
            {
                canvas.DrawLine(n.X, n.Y, n.X + n.OutX, n.Y + n.OutY, handleLine);
                canvas.DrawCircle(n.X + n.OutX, n.Y + n.OutY, r * 0.7f, handleLine);
            }
            var nr = SKRect.Create(n.X - r, n.Y - r, r * 2, r * 2);
            canvas.DrawRect(nr, i == 0 ? new SKPaint { Color = new SKColor(250, 204, 21) } : nodeFill);
            canvas.DrawRect(nr, nodeStroke);
        }
    }

    private static void DrawEyedropperLoupe(SKCanvas canvas, SKPoint docPt, SKColor sampled, SKImage? snap, ProjectDocument doc, float zoom)
    {
        float invZ = 1f / Math.Max(0.1f, zoom);
        // Odd grid (11x11) so a single exact center pixel sits right under the cursor
        const int gridCount = 11;
        const int halfGrid = gridCount / 2; // 5
        float cellViewPx = 10f;
        float cellDoc = cellViewPx * invZ;
        float rad = (gridCount * cellViewPx) * 0.5f * invZ;
        float cx = docPt.X;
        float cy = docPt.Y;

        using var clip = new SKPath();
        clip.AddCircle(cx, cy, rad);
        canvas.Save();
        canvas.ClipPath(clip, SKClipOperation.Intersect, true);
        canvas.DrawColor(new SKColor(28, 30, 36));

        // Draw crisp 11x11 magnified pixel grid sampled directly from the clean unannotated snapshot
        if (snap != null)
        {
            float sx = snap.Width / (float)Math.Max(1, doc.Width);
            float sy = snap.Height / (float)Math.Max(1, doc.Height);
            int basePx = (int)MathF.Floor(docPt.X * sx);
            int basePy = (int)MathF.Floor(docPt.Y * sy);

            using var pxPaint = new SKPaint { IsAntialias = false, Style = SKPaintStyle.Fill };
            if (_sharedLoupeBmp == null || _sharedLoupeBmp.Width != gridCount || _sharedLoupeBmp.Height != gridCount)
            {
                _sharedLoupeBmp?.Dispose();
                _sharedLoupeBmp = new SKBitmap(gridCount, gridCount, SKColorType.Bgra8888, SKAlphaType.Premul);
            }
            using (var gc = new SKCanvas(_sharedLoupeBmp))
            {
                gc.Clear(new SKColor(28, 30, 36));
                var srcRect = SKRect.Create(basePx - halfGrid, basePy - halfGrid, gridCount, gridCount);
                gc.DrawImage(snap, srcRect, SKRect.Create(0, 0, gridCount, gridCount),
                    new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None));
            }

            var dstRect = SKRect.Create(cx - rad, cy - rad, rad * 2f, rad * 2f);
            using var gridImg = SKImage.FromBitmap(_sharedLoupeBmp);
            canvas.DrawImage(gridImg, dstRect, new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None), pxPaint);
        }

        // Crisp thin pixel grid lines between every magnified cell
        using var linePaint = new SKPaint
        {
            IsAntialias = false,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(0.8f * invZ, 0.7f * invZ),
            Color = new SKColor(15, 23, 42, 115)
        };
        for (int i = 0; i <= gridCount; i++)
        {
            float offset = -rad + i * cellDoc;
            canvas.DrawLine(cx + offset, cy - rad, cx + offset, cy + rad, linePaint);
            canvas.DrawLine(cx - rad, cy + offset, cx + rad, cy + offset, linePaint);
        }

        // Crisp double-border highlight square around the exact center pixel
        var centerCell = SKRect.Create(cx - cellDoc * 0.5f, cy - cellDoc * 0.5f, cellDoc, cellDoc);
        using var outerCenter = new SKPaint { IsAntialias = false, Style = SKPaintStyle.Stroke, StrokeWidth = 2.6f * invZ, Color = new SKColor(15, 23, 42, 230) };
        using var innerCenter = new SKPaint { IsAntialias = false, Style = SKPaintStyle.Stroke, StrokeWidth = 1.4f * invZ, Color = SKColors.White };
        canvas.DrawRect(centerCell, outerCenter);
        canvas.DrawRect(centerCell, innerCenter);

        canvas.Restore();

        // Crisp outer circle border matching reference (thin dark ring + subtle sampled accent)
        using var borderDark = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f * invZ, Color = new SKColor(15, 23, 42, 230) };
        using var borderAccent = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.4f * invZ, Color = sampled };
        canvas.DrawCircle(cx, cy, rad + 1.2f * invZ, borderAccent);
        canvas.DrawCircle(cx, cy, rad, borderDark);

        // Compact HEX pill with live color dot tucked neatly beneath the circle
        string hex = $"#{sampled.Red:X2}{sampled.Green:X2}{sampled.Blue:X2}";
        using var font = new SKFont(SKTypeface.Default, 11f * invZ) { Edging = SKFontEdging.Antialias };
        float tw = font.MeasureText(hex);
        float dotGap = 12f * invZ;
        var pill = SKRect.Create(cx - (tw + dotGap) * 0.5f - 7 * invZ, cy + rad + 8 * invZ, tw + dotGap + 14 * invZ, 19 * invZ);
        using var pillBg = new SKPaint { Color = new SKColor(15, 23, 42, 235), IsAntialias = true };
        using var swatchDot = new SKPaint { Color = sampled, IsAntialias = true };
        using var dotRing = new SKPaint { Color = new SKColor(255, 255, 255, 160), Style = SKPaintStyle.Stroke, StrokeWidth = 0.8f * invZ, IsAntialias = true };
        using var fg = new SKPaint { Color = SKColors.White, IsAntialias = true };
        canvas.DrawRoundRect(pill, 5 * invZ, 5 * invZ, pillBg);
        canvas.DrawCircle(pill.Left + 10 * invZ, pill.MidY, 4 * invZ, swatchDot);
        canvas.DrawCircle(pill.Left + 10 * invZ, pill.MidY, 4 * invZ, dotRing);
        canvas.DrawText(hex, pill.Left + 18 * invZ, cy + rad + 21.5f * invZ, font, fg);
    }

    private static void DrawBrushCursorPreview(SKCanvas canvas, SKPoint docPt, float radius, ColorRgba color, float zoom)
    {
        float invZ = 1f / Math.Max(0.1f, zoom);
        using var ring = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.5f * invZ,
            Color = color.ToSKColor(0.85f)
        };
        canvas.DrawCircle(docPt, Math.Max(2f, radius), ring);
    }

    private static void DrawSnapGuide(SKCanvas canvas, SKRect rect, SnapGuide g, float zoom)
    {
        using var p = new SKPaint
        {
            Color = new SKColor(236, 72, 153, 230),
            StrokeWidth = Math.Max(1f, 1.5f / Math.Max(0.1f, zoom)),
            PathEffect = SKPathEffect.CreateDash([6f / zoom, 4f / zoom], 0)
        };
        if (g.IsVertical) canvas.DrawLine(g.Position, rect.Top, g.Position, rect.Bottom, p);
        else canvas.DrawLine(rect.Left, g.Position, rect.Right, g.Position, p);
    }

    private static void DrawMarquee(SKCanvas canvas, SKRect rect, float zoom)
    {
        using var fill = new SKPaint { Color = new SKColor(59, 130, 246, 38) };
        using var border = new SKPaint
        {
            Color = new SKColor(59, 130, 246, 220),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(1f, 1.5f / Math.Max(0.1f, zoom))
        };
        canvas.DrawRect(rect, fill);
        canvas.DrawRect(rect, border);
    }

    private static void DrawSelectionChrome(SKCanvas canvas, ProjectDocument doc, RenderOptions options)
    {
        float invZ = 1f / Math.Max(0.1f, options.ViewportZoom);
        float hr = 6.5f * invZ;

        using var border = new SKPaint { Color = new SKColor(59, 130, 246), Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f * invZ, IsAntialias = true };
        using var handleFill = new SKPaint { Color = SKColors.White, Style = SKPaintStyle.Fill, IsAntialias = true };
        using var handleStroke = new SKPaint { Color = new SKColor(37, 99, 235), Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f * invZ, IsAntialias = true };
        using var lockedBorder = new SKPaint { Color = new SKColor(245, 158, 11), Style = SKPaintStyle.Stroke, StrokeWidth = 1.6f * invZ, PathEffect = SKPathEffect.CreateDash([5 * invZ, 4 * invZ], 0) };

        foreach (var id in options.SelectedIds)
        {
            var obj = doc.FindObjectById(id);
            if (obj == null) continue;
            var rect = SKRect.Create(obj.X - obj.Width * 0.5f, obj.Y - obj.Height * 0.5f, obj.Width, obj.Height);

            canvas.Save();
            canvas.Translate(obj.X, obj.Y);
            canvas.RotateDegrees(obj.Rotation);
            canvas.Translate(-obj.X, -obj.Y);

            canvas.DrawRect(rect, obj.Locked ? lockedBorder : border);

            if (!obj.Locked && options.SelectedIds.Count == 1)
            {
                if (options.ActivePerspectiveObjectId == obj.Id)
                {
                    var pts = new[]
                    {
                        new SKPoint(rect.Left + obj.Perspective.TopLeft.X * rect.Width, rect.Top + obj.Perspective.TopLeft.Y * rect.Height),
                        new SKPoint(rect.Left + obj.Perspective.TopRight.X * rect.Width, rect.Top + obj.Perspective.TopRight.Y * rect.Height),
                        new SKPoint(rect.Left + obj.Perspective.BottomRight.X * rect.Width, rect.Top + obj.Perspective.BottomRight.Y * rect.Height),
                        new SKPoint(rect.Left + obj.Perspective.BottomLeft.X * rect.Width, rect.Top + obj.Perspective.BottomLeft.Y * rect.Height)
                    };
                    using var qPath = new SKPath();
                    qPath.AddPoly(pts, close: true);
                    using var qp = new SKPaint { Color = new SKColor(16, 185, 129), Style = SKPaintStyle.Stroke, StrokeWidth = 2f * invZ, IsAntialias = true };
                    canvas.DrawPath(qPath, qp);
                    foreach (var p in pts)
                    {
                        canvas.DrawCircle(p, hr * 1.2f, handleFill);
                        canvas.DrawCircle(p, hr * 1.2f, qp);
                    }
                }
                else
                {
                    SKPoint[] corners = [new(rect.Left, rect.Top), new(rect.Right, rect.Top), new(rect.Right, rect.Bottom), new(rect.Left, rect.Bottom)];
                    foreach (var c in corners)
                    {
                        canvas.DrawCircle(c, hr, handleFill);
                        canvas.DrawCircle(c, hr, handleStroke);
                    }

                    SKPoint[] sides = [new(rect.Right, rect.MidY), new(rect.MidX, rect.Bottom)];
                    foreach (var s in sides)
                    {
                        var sr = SKRect.Create(s.X - hr * 0.85f, s.Y - hr * 0.85f, hr * 1.7f, hr * 1.7f);
                        canvas.DrawRoundRect(sr, 2 * invZ, 2 * invZ, handleFill);
                        canvas.DrawRoundRect(sr, 2 * invZ, 2 * invZ, handleStroke);
                    }

                    var rotPt = new SKPoint(rect.MidX, rect.Top - 28f * invZ);
                    canvas.DrawLine(rect.MidX, rect.Top, rotPt.X, rotPt.Y, border);
                    canvas.DrawCircle(rotPt, hr * 1.05f, handleFill);
                    canvas.DrawCircle(rotPt, hr * 1.05f, handleStroke);
                }
            }
            canvas.Restore();
        }
    }

    private SKBitmap? ResolveBitmap(ProjectDocument doc, string assetId)
    {
        if (_bitmapCache.TryGetValue(assetId, out var cached)) return cached;
        if (!doc.Assets.TryGetValue(assetId, out var asset)) return null;
        var bmp = SKBitmap.Decode(asset.Data);
        if (bmp != null) _bitmapCache[assetId] = bmp;
        return bmp;
    }

    private SKImage? ResolveRenderImage(ProjectDocument doc, string assetId, RenderOptions options)
    {
        if (options.IsExport)
        {
            if (_fullImageCache.TryGetValue(assetId, out var cachedFull)) return cachedFull;
            var bmp = ResolveBitmap(doc, assetId);
            if (bmp == null) return null;
            var img = SKImage.FromBitmap(bmp);
            _fullImageCache[assetId] = img;
            return img;
        }

        if (_previewImageCache.TryGetValue(assetId, out var cachedPreview)) return cachedPreview;
        var srcBmp = ResolveBitmap(doc, assetId);
        if (srcBmp == null) return null;

        int maxSide = Math.Max(srcBmp.Width, srcBmp.Height);
        if (maxSide <= _previewMaxDim)
        {
            if (_fullImageCache.TryGetValue(assetId, out var existingFull))
                return existingFull;
            var fullImg = SKImage.FromBitmap(srcBmp);
            _fullImageCache[assetId] = fullImg;
            return fullImg;
        }

        float scale = _previewMaxDim / (float)maxSide;
        int pw = Math.Max(1, (int)MathF.Round(srcBmp.Width * scale));
        int ph = Math.Max(1, (int)MathF.Round(srcBmp.Height * scale));
        var info = new SKImageInfo(pw, ph, srcBmp.ColorType, srcBmp.AlphaType);
        using var scaled = srcBmp.Resize(info, HighSampling);
        var previewImg = scaled != null ? SKImage.FromBitmap(scaled) : SKImage.FromBitmap(srcBmp);
        _previewImageCache[assetId] = previewImg;
        return previewImg;
    }

    private SKTypeface ResolveTypeface(ProjectDocument doc, string family, string? customAssetId, bool bold, bool italic)
    {
        if (!string.IsNullOrEmpty(customAssetId))
        {
            if (_customFontCache.TryGetValue(customAssetId, out var cachedTf)) return cachedTf;
            if (doc.Assets.TryGetValue(customAssetId, out var asset))
            {
                using var ms = new MemoryStream(asset.Data);
                var loaded = SKTypeface.FromStream(ms);
                if (loaded != null)
                {
                    _customFontCache[customAssetId] = loaded;
                    return loaded;
                }
            }
        }

        var key = (family ?? "Segoe UI", bold, italic);
        if (_systemFontCache.TryGetValue(key, out var sysCached)) return sysCached;

        if (_systemFontCache.Count >= MaxSystemFontEntries)
        {
            foreach (var f in _systemFontCache.Values) f.Dispose();
            _systemFontCache.Clear();
        }

        var style = new SKFontStyle(
            bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
            SKFontStyleWidth.Normal,
            italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
        var tf = SKTypeface.FromFamilyName(key.Item1, style);
        if (tf != null)
        {
            _systemFontCache[key] = tf;
            return tf;
        }
        return SKTypeface.Default;
    }

    private SKTypeface ResolveEmojiTypeface()
    {
        if (_emojiTypeface != null) return _emojiTypeface;
        var matched = SKFontManager.Default.MatchFamily("Segoe UI Emoji");
        if (matched != null)
        {
            _emojiTypeface = matched;
            _ownsEmojiTypeface = true;
        }
        else
        {
            _emojiTypeface = SKTypeface.Default;
            _ownsEmojiTypeface = false;
        }
        return _emojiTypeface;
    }

    private static void DrawCroppedImage(SKCanvas canvas, SKImage img, Rect2D crop, SKRect dest, bool cover, bool interactiveQuality)
    {
        var src = SKRect.Create(
            crop.X * img.Width, crop.Y * img.Height,
            Math.Max(1, crop.Width * img.Width), Math.Max(1, crop.Height * img.Height));

        using var paint = new SKPaint { IsAntialias = true };
        var sampling = interactiveQuality ? FastSampling : HighSampling;

        if (cover)
        {
            float scale = Math.Max(dest.Width / src.Width, dest.Height / src.Height);
            float dw = src.Width * scale;
            float dh = src.Height * scale;
            var target = SKRect.Create(dest.MidX - dw * 0.5f, dest.MidY - dh * 0.5f, dw, dh);
            canvas.DrawImage(img, src, target, sampling, paint);
        }
        else
        {
            canvas.DrawImage(img, src, dest, sampling, paint);
        }
    }

    private static List<string> WrapText(string text, SKFont font, float maxWidth, float letterSpacing)
    {
        var result = new List<string>();
        foreach (var rawLine in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (string.IsNullOrEmpty(rawLine)) { result.Add(""); continue; }
            var words = rawLine.Split(' ');
            var current = words[0];
            for (int i = 1; i < words.Length; i++)
            {
                var candidate = current + " " + words[i];
                if (MeasureSpacedText(candidate, font, letterSpacing) <= maxWidth)
                    current = candidate;
                else
                {
                    result.Add(current);
                    current = words[i];
                }
            }
            result.Add(current);
        }
        return result;
    }

    public static float MeasureSpacedText(string line, SKFont font, float letterSpacing)
    {
        if (string.IsNullOrEmpty(line)) return 0f;
        float w = font.MeasureText(line);
        if (MathF.Abs(letterSpacing) > 0.01f && line.Length > 1)
            w += letterSpacing * (line.Length - 1);
        return Math.Max(0f, w);
    }

    private static SKPath BuildTextPath(
        List<string> lines, SKFont font,
        float centerX, float centerY, float totalHeight, float lineHeight,
        float ascent, TextAlignmentMode align, float letterSpacing, bool underline, bool strikethrough)
    {
        var combined = new SKPath();
        float startY = centerY - totalHeight * 0.5f - ascent;
        float maxW = lines.Count > 0 ? lines.Max(l => MeasureSpacedText(l, font, letterSpacing)) : 0f;

        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            float lineW = MeasureSpacedText(line, font, letterSpacing);
            float y = startY + i * lineHeight;
            float x = align switch
            {
                TextAlignmentMode.Left => centerX - maxW * 0.5f,
                TextAlignmentMode.Right => centerX + maxW * 0.5f - lineW,
                _ => centerX - lineW * 0.5f
            };

            if (MathF.Abs(letterSpacing) < 0.05f)
            {
                using var lp = font.GetTextPath(line, new SKPoint(x, y));
                combined.AddPath(lp);
            }
            else
            {
                float cursorX = x;
                foreach (var ch in line)
                {
                    var s = ch.ToString();
                    using var gp = font.GetTextPath(s, new SKPoint(cursorX, y));
                    combined.AddPath(gp);
                    cursorX += font.MeasureText(s) + letterSpacing;
                }
            }

            if (underline && lineW > 1f)
            {
                float uy = y + font.Size * 0.12f;
                float uh = Math.Max(2f, font.Size * 0.065f);
                combined.AddRect(SKRect.Create(x, uy, lineW, uh));
            }

            if (strikethrough && lineW > 1f)
            {
                float sy = y - font.Size * 0.28f;
                float sh = Math.Max(2f, font.Size * 0.06f);
                combined.AddRect(SKRect.Create(x, sy, lineW, sh));
            }
        }

        return combined;
    }

    private static void ApplyTextWarp(SKPath path, TextWarpKind warp, float width, float height)
    {
        float halfW = Math.Max(10f, width * 0.5f);
        float amp = Math.Max(8f, height * 0.34f);
        var bounds = path.Bounds;
        var warped = new SKPath();
        using var iter = path.CreateRawIterator();
        var pts = new SKPoint[4];
        SKPathVerb verb;

        SKPoint W(SKPoint p)
        {
            float nx = Math.Clamp(p.X / halfW, -1.2f, 1.2f);
            return warp switch
            {
                TextWarpKind.Wave => new SKPoint(p.X, p.Y + MathF.Sin(nx * MathF.PI) * amp * 0.65f),
                TextWarpKind.Arch => new SKPoint(p.X, p.Y - (1f - nx * nx) * amp),
                TextWarpKind.Arc => new SKPoint(p.X, p.Y + nx * nx * amp * 0.85f),
                TextWarpKind.Flag => new SKPoint(p.X, p.Y + MathF.Sin(nx * MathF.PI * 1.5f) * amp * 0.55f),
                TextWarpKind.Bulge => new SKPoint(p.X, p.Y * (1f + (1f - MathF.Min(1f, nx * nx)) * 0.35f)),
                _ => p
            };
        }

        while ((verb = iter.Next(pts)) != SKPathVerb.Done)
        {
            switch (verb)
            {
                case SKPathVerb.Move: warped.MoveTo(W(pts[0])); break;
                case SKPathVerb.Line: warped.LineTo(W(pts[1])); break;
                case SKPathVerb.Quad: warped.QuadTo(W(pts[1]), W(pts[2])); break;
                case SKPathVerb.Cubic: warped.CubicTo(W(pts[1]), W(pts[2]), W(pts[3])); break;
                case SKPathVerb.Close: warped.Close(); break;
                case SKPathVerb.Conic: warped.ConicTo(W(pts[1]), W(pts[2]), iter.ConicWeight()); break;
            }
        }
        path.Reset();
        path.AddPath(warped);
        warped.Dispose();
    }

    private static SKStrokeJoin ToSKStrokeJoin(StrokeJoinKind j) => j switch
    {
        StrokeJoinKind.Miter => SKStrokeJoin.Miter,
        StrokeJoinKind.Bevel => SKStrokeJoin.Bevel,
        _ => SKStrokeJoin.Round
    };

    private static SKStrokeCap ToSKStrokeCap(StrokeCapKind c) => c switch
    {
        StrokeCapKind.Butt => SKStrokeCap.Butt,
        StrokeCapKind.Square => SKStrokeCap.Square,
        _ => SKStrokeCap.Round
    };

    public byte[]? RenderObjectThumbnailBytes(ProjectDocument doc, SceneObject obj, int size = 28)
    {
        try
        {
            var info = new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info);
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Transparent);
            float scale = Math.Min((size - 4f) / Math.Max(1f, obj.Width), (size - 4f) / Math.Max(1f, obj.Height));
            canvas.Translate(size * 0.5f, size * 0.5f);
            canvas.Scale(scale, scale);
            canvas.Translate(-obj.X, -obj.Y);

            // Fast thumbnail draw: reuse preview mips and skip expensive 3D/shadow/emboss/blur passes
            switch (obj)
            {
                case ImageObject img when !string.IsNullOrEmpty(img.AssetId):
                {
                    var preview = ResolveRenderImage(doc, img.AssetId, new RenderOptions { InteractiveQuality = true });
                    if (preview != null)
                    {
                        var r = SKRect.Create(obj.X - obj.Width * 0.5f, obj.Y - obj.Height * 0.5f, obj.Width, obj.Height);
                        canvas.DrawImage(preview, r, FastSampling);
                    }
                    break;
                }
                case ShapeObject sh:
                {
                    var r = SKRect.Create(obj.X - obj.Width * 0.5f, obj.Y - obj.Height * 0.5f, obj.Width, obj.Height);
                    using var path = ShapePathBuilder.BuildPath(sh, r);
                    using var fp = new SKPaint { IsAntialias = true };
                    BrushShaderBuilder.ApplyBrush(fp, sh.Fill, r, null);
                    canvas.DrawPath(path, fp);
                    break;
                }
                case TextObject txt:
                {
                    var r = SKRect.Create(obj.X - obj.Width * 0.5f, obj.Y - obj.Height * 0.5f, obj.Width, obj.Height);
                    var tf = ResolveTypeface(doc, txt.FontFamily, txt.CustomFontAssetId, txt.Bold, txt.Italic);
                    using var font = new SKFont(tf, Math.Max(8f, txt.FontSize));
                    using var fp = new SKPaint { IsAntialias = true, Color = BrushShaderBuilder.GetRepresentativeColor(txt.Fill).ToSKColor() };
                    var label = string.IsNullOrWhiteSpace(txt.Text) ? "T" : txt.Text.Split('\n')[0];
                    canvas.DrawText(label.Length > 10 ? label[..10] : label, r.Left, r.MidY + font.Size * 0.3f, font, fp);
                    break;
                }
                case FrameObject fr:
                {
                    var r = SKRect.Create(obj.X - obj.Width * 0.5f, obj.Y - obj.Height * 0.5f, obj.Width, obj.Height);
                    using var path = ShapePathBuilder.BuildFramePath(fr.Kind, r, fr.CornerRadius);
                    using var fp = new SKPaint { IsAntialias = true, Color = new SKColor(56, 189, 248, 220) };
                    canvas.DrawPath(path, fp);
                    break;
                }
                default:
                    DrawObject(canvas, doc, obj, new RenderOptions { IsExport = false, InteractiveQuality = true, IncludeOverlays = false });
                    break;
            }

            using var imgSnap = surface.Snapshot();
            using var data = imgSnap.Encode(SKEncodedImageFormat.Png, 80);
            return data.ToArray();
        }
        catch { return null; }
    }

    private static SKBlendMode ToSKBlendMode(LayerBlendMode mode) => mode switch
    {
        LayerBlendMode.Multiply => SKBlendMode.Multiply,
        LayerBlendMode.Screen => SKBlendMode.Screen,
        LayerBlendMode.Overlay => SKBlendMode.Overlay,
        LayerBlendMode.Darken => SKBlendMode.Darken,
        LayerBlendMode.Lighten => SKBlendMode.Lighten,
        LayerBlendMode.ColorDodge => SKBlendMode.ColorDodge,
        LayerBlendMode.ColorBurn => SKBlendMode.ColorBurn,
        LayerBlendMode.SoftLight => SKBlendMode.SoftLight,
        LayerBlendMode.HardLight => SKBlendMode.HardLight,
        LayerBlendMode.Difference => SKBlendMode.Difference,
        _ => SKBlendMode.SrcOver
    };

    public void Dispose()
    {
        InvalidateAssetCaches();
        foreach (var svg in _svgCache.Values) svg.Dispose();
        _svgCache.Clear();
        foreach (var f in _systemFontCache.Values) f.Dispose();
        _systemFontCache.Clear();
        foreach (var f in _blurCache.Values) f.Dispose();
        _blurCache.Clear();
        foreach (var cf in _colorFilterCache.Values) cf?.Dispose();
        _colorFilterCache.Clear();
        foreach (var f in _embossCache.Values) f.Dispose();
        _embossCache.Clear();
        if (_ownsEmojiTypeface) _emojiTypeface?.Dispose();
        _noiseShader?.Dispose();
        _noisePattern?.Dispose();
        _checkerShader?.Dispose();
        _checkerPattern?.Dispose();
    }
}
