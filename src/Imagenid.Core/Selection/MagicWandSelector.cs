using Imagenid.Core.Model;
using SkiaSharp;

namespace Imagenid.Core.Selection;

public sealed record MagicWandResult(bool[] Mask, int Width, int Height, int SelectedCount, SKRectI Bounds);

public static class MagicWandSelector
{
    public static MagicWandResult SelectRegion(SKBitmap bitmap, int seedX, int seedY, float tolerance, bool contiguous = true)
    {
        int w = bitmap.Width;
        int h = bitmap.Height;
        seedX = Math.Clamp(seedX, 0, Math.Max(0, w - 1));
        seedY = Math.Clamp(seedY, 0, Math.Max(0, h - 1));

        var mask = new bool[w * h];
        if (w <= 0 || h <= 0)
            return new MagicWandResult(mask, w, h, 0, SKRectI.Empty);

        var span = bitmap.GetPixelSpan();
        int bpp = bitmap.BytesPerPixel;
        if (bpp < 4 || span.Length < w * h * bpp)
            return new MagicWandResult(mask, w, h, 0, SKRectI.Empty);

        int seedIdx = (seedY * w + seedX) * bpp;
        byte sb = span[seedIdx];
        byte sg = span[seedIdx + 1];
        byte sr = span[seedIdx + 2];
        byte sa = span[seedIdx + 3];

        // Map tolerance 0..100 to Euclidean RGBA distance
        float maxDist = Math.Clamp(tolerance, 0f, 100f) / 100f * 441.67f;
        float maxDistSq = maxDist * maxDist;

        static bool Matches(ReadOnlySpan<byte> s, int pixelIndex, int bpp, byte sb, byte sg, byte sr, byte sa, float maxDistSq)
        {
            int o = pixelIndex * bpp;
            int db = s[o] - sb;
            int dg = s[o + 1] - sg;
            int dr = s[o + 2] - sr;
            int da = s[o + 3] - sa;
            return (dr * dr + dg * dg + db * db + da * da * 0.5f) <= maxDistSq;
        }

        int minX = w, minY = h, maxX = -1, maxY = -1, count = 0;

        if (!contiguous)
        {
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    int pi = row + x;
                    if (Matches(span, pi, bpp, sb, sg, sr, sa, maxDistSq))
                    {
                        mask[pi] = true;
                        count++;
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }
        }
        else
        {
            var stack = new Stack<int>(1024);
            int start = seedY * w + seedX;
            mask[start] = true;
            stack.Push(start);

            while (stack.Count > 0)
            {
                int pi = stack.Pop();
                int x = pi % w;
                int y = pi / w;
                count++;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;

                if (x > 0 && !mask[pi - 1] && Matches(span, pi - 1, bpp, sb, sg, sr, sa, maxDistSq)) { mask[pi - 1] = true; stack.Push(pi - 1); }
                if (x + 1 < w && !mask[pi + 1] && Matches(span, pi + 1, bpp, sb, sg, sr, sa, maxDistSq)) { mask[pi + 1] = true; stack.Push(pi + 1); }
                if (y > 0 && !mask[pi - w] && Matches(span, pi - w, bpp, sb, sg, sr, sa, maxDistSq)) { mask[pi - w] = true; stack.Push(pi - w); }
                if (y + 1 < h && !mask[pi + w] && Matches(span, pi + w, bpp, sb, sg, sr, sa, maxDistSq)) { mask[pi + w] = true; stack.Push(pi + w); }
            }
        }

        var bounds = count > 0 ? new SKRectI(minX, minY, maxX + 1, maxY + 1) : SKRectI.Empty;
        return new MagicWandResult(mask, w, h, count, bounds);
    }

    public static MagicWandResult Invert(MagicWandResult src)
    {
        var inv = new bool[src.Mask.Length];
        int w = src.Width, h = src.Height;
        int minX = w, minY = h, maxX = -1, maxY = -1, count = 0;
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                int i = row + x;
                if (!src.Mask[i])
                {
                    inv[i] = true;
                    count++;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }
        return new MagicWandResult(inv, w, h, count, count > 0 ? new SKRectI(minX, minY, maxX + 1, maxY + 1) : SKRectI.Empty);
    }

    public static SKBitmap ApplyErase(SKBitmap source, MagicWandResult selection)
    {
        var dst = source.Copy(SKColorType.Bgra8888);
        var span = dst.GetPixelSpan();
        int n = Math.Min(selection.Mask.Length, dst.Width * dst.Height);
        for (int i = 0; i < n; i++)
        {
            if (selection.Mask[i])
            {
                int o = i * 4;
                span[o] = 0; span[o + 1] = 0; span[o + 2] = 0; span[o + 3] = 0;
            }
        }
        return dst;
    }

    public static SKBitmap ApplyTintFill(SKBitmap source, MagicWandResult selection, ColorRgba color, float opacity = 0.85f)
    {
        var dst = source.Copy(SKColorType.Bgra8888);
        var span = dst.GetPixelSpan();
        float a = Math.Clamp(opacity, 0f, 1f);
        float invA = 1f - a;
        int n = Math.Min(selection.Mask.Length, dst.Width * dst.Height);
        for (int i = 0; i < n; i++)
        {
            if (selection.Mask[i])
            {
                int o = i * 4;
                span[o] = (byte)Math.Clamp(span[o] * invA + color.B * a, 0, 255);
                span[o + 1] = (byte)Math.Clamp(span[o + 1] * invA + color.G * a, 0, 255);
                span[o + 2] = (byte)Math.Clamp(span[o + 2] * invA + color.R * a, 0, 255);
                span[o + 3] = Math.Max(span[o + 3], (byte)(color.A * a));
            }
        }
        return dst;
    }

    public static SKBitmap ExtractSelection(SKBitmap source, MagicWandResult selection)
    {
        if (selection.SelectedCount == 0 || selection.Bounds.IsEmpty)
            return new SKBitmap(1, 1, SKColorType.Bgra8888, SKAlphaType.Premul);

        var b = selection.Bounds;
        var outBmp = new SKBitmap(Math.Max(1, b.Width), Math.Max(1, b.Height), SKColorType.Bgra8888, SKAlphaType.Premul);
        var srcSpan = source.GetPixelSpan();
        var dstSpan = outBmp.GetPixelSpan();
        int sw = source.Width, dw = outBmp.Width;

        for (int y = b.Top; y < b.Bottom; y++)
        {
            for (int x = b.Left; x < b.Right; x++)
            {
                int si = y * sw + x;
                if (selection.Mask[si])
                {
                    int so = si * 4;
                    int dOff = ((y - b.Top) * dw + (x - b.Left)) * 4;
                    dstSpan[dOff] = srcSpan[so];
                    dstSpan[dOff + 1] = srcSpan[so + 1];
                    dstSpan[dOff + 2] = srcSpan[so + 2];
                    dstSpan[dOff + 3] = srcSpan[so + 3];
                }
            }
        }
        return outBmp;
    }

    public static SKBitmap BuildOverlayPreview(MagicWandResult selection, ColorRgba? tint = null)
    {
        var c = tint ?? new ColorRgba(6, 182, 212, 130);
        var bmp = new SKBitmap(Math.Max(1, selection.Width), Math.Max(1, selection.Height), SKColorType.Bgra8888, SKAlphaType.Premul);
        var span = bmp.GetPixelSpan();
        int n = Math.Min(selection.Mask.Length, selection.Width * selection.Height);
        // Premultiplied BGRA
        float af = c.A / 255f;
        byte pb = (byte)(c.B * af), pg = (byte)(c.G * af), pr = (byte)(c.R * af), pa = c.A;
        for (int i = 0; i < n; i++)
        {
            if (selection.Mask[i])
            {
                int o = i * 4;
                span[o] = pb; span[o + 1] = pg; span[o + 2] = pr; span[o + 3] = pa;
            }
        }
        return bmp;
    }
}
