using Imagenid.Core.Model;
using SkiaSharp;

namespace Imagenid.Core.Geometry;

public enum BooleanShapeOp
{
    Union,
    Subtract,
    Intersect,
    Xor
}

public static class ShapeBooleanOps
{
    public static ShapeObject? Combine(IReadOnlyList<ShapeObject> shapes, BooleanShapeOp op)
    {
        if (shapes.Count < 2) return null;

        var skOp = op switch
        {
            BooleanShapeOp.Subtract => SKPathOp.Difference,
            BooleanShapeOp.Intersect => SKPathOp.Intersect,
            BooleanShapeOp.Xor => SKPathOp.Xor,
            _ => SKPathOp.Union
        };

        using var first = BuildTransformedPath(shapes[0]);
        var current = new SKPath(first);

        try
        {
            for (int i = 1; i < shapes.Count; i++)
            {
                using var next = BuildTransformedPath(shapes[i]);
                var combined = current.Op(next, skOp);
                if (combined == null)
                {
                    current.Dispose();
                    return null;
                }
                current.Dispose();
                current = combined;
            }

            if (current.IsEmpty) return null;

            var bounds = current.TightBounds;
            if (bounds.Width < 2f || bounds.Height < 2f) return null;

            var baseShape = (ShapeObject)shapes[0].CloneWithNewIds();
            baseShape.Name = $"{op} Shape";
            baseShape.Kind = ShapeKind.CustomBezier;
            baseShape.X = bounds.MidX;
            baseShape.Y = bounds.MidY;
            baseShape.Width = Math.Max(4f, bounds.Width);
            baseShape.Height = Math.Max(4f, bounds.Height);
            baseShape.Rotation = 0f;
            baseShape.FlipHorizontal = false;
            baseShape.FlipVertical = false;
            baseShape.RingThicknessNormalized = 0f;
            baseShape.CombinedSvgPathData = current.ToSvgPathData();
            return baseShape;
        }
        finally
        {
            current.Dispose();
        }
    }

    private static SKPath BuildTransformedPath(ShapeObject shape)
    {
        var bounds = SKRect.Create(shape.X - shape.Width * 0.5f, shape.Y - shape.Height * 0.5f, shape.Width, shape.Height);
        var path = ShapePathBuilder.BuildPath(shape, bounds);

        if (MathF.Abs(shape.Rotation) > 0.01f || shape.FlipHorizontal || shape.FlipVertical)
        {
            var m = SKMatrix.CreateTranslation(-shape.X, -shape.Y);
            if (shape.FlipHorizontal || shape.FlipVertical)
                m = m.PostConcat(SKMatrix.CreateScale(shape.FlipHorizontal ? -1f : 1f, shape.FlipVertical ? -1f : 1f));
            if (MathF.Abs(shape.Rotation) > 0.01f)
                m = m.PostConcat(SKMatrix.CreateRotationDegrees(shape.Rotation));
            m = m.PostConcat(SKMatrix.CreateTranslation(shape.X, shape.Y));
            path.Transform(m);
        }

        return path;
    }
}
