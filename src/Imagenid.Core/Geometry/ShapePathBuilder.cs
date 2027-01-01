using Imagenid.Core.Model;
using SkiaSharp;

namespace Imagenid.Core.Geometry;

public static class ShapePathBuilder
{
    public static SKPath BuildPath(ShapeObject shape, SKRect bounds)
    {
        var path = new SKPath();
        var w = Math.Max(4f, bounds.Width);
        var h = Math.Max(4f, bounds.Height);
        var l = bounds.Left;
        var t = bounds.Top;
        var r = bounds.Right;
        var b = bounds.Bottom;
        var cx = bounds.MidX;
        var cy = bounds.MidY;

        // If this shape is the result of a boolean operation, reconstruct and scale its SVG path data
        if (!string.IsNullOrWhiteSpace(shape.CombinedSvgPathData))
        {
            var svgPath = SKPath.ParseSvgPathData(shape.CombinedSvgPathData);
            if (svgPath != null && !svgPath.IsEmpty)
            {
                var sb = svgPath.TightBounds;
                if (sb.Width > 0.01f && sb.Height > 0.01f)
                {
                    var mat = SKMatrix.CreateScaleTranslation(w / sb.Width, h / sb.Height, l - sb.Left * (w / sb.Width), t - sb.Top * (h / sb.Height));
                    svgPath.Transform(mat);
                }
                path.Dispose();
                return svgPath;
            }
            svgPath?.Dispose();
        }

        switch (shape.Kind)
        {
            case ShapeKind.Rectangle:
                path.AddRect(bounds);
                break;

            case ShapeKind.RoundedRectangle:
                if (shape.UsePerCornerRadius)
                {
                    float maxR = Math.Min(w, h) * 0.5f;
                    var rr = new SKRoundRect();
                    rr.SetRectRadii(bounds, [
                        new SKPoint(Math.Clamp(shape.CornerTL, 0, maxR), Math.Clamp(shape.CornerTL, 0, maxR)),
                        new SKPoint(Math.Clamp(shape.CornerTR, 0, maxR), Math.Clamp(shape.CornerTR, 0, maxR)),
                        new SKPoint(Math.Clamp(shape.CornerBR, 0, maxR), Math.Clamp(shape.CornerBR, 0, maxR)),
                        new SKPoint(Math.Clamp(shape.CornerBL, 0, maxR), Math.Clamp(shape.CornerBL, 0, maxR))
                    ]);
                    path.AddRoundRect(rr);
                }
                else
                {
                    var rad = Math.Clamp(shape.CornerRadius, 0f, Math.Min(w, h) * 0.5f);
                    path.AddRoundRect(bounds, rad, rad);
                }
                break;

            case ShapeKind.Circle:
                var radius = Math.Min(w, h) * 0.5f;
                path.AddCircle(cx, cy, radius);
                break;

            case ShapeKind.Ellipse:
                path.AddOval(bounds);
                break;

            case ShapeKind.Triangle:
                path.MoveTo(cx, t);
                path.LineTo(r, b);
                path.LineTo(l, b);
                path.Close();
                break;

            case ShapeKind.RightTriangle:
                path.MoveTo(l, t);
                path.LineTo(r, b);
                path.LineTo(l, b);
                path.Close();
                break;

            case ShapeKind.Diamond:
                path.MoveTo(cx, t);
                path.LineTo(r, cy);
                path.LineTo(cx, b);
                path.LineTo(l, cy);
                path.Close();
                break;

            case ShapeKind.Pentagon:
                AddRegularPolygon(path, bounds, 5, -90f);
                break;

            case ShapeKind.Hexagon:
                AddRegularPolygon(path, bounds, 6, -90f);
                break;

            case ShapeKind.Octagon:
                AddRegularPolygon(path, bounds, 8, -22.5f);
                break;

            case ShapeKind.Polygon:
                AddRegularPolygon(path, bounds, Math.Clamp(shape.PolygonSides, 3, 24), -90f);
                break;

            case ShapeKind.Star:
                AddStar(path, bounds, Math.Clamp(shape.PolygonSides, 4, 24), Math.Clamp(shape.StarInnerRatio, 0.15f, 0.85f));
                break;

            case ShapeKind.Heart:
                path.MoveTo(cx, b - h * 0.06f);
                path.CubicTo(l - w * 0.06f, cy + h * 0.12f, l + w * 0.02f, t - h * 0.02f, cx, t + h * 0.28f);
                path.CubicTo(r - w * 0.02f, t - h * 0.02f, r + w * 0.06f, cy + h * 0.12f, cx, b - h * 0.06f);
                path.Close();
                break;

            case ShapeKind.Drop:
                path.MoveTo(cx, t);
                path.CubicTo(r + w * 0.04f, cy + h * 0.15f, r * 0.96f, b, cx, b);
                path.CubicTo(l + w * 0.04f, b, l - w * 0.04f, cy + h * 0.15f, cx, t);
                path.Close();
                break;

            case ShapeKind.Lightning:
                path.MoveTo(l + w * 0.58f, t);
                path.LineTo(l + w * 0.16f, t + h * 0.52f);
                path.LineTo(l + w * 0.46f, t + h * 0.52f);
                path.LineTo(l + w * 0.34f, b);
                path.LineTo(l + w * 0.84f, t + h * 0.40f);
                path.LineTo(l + w * 0.52f, t + h * 0.40f);
                path.Close();
                break;

            case ShapeKind.Arc:
                path.MoveTo(cx, cy);
                path.ArcTo(bounds, shape.ArcStartDegrees, shape.ArcSweepDegrees, false);
                path.Close();
                break;

            case ShapeKind.Line:
                var thick = Math.Max(4f, Math.Min(w, h) * 0.15f);
                path.AddRoundRect(SKRect.Create(l, cy - thick * 0.5f, w, thick), thick * 0.5f, thick * 0.5f);
                break;

            case ShapeKind.Arrow:
                AddHorizontalArrow(path, bounds, shape.ArrowHeadSize, shape.ArrowShaftThickness, doubleEnded: false);
                break;

            case ShapeKind.DoubleArrow:
                AddHorizontalArrow(path, bounds, shape.ArrowHeadSize, shape.ArrowShaftThickness, doubleEnded: true);
                break;

            case ShapeKind.VerticalArrow:
                var vw = w * Math.Clamp(shape.ArrowShaftThickness, 0.1f, 0.8f);
                var vhHead = h * Math.Clamp(shape.ArrowHeadSize, 0.15f, 0.6f);
                path.MoveTo(cx, t);
                path.LineTo(r, t + vhHead);
                path.LineTo(cx + vw * 0.5f, t + vhHead);
                path.LineTo(cx + vw * 0.5f, b);
                path.LineTo(cx - vw * 0.5f, b);
                path.LineTo(cx - vw * 0.5f, t + vhHead);
                path.LineTo(l, t + vhHead);
                path.Close();
                break;

            case ShapeKind.SpeechBubble1:
                AddSpeechBubble(path, bounds, roundTail: false, thought: false);
                break;

            case ShapeKind.SpeechBubble2:
                AddSpeechBubble(path, bounds, roundTail: true, thought: false);
                break;

            case ShapeKind.SpeechBubble3:
                AddSpeechBubble(path, bounds, roundTail: false, thought: true);
                break;

            case ShapeKind.Post:
                path.MoveTo(l, t);
                path.LineTo(r - w * 0.16f, t);
                path.LineTo(r, cy);
                path.LineTo(r - w * 0.16f, b);
                path.LineTo(l, b);
                path.Close();
                break;

            case ShapeKind.CurvedPost:
                path.MoveTo(l, t);
                path.LineTo(r - w * 0.18f, t);
                path.QuadTo(r + w * 0.04f, cy, r - w * 0.18f, b);
                path.LineTo(l, b);
                path.QuadTo(l + w * 0.12f, cy, l, t);
                path.Close();
                break;

            case ShapeKind.BannerExit:
                path.MoveTo(l, t);
                path.LineTo(r, t);
                path.LineTo(r - w * 0.14f, cy);
                path.LineTo(r, b);
                path.LineTo(l, b);
                path.LineTo(l + w * 0.14f, cy);
                path.Close();
                break;

            case ShapeKind.CustomBezier:
                if (shape.BezierNodes.Count >= 2)
                {
                    BuildCubicBezierPath(path, shape.BezierNodes, bounds, shape.CloseCustomPath);
                }
                else if (shape.CustomBezierPoints.Count >= 2)
                {
                    var pts = shape.CustomBezierPoints
                        .Select(p => new SKPoint(l + p.X * w, t + p.Y * h))
                        .ToList();
                    BuildSmoothPath(path, pts, shape.CloseCustomPath);
                }
                else
                {
                    path.AddRoundRect(bounds, 16f, 16f);
                }
                break;

            default:
                path.AddRect(bounds);
                break;
        }

        // Hollow ring / inner cutout support
        if (shape.RingThicknessNormalized > 0.02f && shape.RingThicknessNormalized < 0.98f)
        {
            float insetRatio = Math.Clamp(shape.RingThicknessNormalized, 0.04f, 0.9f) * 0.5f;
            var inner = SKRect.Create(
                bounds.Left + bounds.Width * insetRatio,
                bounds.Top + bounds.Height * insetRatio,
                Math.Max(2f, bounds.Width * (1f - insetRatio * 2f)),
                Math.Max(2f, bounds.Height * (1f - insetRatio * 2f)));
            var saved = shape.RingThicknessNormalized;
            shape.RingThicknessNormalized = 0f;
            using var innerPath = BuildPath(shape, inner);
            shape.RingThicknessNormalized = saved;
            using var diff = path.Op(innerPath, SKPathOp.Difference);
            if (diff != null && !diff.IsEmpty)
            {
                path.Reset();
                path.AddPath(diff);
            }
        }

        return path;
    }

    private static void AddRegularPolygon(SKPath path, SKRect bounds, int sides, float startAngleDeg)
    {
        var cx = bounds.MidX;
        var cy = bounds.MidY;
        var rx = bounds.Width * 0.5f;
        var ry = bounds.Height * 0.5f;
        for (int i = 0; i < sides; i++)
        {
            var angle = (startAngleDeg + (360f / sides) * i) * MathF.PI / 180f;
            var x = cx + MathF.Cos(angle) * rx;
            var y = cy + MathF.Sin(angle) * ry;
            if (i == 0) path.MoveTo(x, y);
            else path.LineTo(x, y);
        }
        path.Close();
    }

    private static void AddStar(SKPath path, SKRect bounds, int points, float innerRatio)
    {
        var cx = bounds.MidX;
        var cy = bounds.MidY;
        var rx = bounds.Width * 0.5f;
        var ry = bounds.Height * 0.5f;
        var total = points * 2;
        for (int i = 0; i < total; i++)
        {
            var isOuter = i % 2 == 0;
            var scale = isOuter ? 1f : innerRatio;
            var angle = (-90f + (360f / total) * i) * MathF.PI / 180f;
            var x = cx + MathF.Cos(angle) * rx * scale;
            var y = cy + MathF.Sin(angle) * ry * scale;
            if (i == 0) path.MoveTo(x, y);
            else path.LineTo(x, y);
        }
        path.Close();
    }

    private static void AddHorizontalArrow(SKPath path, SKRect bounds, float headSize, float shaftThickness, bool doubleEnded)
    {
        var l = bounds.Left;
        var r = bounds.Right;
        var t = bounds.Top;
        var b = bounds.Bottom;
        var cy = bounds.MidY;
        var w = bounds.Width;
        var h = bounds.Height;
        var shaftH = h * Math.Clamp(shaftThickness, 0.1f, 0.85f);
        var headW = w * Math.Clamp(headSize, 0.12f, 0.45f);

        if (!doubleEnded)
        {
            path.MoveTo(l, cy - shaftH * 0.5f);
            path.LineTo(r - headW, cy - shaftH * 0.5f);
            path.LineTo(r - headW, t);
            path.LineTo(r, cy);
            path.LineTo(r - headW, b);
            path.LineTo(r - headW, cy + shaftH * 0.5f);
            path.LineTo(l, cy + shaftH * 0.5f);
            path.Close();
        }
        else
        {
            path.MoveTo(l, cy);
            path.LineTo(l + headW, t);
            path.LineTo(l + headW, cy - shaftH * 0.5f);
            path.LineTo(r - headW, cy - shaftH * 0.5f);
            path.LineTo(r - headW, t);
            path.LineTo(r, cy);
            path.LineTo(r - headW, b);
            path.LineTo(r - headW, cy + shaftH * 0.5f);
            path.LineTo(l + headW, cy + shaftH * 0.5f);
            path.LineTo(l + headW, b);
            path.Close();
        }
    }

    private static void AddSpeechBubble(SKPath path, SKRect bounds, bool roundTail, bool thought)
    {
        var w = bounds.Width;
        var h = bounds.Height;
        var body = SKRect.Create(bounds.Left, bounds.Top, w, h * 0.78f);
        var rad = Math.Min(body.Width, body.Height) * (roundTail ? 0.42f : 0.18f);

        if (thought)
        {
            path.AddOval(body);
            path.AddCircle(bounds.Left + w * 0.28f, bounds.Top + h * 0.86f, Math.Min(w, h) * 0.065f);
            path.AddCircle(bounds.Left + w * 0.18f, bounds.Top + h * 0.95f, Math.Min(w, h) * 0.04f);
            return;
        }

        path.AddRoundRect(body, rad, rad);
        var tail = new SKPath();
        tail.MoveTo(bounds.Left + w * 0.24f, body.Bottom - 2f);
        tail.LineTo(bounds.Left + w * 0.18f, bounds.Bottom);
        tail.LineTo(bounds.Left + w * 0.42f, body.Bottom - 2f);
        tail.Close();
        path.Op(tail, SKPathOp.Union, path);
        tail.Dispose();
    }

    public static void BuildSmoothPath(SKPath path, IReadOnlyList<SKPoint> points, bool closed)
    {
        if (points.Count == 0) return;
        path.MoveTo(points[0]);
        if (points.Count == 1)
        {
            path.LineTo(points[0].X + 0.1f, points[0].Y + 0.1f);
            return;
        }
        if (points.Count == 2)
        {
            path.LineTo(points[1]);
            if (closed) path.Close();
            return;
        }

        for (int i = 1; i < points.Count - 1; i++)
        {
            var midX = (points[i].X + points[i + 1].X) * 0.5f;
            var midY = (points[i].Y + points[i + 1].Y) * 0.5f;
            path.QuadTo(points[i].X, points[i].Y, midX, midY);
        }
        path.LineTo(points[^1]);
        if (closed) path.Close();
    }

    public static void BuildCubicBezierPath(SKPath path, IReadOnlyList<BezierNode> nodes, SKRect bounds, bool closed)
    {
        if (nodes.Count == 0) return;
        float l = bounds.Left, t = bounds.Top, w = bounds.Width, h = bounds.Height;
        SKPoint Map(float nx, float ny) => new(l + nx * w, t + ny * h);

        path.MoveTo(Map(nodes[0].X, nodes[0].Y));
        for (int i = 0; i < nodes.Count - 1; i++)
        {
            var a = nodes[i];
            var b = nodes[i + 1];
            path.CubicTo(
                Map(a.X + a.OutX, a.Y + a.OutY),
                Map(b.X + b.InX, b.Y + b.InY),
                Map(b.X, b.Y));
        }
        if (closed && nodes.Count >= 2)
        {
            var a = nodes[^1];
            var b = nodes[0];
            path.CubicTo(
                Map(a.X + a.OutX, a.Y + a.OutY),
                Map(b.X + b.InX, b.Y + b.InY),
                Map(b.X, b.Y));
            path.Close();
        }
    }

    public static SKPath BuildFramePath(FrameKind kind, SKRect bounds, float cornerRadius)
    {
        var path = new SKPath();
        float w = Math.Max(8f, bounds.Width), h = Math.Max(8f, bounds.Height);
        float l = bounds.Left, t = bounds.Top, r = bounds.Right, b = bounds.Bottom;
        float cx = bounds.MidX, cy = bounds.MidY;

        switch (kind)
        {
            case FrameKind.Circle:
                path.AddOval(SKRect.Create(cx - Math.Min(w, h) * 0.5f, cy - Math.Min(w, h) * 0.5f, Math.Min(w, h), Math.Min(w, h)));
                break;
            case FrameKind.RoundedArch:
            {
                float rad = Math.Min(w * 0.5f, h * 0.5f);
                var rr = new SKRoundRect();
                float cr = Math.Clamp(cornerRadius, 0f, Math.Min(w, h) * 0.25f);
                rr.SetRectRadii(bounds, [new(rad, rad), new(rad, rad), new(cr, cr), new(cr, cr)]);
                path.AddRoundRect(rr);
                break;
            }
            case FrameKind.Hexagon:
                AddRegularPolygon(path, bounds, 6, -90f);
                break;
            case FrameKind.Star:
                AddStar(path, bounds, 5, 0.45f);
                break;
            case FrameKind.Heart:
                path.MoveTo(cx, b - h * 0.06f);
                path.CubicTo(l - w * 0.06f, cy + h * 0.12f, l + w * 0.02f, t - h * 0.02f, cx, t + h * 0.28f);
                path.CubicTo(r - w * 0.02f, t - h * 0.02f, r + w * 0.06f, cy + h * 0.12f, cx, b - h * 0.06f);
                path.Close();
                break;
            case FrameKind.Diamond:
                path.MoveTo(cx, t); path.LineTo(r, cy); path.LineTo(cx, b); path.LineTo(l, cy); path.Close();
                break;
            case FrameKind.Polaroid:
                path.AddRect(SKRect.Create(l + w * 0.06f, t + h * 0.05f, w * 0.88f, h * 0.72f));
                break;
            case FrameKind.PhoneMockup:
                path.AddRoundRect(SKRect.Create(l + w * 0.06f, t + h * 0.04f, w * 0.88f, h * 0.92f), Math.Min(w, h) * 0.12f, Math.Min(w, h) * 0.12f);
                break;
            case FrameKind.LaptopMockup:
                path.AddRoundRect(SKRect.Create(l + w * 0.09f, t + h * 0.06f, w * 0.82f, h * 0.74f), 12f, 12f);
                break;
            case FrameKind.FilmStrip:
                path.AddRoundRect(SKRect.Create(l + w * 0.08f, t + h * 0.1f, w * 0.84f, h * 0.8f), 6f, 6f);
                break;
            default:
                path.AddRoundRect(bounds, cornerRadius, cornerRadius);
                break;
        }
        return path;
    }
}
