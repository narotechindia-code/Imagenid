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

public sealed class RenderOptions
{
    public bool IsExport { get; init; }
    public bool ShowCheckerboard { get; init; } = true;
    public IReadOnlyCollection<string> SelectedIds { get; init; } = [];
    public string? ActivePerspectiveObjectId { get; init; }
    public SKRect? MarqueeSelection { get; init; }
    public IReadOnlyList<SnapGuide> ActiveGuides { get; init; } = [];
    public float ViewportZoom { get; init; } = 1f;
}

public sealed class SceneRenderer : IDisposable
{
    private readonly Dictionary<string, SKBitmap> _bitmapCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SKBitmap> _processedImageCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SKTypeface> _customFontCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SKSvg> _svgCache = new(StringComparer.OrdinalIgnoreCase);
    private SKBitmap? _noisePattern;

    public void InvalidateAssetCaches()
    {
        foreach (var b in _bitmapCache.Values) b.Dispose();
        _bitmapCache.Clear();
        foreach (var b in _processedImageCache.Values) b.Dispose();
        _processedImageCache.Clear();
        foreach (var f in _customFontCache.Values) f.Dispose();
        _customFontCache.Clear();
    }

    public void InvalidateProcessedImage(string objectId)
    {
        var keys = _processedImageCache.Keys.Where(k => k.StartsWith(objectId + "|")).ToList();
        foreach (var k in keys)
        {
            _processedImageCache[k].Dispose();
            _processedImageCache.Remove(k);
        }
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
        var globalFilter = ColorFilterBuilder.Create(
            doc.Effects.Brightness, doc.Effects.Contrast, doc.Effects.Saturation,
            doc.Effects.Hue, doc.Effects.Temperature, doc.Effects.Exposure, doc.Effects.Preset);

        using var globalLayerPaint = globalFilter != null ? new SKPaint { ColorFilter = globalFilter } : null;
        if (globalLayerPaint != null)
            canvas.SaveLayer(docRect, globalLayerPaint);

        // 1. Background
        DrawBackground(canvas, doc, docRect, options);

        // 2. Scene objects (bottom -> top)
        foreach (var obj in doc.Objects)
        {
            if (!obj.Visible) continue;
            DrawObject(canvas, doc, obj, options);
        }

        // 3. Global canvas overlay effects (vignette, noise, stripes)
        DrawCanvasEffects(canvas, doc.Effects, docRect);

        if (globalLayerPaint != null)
            canvas.Restore();

        canvas.Restore();

        // 4. Editor-only overlays (grid, guides, selection handles, marquee)
        if (!options.IsExport)
        {
            if (doc.ShowGrid && doc.GridSpacing >= 8)
                DrawGrid(canvas, docRect, doc.GridSpacing);

            foreach (var g in options.ActiveGuides)
                DrawSnapGuide(canvas, docRect, g, options.ViewportZoom);

            if (options.SelectedIds.Count > 0)
                DrawSelectionChrome(canvas, doc, options);

            if (options.MarqueeSelection is SKRect mr)
                DrawMarquee(canvas, mr, options.ViewportZoom);
        }
    }

    private void DrawBackground(SKCanvas canvas, ProjectDocument doc, SKRect docRect, RenderOptions options)
    {
        if (doc.Background.IsTransparent)
        {
            canvas.Clear(SKColors.Transparent);
            if (!options.IsExport && options.ShowCheckerboard)
                DrawCheckerboard(canvas, docRect, 16);
            return;
        }

        if (!string.IsNullOrEmpty(doc.Background.ImageAssetId))
        {
            var bmp = ResolveBitmap(doc, doc.Background.ImageAssetId);
            if (bmp != null)
            {
                DrawCroppedImage(canvas, bmp, doc.Background.ImageCropNormalized, docRect, cover: doc.Background.ImageCoverMode);
                return;
            }
        }

        using var bgPaint = new SKPaint { IsAntialias = true };
        BrushShaderBuilder.ApplyBrush(bgPaint, doc.Background.Fill, docRect, id => ResolveBitmap(doc, id));
        canvas.DrawRect(docRect, bgPaint);
    }

    private static void DrawCheckerboard(SKCanvas canvas, SKRect rect, float tile)
    {
        using var light = new SKPaint { Color = new SKColor(235, 238, 243) };
        using var dark = new SKPaint { Color = new SKColor(203, 210, 219) };
        canvas.DrawRect(rect, light);
        for (float y = rect.Top; y < rect.Bottom; y += tile)
        {
            int row = (int)((y - rect.Top) / tile);
            for (float x = rect.Left; x < rect.Right; x += tile)
            {
                int col = (int)((x - rect.Left) / tile);
                if ((row + col) % 2 == 1)
                {
                    canvas.DrawRect(SKRect.Create(x, y, Math.Min(tile, rect.Right - x), Math.Min(tile, rect.Bottom - y)), dark);
                }
            }
        }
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
            if (_noisePattern != null)
            {
                using var np = new SKPaint
                {
                    Shader = SKShader.CreateBitmap(_noisePattern, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat),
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
        if (_noisePattern != null) return;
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
                DrawTextObject(canvas, doc, text, bounds);
                break;
            case ShapeObject shape:
                DrawShapeObject(canvas, doc, shape, bounds);
                break;
            case ImageObject img:
                DrawImageObject(canvas, doc, img, bounds);
                break;
            case StickerObject sticker:
                DrawStickerObject(canvas, doc, sticker, bounds);
                break;
            case DrawingObject drawing:
                DrawDrawingObject(canvas, drawing);
                break;
            case GroupObject grp:
                foreach (var child in grp.Children)
                    if (child.Visible) DrawObject(canvas, doc, child, options);
                break;
        }

        if (needLayer)
            canvas.Restore();

        canvas.Restore();
    }

    private void DrawTextObject(SKCanvas canvas, ProjectDocument doc, TextObject text, SKRect bounds)
    {
        var content = text.AllCaps ? (text.Text ?? "").ToUpperInvariant() : (text.Text ?? "");
        if (string.IsNullOrEmpty(content)) return;

        using var typeface = ResolveTypeface(doc, text.FontFamily, text.CustomFontAssetId, text.Bold, text.Italic);
        using var font = new SKFont(typeface, Math.Max(6f, text.FontSize)) { Edging = SKFontEdging.Antialias, Subpixel = true };

        var lines = WrapText(content, font, Math.Max(40f, text.MaxWidth > 0 ? text.MaxWidth : text.Width), text.LetterSpacing);
        var metrics = font.Metrics;
        float lineHeight = (metrics.Descent - metrics.Ascent) * Math.Clamp(text.LineSpacingMultiplier, 0.5f, 4f);
        float totalHeight = lines.Count * lineHeight;
        float maxLineW = lines.Count > 0 ? lines.Max(l => MeasureSpacedText(l, font, text.LetterSpacing)) : 0f;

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
        if (text.Reflection.Enabled)
        {
            DrawTextReflection(canvas, doc, text, font, lines, lineHeight, totalHeight, textBounds);
        }

        // Ground 3D Shadow
        if (text.ThreeD.Enabled && text.ThreeD.GroundShadowEnabled)
        {
            Draw3DGroundShadow(canvas, textBounds, text.ThreeD);
        }

        // Curved text path mode
        if (MathF.Abs(text.CurveAngleDegrees) > 1f && lines.Count == 1)
        {
            DrawCurvedText(canvas, doc, text, font, lines[0], textBounds);
            return;
        }

        // Build unified glyph vector path for crisp 3D extrusion, stroke, emboss, shadow, inner shadow
        using var textPath = BuildTextPath(lines, font, text.X, text.Y, totalHeight, lineHeight, metrics.Ascent, text.Alignment, text.LetterSpacing, text.Underline);

        // 1. 3D Extrusion pass
        if (text.ThreeD.Enabled && text.ThreeD.Depth >= 1f)
        {
            Draw3DExtrusion(canvas, doc, textPath, textBounds, text.Fill, text.Stroke, text.ThreeD);
        }

        // 2. Outer Shadow / Glow
        if (text.Shadow.Enabled)
        {
            using var sp = new SKPaint
            {
                IsAntialias = true,
                Style = SKPaintStyle.Fill,
                Color = text.Shadow.Color.ToSKColor(),
                MaskFilter = text.Shadow.BlurRadius > 0.2f
                    ? SKMaskFilter.CreateBlur(SKBlurStyle.Normal, text.Shadow.BlurRadius * 0.5f)
                    : null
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
                StrokeJoin = SKStrokeJoin.Round,
                StrokeCap = SKStrokeCap.Round
            };
            BrushShaderBuilder.ApplyBrush(stp, text.Stroke.Fill, textBounds, id => ResolveBitmap(doc, id));
            if (text.BlurRadius > 0.2f)
                stp.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, text.BlurRadius * 0.5f);
            canvas.DrawPath(textPath, stp);
        }

        // 4. Primary Fill
        using var fillPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        BrushShaderBuilder.ApplyBrush(fillPaint, text.Fill, textBounds, id => ResolveBitmap(doc, id));
        if (text.BlurRadius > 0.2f)
            fillPaint.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, text.BlurRadius * 0.5f);

        if (text.Emboss.Enabled)
        {
            fillPaint.ImageFilter = CreateEmbossFilter(text.Emboss);
        }

        canvas.DrawPath(textPath, fillPaint);

        // 5. Inner Shadow clipped to glyphs
        if (text.InnerShadow.Enabled)
        {
            DrawInnerShadowOnPath(canvas, textPath, textBounds, text.InnerShadow);
        }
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
                MaskFilter = text.Shadow.BlurRadius > 0.2f ? SKMaskFilter.CreateBlur(SKBlurStyle.Normal, text.Shadow.BlurRadius * 0.5f) : null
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

    private void DrawTextReflection(SKCanvas canvas, ProjectDocument doc, TextObject text, SKFont font, List<string> lines, float lineHeight, float totalHeight, SKRect textBounds)
    {
        var mirrorY = textBounds.Bottom + text.Reflection.OffsetY;
        using var reflPath = BuildTextPath(lines, font, text.X, text.Y, totalHeight, lineHeight, font.Metrics.Ascent, text.Alignment, text.LetterSpacing, text.Underline);

        canvas.Save();
        canvas.Translate(0, mirrorY + textBounds.Bottom);
        canvas.Scale(1f, -1f);
        canvas.Translate(0, -textBounds.Bottom + text.Reflection.OffsetY * 0.5f);

        using var maskLayer = new SKPaint { BlendMode = SKBlendMode.SrcOver };
        var reflBounds = SKRect.Create(textBounds.Left - 20, textBounds.Top - 20, textBounds.Width + 40, textBounds.Height + 40);
        canvas.SaveLayer(reflBounds, maskLayer);

        using var fp = new SKPaint { IsAntialias = true };
        BrushShaderBuilder.ApplyBrush(fp, text.Fill, textBounds, id => ResolveBitmap(doc, id), Math.Clamp(text.Reflection.Opacity, 0f, 1f));
        canvas.DrawPath(reflPath, fp);

        // Vertical fade mask
        float fadeTop = textBounds.Bottom;
        float fadeBottom = textBounds.Bottom - textBounds.Height * Math.Clamp(text.Reflection.FadeLength, 0.15f, 1f);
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
            MaskFilter = threeD.GroundShadowBlur > 0.5f
                ? SKMaskFilter.CreateBlur(SKBlurStyle.Normal, threeD.GroundShadowBlur * 0.6f)
                : null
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
        ThreeDSettings threeD)
    {
        int steps = Math.Clamp((int)MathF.Ceiling(threeD.Depth * Math.Clamp(threeD.Quality, 8, 48) / 24f), 2, 72);
        float maxDepth = Math.Clamp(threeD.Depth, 1f, 120f);
        float angleRad = threeD.ObliqueAngleDegrees * MathF.PI / 180f;
        float lightRad = threeD.LightAngleDegrees * MathF.PI / 180f;

        ColorRgba baseSide = threeD.DepthFillMode switch
        {
            ThreeDFillMode.SolidColor => threeD.DepthFill.SolidColor,
            ThreeDFillMode.Gradient => BrushShaderBuilder.GetRepresentativeColor(threeD.DepthFill),
            _ => BrushShaderBuilder.GetRepresentativeColor(frontFill).Darken(Math.Clamp(threeD.Darken, 0.1f, 0.9f))
        };

        for (int i = steps; i >= 1; i--)
        {
            float t = (float)i / steps; // 1 = farthest back, 0 = front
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

            using var layerPaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = c };
            if (threeD.DepthFillMode == ThreeDFillMode.Gradient && i == steps)
            {
                BrushShaderBuilder.ApplyBrush(layerPaint, threeD.DepthFill, bounds, id => ResolveBitmap(doc, id));
            }
            canvas.DrawPath(basePath, layerPaint);

            if (threeD.IncludeStroke && stroke.Enabled && stroke.Width > 0.2f)
            {
                using var st = new SKPaint
                {
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = stroke.Width * 2f,
                    StrokeJoin = SKStrokeJoin.Round,
                    Color = c
                };
                canvas.DrawPath(basePath, st);
            }

            canvas.Restore();
        }
    }

    private void DrawShapeObject(SKCanvas canvas, ProjectDocument doc, ShapeObject shape, SKRect bounds)
    {
        using var path = ShapePathBuilder.BuildPath(shape, bounds);

        if (shape.ThreeD.Enabled && shape.ThreeD.GroundShadowEnabled)
            Draw3DGroundShadow(canvas, bounds, shape.ThreeD);

        if (shape.ThreeD.Enabled && shape.ThreeD.Depth >= 1f)
            Draw3DExtrusion(canvas, doc, path, bounds, shape.Fill, shape.Stroke, shape.ThreeD);

        if (shape.Shadow.Enabled)
        {
            using var sp = new SKPaint
            {
                IsAntialias = true,
                Color = shape.Shadow.Color.ToSKColor(),
                MaskFilter = shape.Shadow.BlurRadius > 0.2f ? SKMaskFilter.CreateBlur(SKBlurStyle.Normal, shape.Shadow.BlurRadius * 0.5f) : null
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
            fillPaint.ImageFilter = CreateEmbossFilter(shape.Emboss);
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
                StrokeJoin = SKStrokeJoin.Round
            };
            BrushShaderBuilder.ApplyBrush(stp, shape.Stroke.Fill, bounds, id => ResolveBitmap(doc, id));
            canvas.DrawPath(path, stp);
        }
    }

    private void DrawImageObject(SKCanvas canvas, ProjectDocument doc, ImageObject img, SKRect bounds)
    {
        if (string.IsNullOrEmpty(img.AssetId)) return;
        var baseBmp = ResolveBitmap(doc, img.AssetId);
        if (baseBmp == null) return;

        var processed = ResolveProcessedImage(doc, img, baseBmp);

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
                MaskFilter = img.Shadow.BlurRadius > 0.2f ? SKMaskFilter.CreateBlur(SKBlurStyle.Normal, img.Shadow.BlurRadius * 0.5f) : null
            };
            canvas.Save();
            canvas.Translate(img.Shadow.OffsetX, img.Shadow.OffsetY);
            canvas.DrawPath(clipPath, sp);
            canvas.Restore();
        }

        canvas.Save();
        canvas.ClipPath(clipPath, SKClipOperation.Intersect, true);

        using var imgPaint = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High };
        var cf = ColorFilterBuilder.Create(
            img.Adjustments.Brightness, img.Adjustments.Contrast, img.Adjustments.Saturation,
            img.Adjustments.Hue, img.Adjustments.Temperature, img.Adjustments.Exposure, img.Adjustments.Preset);
        if (cf != null) imgPaint.ColorFilter = cf;
        if (img.Adjustments.Blur > 0.2f)
            imgPaint.ImageFilter = SKImageFilter.CreateBlur(img.Adjustments.Blur * 0.6f, img.Adjustments.Blur * 0.6f);
        else if (img.Adjustments.Sharpen > 1f)
        {
            float amt = img.Adjustments.Sharpen / 100f * 1.4f;
            float[] kernel = [0, -amt, 0, -amt, 1 + 4 * amt, -amt, 0, -amt, 0];
            imgPaint.ImageFilter = SKImageFilter.CreateMatrixConvolution(new SKSizeI(3, 3), kernel, 1f, 0f, new SKPointI(1, 1), SKShaderTileMode.Clamp, true);
        }

        var src = SKRect.Create(
            img.CropNormalized.X * processed.Width,
            img.CropNormalized.Y * processed.Height,
            Math.Max(1, img.CropNormalized.Width * processed.Width),
            Math.Max(1, img.CropNormalized.Height * processed.Height));

        canvas.DrawBitmap(processed, src, bounds, imgPaint);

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

    private SKBitmap ResolveProcessedImage(ProjectDocument doc, ImageObject img, SKBitmap baseBmp)
    {
        bool needsChroma = img.ChromaKey.Enabled;
        bool needsMask = !string.IsNullOrEmpty(img.EraseMaskAssetId);
        if (!needsChroma && !needsMask) return baseBmp;

        var key = $"{img.Id}|{img.AssetId}|{img.ChromaKey.Enabled}|{img.ChromaKey.TargetColor.ToHex()}|{img.ChromaKey.Tolerance:F1}|{img.ChromaKey.SmoothEdge:F1}|{img.ChromaKey.SpillSuppression}|{img.EraseMaskAssetId}";
        if (_processedImageCache.TryGetValue(key, out var cached)) return cached;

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

        if (ownsCurrent) _processedImageCache[key] = current;
        return current;
    }

    private void DrawStickerObject(SKCanvas canvas, ProjectDocument doc, StickerObject sticker, SKRect bounds)
    {
        if (sticker.Shadow.Enabled)
        {
            using var sp = new SKPaint
            {
                IsAntialias = true,
                ColorFilter = SKColorFilter.CreateBlendMode(sticker.Shadow.Color.ToSKColor(), SKBlendMode.SrcIn),
                MaskFilter = sticker.Shadow.BlurRadius > 0.2f ? SKMaskFilter.CreateBlur(SKBlurStyle.Normal, sticker.Shadow.BlurRadius * 0.5f) : null
            };
            canvas.Save();
            canvas.Translate(sticker.Shadow.OffsetX, sticker.Shadow.OffsetY);
            canvas.SaveLayer(bounds, sp);
            DrawStickerContent(canvas, doc, sticker, bounds);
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
            DrawStickerContent(canvas, doc, sticker, bounds);
            canvas.Restore();
        }
        else
        {
            DrawStickerContent(canvas, doc, sticker, bounds);
        }
    }

    private void DrawStickerContent(SKCanvas canvas, ProjectDocument doc, StickerObject sticker, SKRect bounds)
    {
        if (!string.IsNullOrEmpty(sticker.EmojiText))
        {
            float size = Math.Min(bounds.Width, bounds.Height) * 0.82f;
            using var tf = SKFontManager.Default.MatchFamily("Segoe UI Emoji") ?? SKTypeface.Default;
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
            var bmp = ResolveBitmap(doc, sticker.AssetId);
            if (bmp != null)
            {
                canvas.DrawBitmap(bmp, bounds, new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High });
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

    private static void DrawDrawingObject(SKCanvas canvas, DrawingObject drawing)
    {
        if (drawing.Strokes.Count == 0) return;

        canvas.SaveLayer(null);
        foreach (var stroke in drawing.Strokes)
        {
            if (stroke.Points.Count == 0) continue;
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
                StrokeCap = SKStrokeCap.Round,
                StrokeJoin = SKStrokeJoin.Round,
                Style = stroke.Filled ? SKPaintStyle.Fill : SKPaintStyle.Stroke,
                Color = stroke.Color.ToSKColor(stroke.Opacity)
            };

            switch (stroke.Mode)
            {
                case DrawingPenMode.Eraser:
                    paint.BlendMode = SKBlendMode.Clear;
                    paint.Color = SKColors.Transparent;
                    break;
                case DrawingPenMode.Brush:
                    paint.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, Math.Max(1f, stroke.BlurRadius > 0 ? stroke.BlurRadius : stroke.Width * 0.35f));
                    break;
                case DrawingPenMode.Dashed:
                    paint.PathEffect = SKPathEffect.CreateDash([Math.Max(2f, stroke.DashLength), Math.Max(2f, stroke.DashGap)], 0);
                    break;
                case DrawingPenMode.Neon:
                    using (var glow = paint.Clone())
                    {
                        glow.StrokeWidth = stroke.Width * 2.2f;
                        glow.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, stroke.Width * 0.9f);
                        canvas.DrawPath(path, glow);
                    }
                    paint.Color = stroke.Color.Lighten(0.65f).ToSKColor(stroke.Opacity);
                    break;
            }

            if (stroke.BlurRadius > 0.2f && stroke.Mode != DrawingPenMode.Brush)
                paint.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, stroke.BlurRadius * 0.5f);

            canvas.DrawPath(path, paint);
        }
        canvas.Restore();
    }

    private static SKImageFilter CreateEmbossFilter(EmbossEffect emboss)
    {
        var rad = emboss.LightAngleDegrees * MathF.PI / 180f;
        var lightDir = new SKPoint3(MathF.Cos(rad), MathF.Sin(rad), 0.85f);
        float surfaceScale = Math.Max(0.5f, emboss.Bevel * 12f);
        float kd = Math.Clamp(emboss.Intensity * 1.4f, 0.1f, 2f);
        float ks = Math.Clamp(emboss.Ambient * 1.2f, 0.05f, 2f);
        float shininess = Math.Clamp(emboss.SpecularHardness * 24f, 1f, 64f);

        using var diffuse = SKImageFilter.CreateDistantLitDiffuse(lightDir, SKColors.White, surfaceScale, kd);
        using var specular = SKImageFilter.CreateDistantLitSpecular(lightDir, SKColors.White, surfaceScale, ks, shininess);
        return SKImageFilter.CreateBlendMode(SKBlendMode.Screen, diffuse, specular);
    }

    private static void DrawInnerShadowOnPath(SKCanvas canvas, SKPath path, SKRect bounds, InnerShadowEffect inner)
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
            MaskFilter = inner.BlurRadius > 0.2f ? SKMaskFilter.CreateBlur(SKBlurStyle.Normal, inner.BlurRadius * 0.55f) : null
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

                    // Side handles (width / wrap)
                    SKPoint[] sides = [new(rect.Right, rect.MidY), new(rect.MidX, rect.Bottom)];
                    foreach (var s in sides)
                    {
                        var sr = SKRect.Create(s.X - hr * 0.85f, s.Y - hr * 0.85f, hr * 1.7f, hr * 1.7f);
                        canvas.DrawRoundRect(sr, 2 * invZ, 2 * invZ, handleFill);
                        canvas.DrawRoundRect(sr, 2 * invZ, 2 * invZ, handleStroke);
                    }

                    // Rotate handle above top-center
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

        var style = new SKFontStyle(
            bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
            SKFontStyleWidth.Normal,
            italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
        return SKTypeface.FromFamilyName(family, style) ?? SKTypeface.Default;
    }

    private static void DrawCroppedImage(SKCanvas canvas, SKBitmap bmp, Rect2D crop, SKRect dest, bool cover)
    {
        var src = SKRect.Create(
            crop.X * bmp.Width, crop.Y * bmp.Height,
            Math.Max(1, crop.Width * bmp.Width), Math.Max(1, crop.Height * bmp.Height));

        if (cover)
        {
            float scale = Math.Max(dest.Width / src.Width, dest.Height / src.Height);
            float dw = src.Width * scale;
            float dh = src.Height * scale;
            var target = SKRect.Create(dest.MidX - dw * 0.5f, dest.MidY - dh * 0.5f, dw, dh);
            canvas.DrawBitmap(bmp, src, target, new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High });
        }
        else
        {
            canvas.DrawBitmap(bmp, src, dest, new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.High });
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
        float ascent, TextAlignmentMode align, float letterSpacing, bool underline)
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
        }

        return combined;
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
        _noisePattern?.Dispose();
    }
}
