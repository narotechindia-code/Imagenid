using Imagenid.Core.Model;
using SkiaSharp;

namespace Imagenid.Core.Rendering;

public static class BrushShaderBuilder
{
    public static void ApplyBrush(
        SKPaint paint,
        BrushDefinition brush,
        SKRect bounds,
        Func<string, SKBitmap?>? resolveAsset,
        float opacityMultiplier = 1f)
    {
        paint.Shader = null;
        paint.Color = SKColors.White.WithAlpha((byte)Math.Clamp(MathF.Round(255 * opacityMultiplier), 0, 255));

        switch (brush.Kind)
        {
            case BrushKind.Solid:
                paint.Color = brush.SolidColor.ToSKColor(opacityMultiplier);
                break;

            case BrushKind.LinearGradient:
            {
                var stops = NormalizeStops(brush.Stops, opacityMultiplier);
                var rad = brush.GradientAngleDegrees * MathF.PI / 180f;
                var dx = MathF.Cos(rad);
                var dy = MathF.Sin(rad);
                var halfDiag = MathF.Sqrt(bounds.Width * bounds.Width + bounds.Height * bounds.Height) * 0.5f;
                if (halfDiag < 1f) halfDiag = 10f;
                var p0 = new SKPoint(bounds.MidX - dx * halfDiag, bounds.MidY - dy * halfDiag);
                var p1 = new SKPoint(bounds.MidX + dx * halfDiag, bounds.MidY + dy * halfDiag);
                paint.Shader = SKShader.CreateLinearGradient(
                    p0, p1, stops.Colors, stops.Positions, SKShaderTileMode.Clamp);
                break;
            }

            case BrushKind.RadialGradient:
            {
                var stops = NormalizeStops(brush.Stops, opacityMultiplier);
                var cx = bounds.Left + bounds.Width * brush.RadialCenter.X;
                var cy = bounds.Top + bounds.Height * brush.RadialCenter.Y;
                var radius = Math.Max(1f, Math.Max(bounds.Width, bounds.Height) * Math.Max(0.05f, brush.RadialRadius));
                paint.Shader = SKShader.CreateRadialGradient(
                    new SKPoint(cx, cy), radius, stops.Colors, stops.Positions, SKShaderTileMode.Clamp);
                break;
            }

            case BrushKind.SweepGradient:
            {
                var stops = NormalizeStops(brush.Stops, opacityMultiplier);
                var cx = bounds.Left + bounds.Width * brush.RadialCenter.X;
                var cy = bounds.Top + bounds.Height * brush.RadialCenter.Y;
                var mat = SKMatrix.CreateRotationDegrees(brush.GradientAngleDegrees, cx, cy);
                paint.Shader = SKShader.CreateSweepGradient(
                    new SKPoint(cx, cy), stops.Colors, stops.Positions, SKShaderTileMode.Clamp, 0f, 360f, mat);
                break;
            }

            case BrushKind.Texture:
            {
                if (!string.IsNullOrEmpty(brush.Texture.AssetId) && resolveAsset != null)
                {
                    var bmp = resolveAsset(brush.Texture.AssetId);
                    if (bmp != null)
                    {
                        var tx = CreateTextureMatrix(bmp, bounds, brush.Texture);
                        paint.Shader = SKShader.CreateBitmap(bmp, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat, tx);
                        paint.Color = new SKColor(255, 255, 255, (byte)Math.Clamp(MathF.Round(255 * opacityMultiplier), 0, 255));
                        return;
                    }
                }
                paint.Color = brush.SolidColor.ToSKColor(opacityMultiplier);
                break;
            }
        }
    }

    private static SKMatrix CreateTextureMatrix(SKBitmap bmp, SKRect bounds, TextureSettings tex)
    {
        float scale = Math.Max(0.1f, tex.Scale);
        float sx, sy;
        if (tex.MaintainAspectRatio)
        {
            float baseScale = Math.Max(bounds.Width / bmp.Width, bounds.Height / bmp.Height) * scale;
            sx = baseScale;
            sy = baseScale;
        }
        else
        {
            sx = (bounds.Width / bmp.Width) * scale;
            sy = (bounds.Height / bmp.Height) * scale;
        }

        if (tex.FlipHorizontal) sx = -sx;
        if (tex.FlipVertical) sy = -sy;

        var m = SKMatrix.CreateScaleTranslation(sx, sy, bounds.MidX - (bmp.Width * sx) * 0.5f, bounds.MidY - (bmp.Height * sy) * 0.5f);
        return m;
    }

    public static ColorRgba GetRepresentativeColor(BrushDefinition brush) =>
        brush.Kind == BrushKind.Solid
            ? brush.SolidColor
            : (brush.Stops.Count > 0 ? brush.Stops[brush.Stops.Count / 2].Color : brush.SolidColor);

    private static (SKColor[] Colors, float[] Positions) NormalizeStops(List<GradientStop> raw, float opacity)
    {
        if (raw == null || raw.Count == 0)
            return ([SKColors.White, SKColors.Black], [0f, 1f]);

        var sorted = raw.OrderBy(s => s.Offset).ToList();
        if (sorted.Count == 1)
        {
            var c = sorted[0].Color.ToSKColor(opacity);
            return ([c, c], [0f, 1f]);
        }

        return (
            sorted.Select(s => s.Color.ToSKColor(opacity)).ToArray(),
            sorted.Select(s => Math.Clamp(s.Offset, 0f, 1f)).ToArray()
        );
    }
}
