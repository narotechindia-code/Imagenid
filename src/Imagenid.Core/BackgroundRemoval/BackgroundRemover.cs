using Imagenid.Core.Model;
using SkiaSharp;

namespace Imagenid.Core.BackgroundRemoval;

/// <summary>
/// Provides local background removal tools:
/// 1) Instant chroma-key / target-color removal with tolerance, soft edge feathering, and spill suppression.
/// 2) Interactive manual Erase / Restore brush backed by a non-destructive alpha mask bitmap.
/// </summary>
public static class BackgroundRemover
{
    public static SKBitmap ApplyChromaKey(SKBitmap source, ChromaKeySettings settings)
    {
        var result = new SKBitmap(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var srcPixels = source.Pixels;
        var outPixels = new SKColor[srcPixels.Length];

        var tr = settings.TargetColor.R;
        var tg = settings.TargetColor.G;
        var tb = settings.TargetColor.B;

        // Normalize max RGB Euclidean distance ~ 441.67
        var tol = Math.Clamp(settings.Tolerance, 0f, 100f) / 100f * 441.67f;
        var smooth = Math.Clamp(settings.SmoothEdge, 0f, 100f) / 100f * 180f;
        var outer = tol + smooth;

        for (int i = 0; i < srcPixels.Length; i++)
        {
            var c = srcPixels[i];
            if (c.Alpha == 0)
            {
                outPixels[i] = c;
                continue;
            }

            float dr = c.Red - tr;
            float dg = c.Green - tg;
            float db = c.Blue - tb;
            float dist = MathF.Sqrt(dr * dr + dg * dg + db * db);

            if (dist <= tol)
            {
                outPixels[i] = new SKColor(c.Red, c.Green, c.Blue, 0);
            }
            else if (smooth > 0.01f && dist < outer)
            {
                float t = (dist - tol) / smooth;
                byte a = (byte)Math.Clamp(MathF.Round(c.Alpha * t), 0, 255);
                byte r = c.Red, g = c.Green, b = c.Blue;
                if (settings.SpillSuppression)
                {
                    float spill = (1f - t) * 0.45f;
                    r = (byte)Math.Clamp(MathF.Round(r - (tr - 128) * spill * 0.35f), 0, 255);
                    g = (byte)Math.Clamp(MathF.Round(g - (tg - 128) * spill * 0.35f), 0, 255);
                    b = (byte)Math.Clamp(MathF.Round(b - (tb - 128) * spill * 0.35f), 0, 255);
                }
                outPixels[i] = new SKColor(r, g, b, a);
            }
            else
            {
                outPixels[i] = c;
            }
        }

        result.Pixels = outPixels;
        return result;
    }

    public static SKBitmap CreateOpaqueMask(int width, int height)
    {
        var mask = new SKBitmap(Math.Max(1, width), Math.Max(1, height), SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(mask);
        canvas.Clear(SKColors.White);
        return mask;
    }

    public static void PaintMaskStroke(
        SKBitmap mask,
        float x0, float y0,
        float x1, float y1,
        float brushRadius,
        float feather,
        bool erase)
    {
        using var canvas = new SKCanvas(mask);
        using var paint = new SKPaint
        {
            IsAntialias = true,
            StrokeWidth = Math.Max(1f, brushRadius * 2f),
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            Style = SKPaintStyle.Stroke,
            Color = erase ? SKColors.Transparent : SKColors.White,
            BlendMode = erase ? SKBlendMode.Clear : SKBlendMode.SrcOver
        };

        var blurSigma = Math.Clamp(feather, 0f, 1f) * brushRadius * 0.45f;
        if (blurSigma > 0.5f)
        {
            paint.MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, blurSigma);
        }

        if (MathF.Abs(x1 - x0) < 0.01f && MathF.Abs(y1 - y0) < 0.01f)
        {
            paint.Style = SKPaintStyle.Fill;
            canvas.DrawCircle(x0, y0, Math.Max(1f, brushRadius), paint);
        }
        else
        {
            canvas.DrawLine(x0, y0, x1, y1, paint);
        }
    }

    public static SKBitmap ApplyMask(SKBitmap source, SKBitmap mask)
    {
        var result = new SKBitmap(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(result);
        canvas.Clear(SKColors.Transparent);
        canvas.DrawBitmap(source, 0, 0);

        using var maskPaint = new SKPaint
        {
            BlendMode = SKBlendMode.DstIn,
            IsAntialias = true
        };
        var dest = SKRect.Create(0, 0, source.Width, source.Height);
        canvas.DrawBitmap(mask, dest, maskPaint);
        return result;
    }

    public static byte[] EncodeMaskPng(SKBitmap mask)
    {
        using var image = SKImage.FromBitmap(mask);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    public static SKColor SampleColor(SKBitmap bitmap, float normalizedX, float normalizedY)
    {
        var px = (int)Math.Clamp(normalizedX * (bitmap.Width - 1), 0, bitmap.Width - 1);
        var py = (int)Math.Clamp(normalizedY * (bitmap.Height - 1), 0, bitmap.Height - 1);
        return bitmap.GetPixel(px, py);
    }

    public static ColorRgba AutoDetectCornerColor(SKBitmap bitmap)
    {
        int w = bitmap.Width, h = bitmap.Height;
        int pad = Math.Clamp(Math.Min(w, h) / 24, 1, 12);
        var samples = new List<SKColor>(16);
        (int X, int Y)[] corners =
        [
            (0, 0), (pad, 0), (0, pad),
            (w - 1, 0), (w - 1 - pad, 0), (w - 1, pad),
            (0, h - 1), (pad, h - 1), (0, h - 1 - pad),
            (w - 1, h - 1), (w - 1 - pad, h - 1), (w - 1, h - 1 - pad)
        ];
        foreach (var (cx, cy) in corners)
        {
            var c = bitmap.GetPixel(Math.Clamp(cx, 0, w - 1), Math.Clamp(cy, 0, h - 1));
            if (c.Alpha > 200) samples.Add(c);
        }
        if (samples.Count == 0) return ColorRgba.White;
        byte r = (byte)samples.OrderBy(c => c.Red).ElementAt(samples.Count / 2).Red;
        byte g = (byte)samples.OrderBy(c => c.Green).ElementAt(samples.Count / 2).Green;
        byte b = (byte)samples.OrderBy(c => c.Blue).ElementAt(samples.Count / 2).Blue;
        return new ColorRgba(r, g, b, 255);
    }
}
