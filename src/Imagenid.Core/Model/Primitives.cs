using System.Text.Json.Serialization;
using SkiaSharp;

namespace Imagenid.Core.Model;

public sealed class Point2D
{
    public float X { get; set; }
    public float Y { get; set; }

    public Point2D() { }
    public Point2D(float x, float y) { X = x; Y = y; }
    public Point2D Clone() => new(X, Y);
    public SKPoint ToSKPoint() => new(X, Y);
}

public sealed class Rect2D
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Width { get; set; } = 1f;
    public float Height { get; set; } = 1f;

    public Rect2D() { }
    public Rect2D(float x, float y, float width, float height)
    {
        X = x; Y = y; Width = width; Height = height;
    }

    public Rect2D Clone() => new(X, Y, Width, Height);
    public SKRect ToSKRect() => SKRect.Create(X, Y, Width, Height);
}

public sealed class ColorRgba
{
    public byte A { get; set; } = 255;
    public byte R { get; set; } = 255;
    public byte G { get; set; } = 255;
    public byte B { get; set; } = 255;

    public ColorRgba() { }
    public ColorRgba(byte r, byte g, byte b, byte a = 255)
    {
        R = r; G = g; B = b; A = a;
    }

    public static ColorRgba White => new(255, 255, 255, 255);
    public static ColorRgba Black => new(0, 0, 0, 255);
    public static ColorRgba Transparent => new(0, 0, 0, 0);

    public SKColor ToSKColor(float opacityMultiplier = 1f)
    {
        var alpha = (byte)Math.Clamp(MathF.Round(A * Math.Clamp(opacityMultiplier, 0f, 1f)), 0, 255);
        return new SKColor(R, G, B, alpha);
    }

    public static ColorRgba FromSKColor(SKColor c) => new(c.Red, c.Green, c.Blue, c.Alpha);

    public string ToHex(bool includeAlpha = true) =>
        includeAlpha ? $"#{A:X2}{R:X2}{G:X2}{B:X2}" : $"#{R:X2}{G:X2}{B:X2}";

    public static ColorRgba FromHex(string hex, ColorRgba? fallback = null)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback?.Clone() ?? White;
        var s = hex.Trim().TrimStart('#');
        try
        {
            if (s.Length == 6)
            {
                var r = Convert.ToByte(s[..2], 16);
                var g = Convert.ToByte(s[2..4], 16);
                var b = Convert.ToByte(s[4..6], 16);
                return new ColorRgba(r, g, b, 255);
            }
            if (s.Length == 8)
            {
                var a = Convert.ToByte(s[..2], 16);
                var r = Convert.ToByte(s[2..4], 16);
                var g = Convert.ToByte(s[4..6], 16);
                var b = Convert.ToByte(s[6..8], 16);
                return new ColorRgba(r, g, b, a);
            }
        }
        catch { }
        return fallback?.Clone() ?? White;
    }

    public ColorRgba Clone() => new(R, G, B, A);
    public ColorRgba Darken(float factor)
    {
        var f = Math.Clamp(1f - factor, 0f, 1f);
        return new ColorRgba((byte)(R * f), (byte)(G * f), (byte)(B * f), A);
    }
    public ColorRgba Lighten(float factor)
    {
        var f = Math.Clamp(factor, 0f, 1f);
        return new ColorRgba(
            (byte)(R + (255 - R) * f),
            (byte)(G + (255 - G) * f),
            (byte)(B + (255 - B) * f),
            A);
    }
}

public sealed class GradientStop
{
    public float Offset { get; set; }
    public ColorRgba Color { get; set; } = ColorRgba.White;

    public GradientStop() { }
    public GradientStop(float offset, ColorRgba color)
    {
        Offset = Math.Clamp(offset, 0f, 1f);
        Color = color;
    }

    public GradientStop Clone() => new(Offset, Color.Clone());
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BrushKind
{
    Solid,
    LinearGradient,
    RadialGradient,
    SweepGradient,
    Texture
}

public sealed class TextureSettings
{
    public string? AssetId { get; set; }
    public float Scale { get; set; } = 1f;
    public bool MaintainAspectRatio { get; set; } = true;
    public bool FlipHorizontal { get; set; }
    public bool FlipVertical { get; set; }
    public bool RotateWithObject { get; set; } = true;
    public Rect2D CropNormalized { get; set; } = new(0, 0, 1, 1);

    public TextureSettings Clone() => new()
    {
        AssetId = AssetId,
        Scale = Scale,
        MaintainAspectRatio = MaintainAspectRatio,
        FlipHorizontal = FlipHorizontal,
        FlipVertical = FlipVertical,
        RotateWithObject = RotateWithObject,
        CropNormalized = CropNormalized.Clone()
    };
}

public sealed class BrushDefinition
{
    public BrushKind Kind { get; set; } = BrushKind.Solid;
    public ColorRgba SolidColor { get; set; } = ColorRgba.White;
    public float GradientAngleDegrees { get; set; } = 0f;
    public Point2D RadialCenter { get; set; } = new(0.5f, 0.5f);
    public float RadialRadius { get; set; } = 0.65f;
    public List<GradientStop> Stops { get; set; } =
    [
        new(0f, new ColorRgba(79, 70, 229)),
        new(1f, new ColorRgba(236, 72, 153))
    ];
    public TextureSettings Texture { get; set; } = new();

    public static BrushDefinition Solid(ColorRgba color) => new()
    {
        Kind = BrushKind.Solid,
        SolidColor = color.Clone()
    };

    public static BrushDefinition SolidHex(string hex) => Solid(ColorRgba.FromHex(hex));

    public static BrushDefinition Linear(float angleDeg, params (float offset, string hex)[] stops) => new()
    {
        Kind = BrushKind.LinearGradient,
        GradientAngleDegrees = angleDeg,
        Stops = stops.Select(s => new GradientStop(s.offset, ColorRgba.FromHex(s.hex))).ToList()
    };

    public static BrushDefinition Radial(float cx, float cy, float radius, params (float offset, string hex)[] stops) => new()
    {
        Kind = BrushKind.RadialGradient,
        RadialCenter = new Point2D(cx, cy),
        RadialRadius = radius,
        Stops = stops.Select(s => new GradientStop(s.offset, ColorRgba.FromHex(s.hex))).ToList()
    };

    public BrushDefinition Clone() => new()
    {
        Kind = Kind,
        SolidColor = SolidColor.Clone(),
        GradientAngleDegrees = GradientAngleDegrees,
        RadialCenter = RadialCenter.Clone(),
        RadialRadius = RadialRadius,
        Stops = Stops.Select(s => s.Clone()).ToList(),
        Texture = Texture.Clone()
    };
}
