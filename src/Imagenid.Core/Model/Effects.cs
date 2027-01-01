using System.Text.Json.Serialization;

namespace Imagenid.Core.Model;

public sealed class ShadowEffect
{
    public bool Enabled { get; set; }
    public bool OuterGlowEnabled { get; set; }
    public ColorRgba Color { get; set; } = new(0, 0, 0, 170);
    public float BlurRadius { get; set; } = 12f;
    public float OffsetX { get; set; } = 4f;
    public float OffsetY { get; set; } = 6f;
    public float Spread { get; set; } = 0f;
}

public sealed class InnerShadowEffect
{
    public bool Enabled { get; set; }
    public ColorRgba Color { get; set; } = new(0, 0, 0, 180);
    public float BlurRadius { get; set; } = 8f;
    public float OffsetX { get; set; } = 2f;
    public float OffsetY { get; set; } = 2f;
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StrokeJoinKind
{
    Round,
    Miter,
    Bevel
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StrokeCapKind
{
    Round,
    Butt,
    Square
}

public sealed class StrokeEffect
{
    public bool Enabled { get; set; }
    public float Width { get; set; } = 4f;
    public BrushDefinition Fill { get; set; } = BrushDefinition.Solid(new ColorRgba(0, 0, 0, 255));
    public StrokeJoinKind Join { get; set; } = StrokeJoinKind.Round;
    public StrokeCapKind Cap { get; set; } = StrokeCapKind.Round;
    public bool Dashed { get; set; }
    public float DashLength { get; set; } = 12f;
    public float DashGap { get; set; } = 8f;
}

public sealed class EmbossEffect
{
    public bool Enabled { get; set; }
    public float LightAngleDegrees { get; set; } = 90f;
    public float Intensity { get; set; } = 0.7f;
    public float Ambient { get; set; } = 0.35f;
    public float SpecularHardness { get; set; } = 0.6f;
    public float Bevel { get; set; } = 0.35f;
    public bool IncludeStroke { get; set; } = true;
}

public sealed class TextBackgroundEffect
{
    public bool Enabled { get; set; }
    public BrushDefinition Fill { get; set; } = BrushDefinition.Solid(new ColorRgba(24, 24, 27, 210));
    public float PaddingLeft { get; set; } = 20f;
    public float PaddingRight { get; set; } = 20f;
    public float PaddingTop { get; set; } = 10f;
    public float PaddingBottom { get; set; } = 10f;
    public float BorderRadius { get; set; } = 12f;
}

public sealed class ReflectionEffect
{
    public bool Enabled { get; set; }
    public float OffsetY { get; set; } = 10f;
    public float Opacity { get; set; } = 0.45f;
    public float FadeLength { get; set; } = 0.7f;
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ThreeDViewType
{
    Perspective,
    Oblique
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ThreeDFillMode
{
    AutoDarken,
    SolidColor,
    Gradient
}

public sealed class ThreeDSettings
{
    public bool Enabled { get; set; }
    public ThreeDViewType ViewType { get; set; } = ThreeDViewType.Perspective;
    public float Depth { get; set; } = 18f;
    public float ObliqueAngleDegrees { get; set; } = 225f;
    public float Darken { get; set; } = 0.35f;
    public ThreeDFillMode DepthFillMode { get; set; } = ThreeDFillMode.AutoDarken;
    public BrushDefinition DepthFill { get; set; } = BrushDefinition.Solid(new ColorRgba(45, 55, 72, 255));
    public bool LightingEnabled { get; set; } = true;
    public float LightAngleDegrees { get; set; } = 135f;
    public float LightIntensity { get; set; } = 0.75f;
    public float LightShadow { get; set; } = 0.45f;
    public float SpecularHardness { get; set; } = 0.55f;
    public bool BevelEnabled { get; set; } = true;
    public float BevelSize { get; set; } = 2f;
    public bool IncludeStroke { get; set; } = true;
    public float RotationX { get; set; } = 0f;
    public float RotationY { get; set; } = 0f;
    public int Quality { get; set; } = 24;

    // Ground 3D Shadow
    public bool GroundShadowEnabled { get; set; }
    public ColorRgba GroundShadowColor { get; set; } = new(0, 0, 0, 140);
    public float GroundShadowBlur { get; set; } = 18f;
    public float GroundShadowExpand { get; set; } = 0f;
    public float GroundShadowOpacity { get; set; } = 0.55f;
    public float GroundShadowOffsetY { get; set; } = 16f;
}

public sealed class BezierMaskEffect
{
    public bool Enabled { get; set; }
    public bool Invert { get; set; }
    public List<Point2D> NormalizedPoints { get; set; } =
    [
        new(0.1f, 0.1f),
        new(0.9f, 0.1f),
        new(0.9f, 0.9f),
        new(0.1f, 0.9f)
    ];
    public float Feather { get; set; } = 0f;
}

public sealed class PerspectiveQuad
{
    public bool Enabled { get; set; }
    // Normalized [0..1] corner offsets relative to object bounding box
    public Point2D TopLeft { get; set; } = new(0f, 0f);
    public Point2D TopRight { get; set; } = new(1f, 0f);
    public Point2D BottomRight { get; set; } = new(1f, 1f);
    public Point2D BottomLeft { get; set; } = new(0f, 1f);
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ImageFilterPreset
{
    None,
    Vivid,
    Noir,
    Vintage,
    Warm,
    Cool,
    Dramatic,
    Fade,
    Sepia,
    Invert,
    Cyberpunk,
    GoldenHour,
    Matte,
    Polaroid,
    DuotoneNeon,
    Sketch
}

public sealed class ImageAdjustments
{
    public float Brightness { get; set; } = 0f;   // -100..100
    public float Contrast { get; set; } = 0f;     // -100..100
    public float Saturation { get; set; } = 0f;   // -100..100
    public float Hue { get; set; } = 0f;          // -180..180
    public float Temperature { get; set; } = 0f;  // -100..100
    public float Exposure { get; set; } = 0f;     // -100..100
    public float Highlights { get; set; } = 0f;   // -100..100
    public float Shadows { get; set; } = 0f;      // -100..100
    public float Clarity { get; set; } = 0f;      // 0..100
    public float Grain { get; set; } = 0f;        // 0..100
    public float Pixelate { get; set; } = 0f;     // 0..100
    public float ChromaticAberration { get; set; } = 0f; // 0..100
    public bool DuotoneEnabled { get; set; }
    public ColorRgba DuotoneDark { get; set; } = new(18, 22, 64, 255);
    public ColorRgba DuotoneLight { get; set; } = new(244, 114, 182, 255);
    public bool HalftoneEnabled { get; set; }
    public float Vignette { get; set; } = 0f;     // 0..100
    public float Blur { get; set; } = 0f;         // 0..50
    public float Sharpen { get; set; } = 0f;      // 0..100
    public bool ColorOverlayEnabled { get; set; }
    public BrushDefinition ColorOverlay { get; set; } = BrushDefinition.Solid(new ColorRgba(79, 70, 229, 90));
    public ImageFilterPreset Preset { get; set; } = ImageFilterPreset.None;
}

public sealed class ChromaKeySettings
{
    public bool Enabled { get; set; }
    public ColorRgba TargetColor { get; set; } = ColorRgba.White;
    public float Tolerance { get; set; } = 28f;  // 0..100
    public float SmoothEdge { get; set; } = 12f; // 0..100
    public bool SpillSuppression { get; set; } = true;
}

public sealed class CanvasEffects
{
    public float RotationDegrees { get; set; } = 0f;
    public bool VignetteEnabled { get; set; }
    public ColorRgba VignetteColor { get; set; } = new(0, 0, 0, 180);
    public float VignetteIntensity { get; set; } = 0.45f;
    public bool NoiseEnabled { get; set; }
    public float NoiseOpacity { get; set; } = 0.12f;
    public bool StripesEnabled { get; set; }
    public float StripesOpacity { get; set; } = 0.14f;
    public int StripesCount { get; set; } = 24;
    public float StripesAngleDegrees { get; set; } = 45f;
    public float Brightness { get; set; } = 0f;
    public float Contrast { get; set; } = 0f;
    public float Saturation { get; set; } = 0f;
    public float Hue { get; set; } = 0f;
    public float Temperature { get; set; } = 0f;
    public float Exposure { get; set; } = 0f;
    public ImageFilterPreset Preset { get; set; } = ImageFilterPreset.None;
}
