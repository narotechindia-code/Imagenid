using Imagenid.Core.Model;
using SkiaSharp;

namespace Imagenid.Core.Rendering;

/// <summary>
/// Computes a 3x3 projective homography SKMatrix mapping a rectangle to any 4-point PerspectiveQuad.
/// </summary>
public static class PerspectiveWarp
{
    public static SKMatrix ComputeHomography(SKRect src, PerspectiveQuad quad)
    {
        var dst = new[]
        {
            new SKPoint(src.Left + quad.TopLeft.X * src.Width, src.Top + quad.TopLeft.Y * src.Height),
            new SKPoint(src.Left + quad.TopRight.X * src.Width, src.Top + quad.TopRight.Y * src.Height),
            new SKPoint(src.Left + quad.BottomRight.X * src.Width, src.Top + quad.BottomRight.Y * src.Height),
            new SKPoint(src.Left + quad.BottomLeft.X * src.Width, src.Top + quad.BottomLeft.Y * src.Height)
        };

        var srcPts = new[]
        {
            new SKPoint(src.Left, src.Top),
            new SKPoint(src.Right, src.Top),
            new SKPoint(src.Right, src.Bottom),
            new SKPoint(src.Left, src.Bottom)
        };

        return SolveHomography(srcPts, dst);
    }

    public static SKMatrix SolveHomography(SKPoint[] s, SKPoint[] d)
    {
        // Solve 8x8 linear system A * h = b for homography with h33 = 1
        double[,] a = new double[8, 9];
        for (int i = 0; i < 4; i++)
        {
            double sx = s[i].X, sy = s[i].Y;
            double dx = d[i].X, dy = d[i].Y;

            a[i * 2, 0] = sx;
            a[i * 2, 1] = sy;
            a[i * 2, 2] = 1;
            a[i * 2, 6] = -dx * sx;
            a[i * 2, 7] = -dx * sy;
            a[i * 2, 8] = dx;

            a[i * 2 + 1, 3] = sx;
            a[i * 2 + 1, 4] = sy;
            a[i * 2 + 1, 5] = 1;
            a[i * 2 + 1, 6] = -dy * sx;
            a[i * 2 + 1, 7] = -dy * sy;
            a[i * 2 + 1, 8] = dy;
        }

        // Gaussian elimination with partial pivoting
        for (int col = 0; col < 8; col++)
        {
            int pivotRow = col;
            double maxAbs = Math.Abs(a[col, col]);
            for (int r = col + 1; r < 8; r++)
            {
                double val = Math.Abs(a[r, col]);
                if (val > maxAbs) { maxAbs = val; pivotRow = r; }
            }
            if (maxAbs < 1e-12) return SKMatrix.Identity;

            if (pivotRow != col)
            {
                for (int k = col; k < 9; k++)
                    (a[col, k], a[pivotRow, k]) = (a[pivotRow, k], a[col, k]);
            }

            double pivot = a[col, col];
            for (int r = col + 1; r < 8; r++)
            {
                double factor = a[r, col] / pivot;
                for (int k = col; k < 9; k++)
                    a[r, k] -= factor * a[col, k];
            }
        }

        double[] h = new double[8];
        for (int r = 7; r >= 0; r--)
        {
            double sum = a[r, 8];
            for (int k = r + 1; k < 8; k++)
                sum -= a[r, k] * h[k];
            h[r] = sum / a[r, r];
        }

        return new SKMatrix
        {
            ScaleX = (float)h[0],
            SkewX = (float)h[1],
            TransX = (float)h[2],
            SkewY = (float)h[3],
            ScaleY = (float)h[4],
            TransY = (float)h[5],
            Persp0 = (float)h[6],
            Persp1 = (float)h[7],
            Persp2 = 1f
        };
    }

    public static SKMatrix Create3DRotationMatrix(float rotXDeg, float rotYDeg, float pivotX, float pivotY, float depthFactor = 0.0012f)
    {
        if (MathF.Abs(rotXDeg) < 0.01f && MathF.Abs(rotYDeg) < 0.01f)
            return SKMatrix.Identity;

        // Compute 4x4 projection T2 * Persp * Ry * Rx * T1 and drop Z row/col -> 3x3 SKMatrix
        double rx = rotXDeg * Math.PI / 180.0;
        double ry = rotYDeg * Math.PI / 180.0;
        double cx = Math.Cos(rx), sx = Math.Sin(rx);
        double cy = Math.Cos(ry), sy = Math.Sin(ry);

        // First combine R = Ry * Rx
        double r00 = cy, r01 = sy * sx, r02 = sy * cx;
        double r10 = 0,  r11 = cx,      r12 = -sx;
        double r20 = -sy, r21 = cy * sx, r22 = cy * cx;

        // Apply perspective (w = 1 - depthFactor * z) around pivot
        double[,] m = new double[4, 4]
        {
            { r00, r01, r02, 0 },
            { r10, r11, r12, 0 },
            { r20, r21, r22, 0 },
            { -depthFactor * r20, -depthFactor * r21, -depthFactor * r22, 1 }
        };

        // Pre-multiply with T(-pivot) and post-multiply with T(+pivot)
        var tPre = new double[4, 4]
        {
            { 1, 0, 0, -pivotX },
            { 0, 1, 0, -pivotY },
            { 0, 0, 1, 0 },
            { 0, 0, 0, 1 }
        };
        var tPost = new double[4, 4]
        {
            { 1, 0, 0, pivotX },
            { 0, 1, 0, pivotY },
            { 0, 0, 1, 0 },
            { 0, 0, 0, 1 }
        };

        var a = Mul4(tPost, Mul4(m, tPre));
        double w = Math.Abs(a[3, 3]) < 1e-6 ? 1.0 : a[3, 3];
        return new SKMatrix
        {
            ScaleX = (float)(a[0, 0] / w),
            SkewX  = (float)(a[0, 1] / w),
            TransX = (float)(a[0, 3] / w),
            SkewY  = (float)(a[1, 0] / w),
            ScaleY = (float)(a[1, 1] / w),
            TransY = (float)(a[1, 3] / w),
            Persp0 = (float)(a[3, 0] / w),
            Persp1 = (float)(a[3, 1] / w),
            Persp2 = 1f
        };
    }

    private static double[,] Mul4(double[,] a, double[,] b)
    {
        var r = new double[4, 4];
        for (int i = 0; i < 4; i++)
            for (int j = 0; j < 4; j++)
                for (int k = 0; k < 4; k++)
                    r[i, j] += a[i, k] * b[k, j];
        return r;
    }
}
