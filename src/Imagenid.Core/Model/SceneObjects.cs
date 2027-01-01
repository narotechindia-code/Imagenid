using System.Text.Json;
using System.Text.Json.Serialization;

namespace Imagenid.Core.Model;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SceneObjectType
{
    Text,
    Shape,
    Image,
    Sticker,
    Drawing,
    Group,
    Frame
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FrameKind
{
    Circle,
    RoundedArch,
    Hexagon,
    Star,
    Heart,
    Diamond,
    Polaroid,
    PhoneMockup,
    LaptopMockup,
    FilmStrip
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ShapeKind
{
    Rectangle,
    RoundedRectangle,
    Circle,
    Ellipse,
    Triangle,
    RightTriangle,
    Diamond,
    Pentagon,
    Hexagon,
    Octagon,
    Polygon,
    Star,
    Heart,
    Drop,
    Lightning,
    Arc,
    Line,
    Arrow,
    DoubleArrow,
    VerticalArrow,
    SpeechBubble1,
    SpeechBubble2,
    SpeechBubble3,
    Post,
    CurvedPost,
    BannerExit,
    CustomBezier
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TextAlignmentMode
{
    Left,
    Center,
    Right,
    Justify
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TextScriptMode
{
    Normal,
    Superscript,
    Subscript
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TextWarpKind
{
    None,
    Arc,
    Wave,
    Arch,
    Flag,
    Bulge
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DrawingPenMode
{
    Pen,
    Brush,
    Calligraphy,
    Marker,
    Spray,
    Dotted,
    Neon,
    Dashed,
    Eraser
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DrawingSymmetryMode
{
    None,
    Horizontal,
    Vertical,
    Quad,
    Radial6
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LayerBlendMode
{
    Normal,
    Multiply,
    Screen,
    Overlay,
    Darken,
    Lighten,
    ColorDodge,
    ColorBurn,
    SoftLight,
    HardLight,
    Difference
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(TextObject), "text")]
[JsonDerivedType(typeof(ShapeObject), "shape")]
[JsonDerivedType(typeof(ImageObject), "image")]
[JsonDerivedType(typeof(StickerObject), "sticker")]
[JsonDerivedType(typeof(DrawingObject), "drawing")]
[JsonDerivedType(typeof(GroupObject), "group")]
[JsonDerivedType(typeof(FrameObject), "frame")]
public abstract class SceneObject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = "Layer";
    public abstract SceneObjectType ObjectType { get; }

    // Geometry in document canvas coordinates (center-based transform pivot)
    public float X { get; set; }
    public float Y { get; set; }
    public float Width { get; set; } = 320f;
    public float Height { get; set; } = 120f;
    public float Rotation { get; set; } = 0f;
    public bool FlipHorizontal { get; set; }
    public bool FlipVertical { get; set; }
    public float Opacity { get; set; } = 1f;
    public bool IncludeShadowInOpacity { get; set; } = true;
    public bool Visible { get; set; } = true;
    public bool Locked { get; set; }
    public string? ColorTag { get; set; }
    public bool ClipToPrevious { get; set; }
    public LayerBlendMode BlendMode { get; set; } = LayerBlendMode.Normal;

    // Shared non-destructive effects
    public ShadowEffect Shadow { get; set; } = new();
    public InnerShadowEffect InnerShadow { get; set; } = new();
    public StrokeEffect Stroke { get; set; } = new();
    public EmbossEffect Emboss { get; set; } = new();
    public ThreeDSettings ThreeD { get; set; } = new();
    public BezierMaskEffect BezierMask { get; set; } = new();
    public PerspectiveQuad Perspective { get; set; } = new();

    public SceneObject CloneWithNewIds()
    {
        var json = JsonSerializer.Serialize<SceneObject>(this, DocumentJson.Options);
        var copy = JsonSerializer.Deserialize<SceneObject>(json, DocumentJson.Options)!;
        ReassignIds(copy);
        return copy;
    }

    private static void ReassignIds(SceneObject obj)
    {
        obj.Id = Guid.NewGuid().ToString("N")[..12];
        if (obj is GroupObject grp)
        {
            foreach (var child in grp.Children) ReassignIds(child);
        }
    }
}

public sealed class TextObject : SceneObject
{
    public override SceneObjectType ObjectType => SceneObjectType.Text;
    public string Text { get; set; } = "Imagenid Text";
    public string FontFamily { get; set; } = "Segoe UI";
    public string? CustomFontAssetId { get; set; }
    public float FontSize { get; set; } = 72f;
    public bool Bold { get; set; } = true;
    public bool Italic { get; set; }
    public bool Underline { get; set; }
    public bool Strikethrough { get; set; }
    public bool AllCaps { get; set; }
    public TextScriptMode ScriptMode { get; set; } = TextScriptMode.Normal;
    public bool AutoFitFontSize { get; set; }
    public TextWarpKind WarpKind { get; set; } = TextWarpKind.None;
    public TextAlignmentMode Alignment { get; set; } = TextAlignmentMode.Center;
    public float LetterSpacing { get; set; } = 0f;
    public float LineSpacingMultiplier { get; set; } = 1.15f;
    public float PaddingLeft { get; set; } = 8f;
    public float PaddingRight { get; set; } = 8f;
    public float PaddingTop { get; set; } = 4f;
    public float PaddingBottom { get; set; } = 4f;
    public float MaxWidth { get; set; } = 900f;
    public float CurveAngleDegrees { get; set; } = 0f; // -360..360
    public float BlurRadius { get; set; } = 0f;
    public BrushDefinition Fill { get; set; } = BrushDefinition.Solid(ColorRgba.White);
    public TextBackgroundEffect Background { get; set; } = new();
    public ReflectionEffect Reflection { get; set; } = new();
}

public sealed class ShapeObject : SceneObject
{
    public override SceneObjectType ObjectType => SceneObjectType.Shape;
    public ShapeKind Kind { get; set; } = ShapeKind.RoundedRectangle;
    public BrushDefinition Fill { get; set; } = BrushDefinition.Solid(new ColorRgba(59, 130, 246));
    public float CornerRadius { get; set; } = 24f;
    public bool UsePerCornerRadius { get; set; }
    public float CornerTL { get; set; } = 24f;
    public float CornerTR { get; set; } = 24f;
    public float CornerBR { get; set; } = 24f;
    public float CornerBL { get; set; } = 24f;
    public float RingThicknessNormalized { get; set; } = 0f; // 0 = solid, 0.05..0.95 = hollow ring cutout
    public string? CombinedSvgPathData { get; set; }
    public int PolygonSides { get; set; } = 6;
    public float StarInnerRatio { get; set; } = 0.45f;
    public float ArrowHeadSize { get; set; } = 0.35f;
    public float ArrowTailSize { get; set; } = 0.25f;
    public float ArrowShaftThickness { get; set; } = 0.38f;
    public float ArcStartDegrees { get; set; } = 0f;
    public float ArcSweepDegrees { get; set; } = 270f;
    public bool CircularCrop { get; set; }
    public List<Point2D> CustomBezierPoints { get; set; } = [];
    public List<BezierNode> BezierNodes { get; set; } = [];
    public bool CloseCustomPath { get; set; } = true;
}

public sealed class BezierNode
{
    public float X { get; set; }
    public float Y { get; set; }
    public float InX { get; set; }
    public float InY { get; set; }
    public float OutX { get; set; }
    public float OutY { get; set; }

    public BezierNode() { }
    public BezierNode(float x, float y, float inX = 0f, float inY = 0f, float outX = 0f, float outY = 0f)
    {
        X = x; Y = y; InX = inX; InY = inY; OutX = outX; OutY = outY;
    }
}

public sealed class FrameObject : SceneObject
{
    public override SceneObjectType ObjectType => SceneObjectType.Frame;
    public FrameKind Kind { get; set; } = FrameKind.Circle;
    public string? ImageAssetId { get; set; }
    public float ImageScale { get; set; } = 1f;
    public float ImageOffsetX { get; set; } = 0f;
    public float ImageOffsetY { get; set; } = 0f;
    public ColorRgba FrameBorderColor { get; set; } = new(255, 255, 255, 230);
    public float FrameBorderWidth { get; set; } = 4f;
    public float CornerRadius { get; set; } = 24f;
}

public sealed class ImageObject : SceneObject
{
    public override SceneObjectType ObjectType => SceneObjectType.Image;
    public string? AssetId { get; set; }
    public string? OriginalFileName { get; set; }
    public Rect2D CropNormalized { get; set; } = new(0, 0, 1, 1);
    public bool CircularCrop { get; set; }
    public float CornerRadius { get; set; } = 0f;
    public ImageAdjustments Adjustments { get; set; } = new();
    public ChromaKeySettings ChromaKey { get; set; } = new();
    public string? EraseMaskAssetId { get; set; }
}

public sealed class StickerObject : SceneObject
{
    public override SceneObjectType ObjectType => SceneObjectType.Sticker;
    public string StickerId { get; set; } = "badge_star";
    public string? SvgContent { get; set; }
    public string? EmojiText { get; set; }
    public string? AssetId { get; set; }
    public bool UseTint { get; set; }
    public BrushDefinition TintFill { get; set; } = BrushDefinition.Solid(new ColorRgba(245, 158, 11));
}

public sealed class DrawingStroke
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public DrawingPenMode Mode { get; set; } = DrawingPenMode.Pen;
    public ColorRgba Color { get; set; } = ColorRgba.White;
    public float Width { get; set; } = 8f;
    public float BlurRadius { get; set; } = 0f;
    public bool Filled { get; set; }
    public float DashLength { get; set; } = 16f;
    public float DashGap { get; set; } = 12f;
    public float Opacity { get; set; } = 1f;
    public List<Point2D> Points { get; set; } = [];
    public List<float> Pressures { get; set; } = [];
}

public sealed class DrawingObject : SceneObject
{
    public override SceneObjectType ObjectType => SceneObjectType.Drawing;
    public List<DrawingStroke> Strokes { get; set; } = [];
    public bool SmoothStrokes { get; set; } = true;
    public DrawingSymmetryMode SymmetryMode { get; set; } = DrawingSymmetryMode.None;
}

public sealed class GroupObject : SceneObject
{
    public override SceneObjectType ObjectType => SceneObjectType.Group;
    public List<SceneObject> Children { get; set; } = [];
}

public sealed class CanvasBackground
{
    public bool IsTransparent { get; set; }
    public BrushDefinition Fill { get; set; } = BrushDefinition.Radial(
        0.5f, 0.5f, 0.78f,
        (0f, "#2E3A59"),
        (0.55f, "#1E2438"),
        (1f, "#111522"));
    public string? ImageAssetId { get; set; }
    public Rect2D ImageCropNormalized { get; set; } = new(0, 0, 1, 1);
    public bool ImageCoverMode { get; set; } = true;
}

public sealed class ProjectMetadata
{
    public string Title { get; set; } = "Untitled Project";
    public string Author { get; set; } = "";
    public string Notes { get; set; } = "";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime ModifiedUtc { get; set; } = DateTime.UtcNow;
    public string FormatVersion { get; set; } = "1.0";
    public string AppVersion { get; set; } = "1.0.0";
}

public sealed class ProjectDocument
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public ProjectMetadata Metadata { get; set; } = new();
    public int Width { get; set; } = 1080;
    public int Height { get; set; } = 1080;
    public int Dpi { get; set; } = 96;
    public CanvasBackground Background { get; set; } = new();
    public CanvasEffects Effects { get; set; } = new();
    public List<SceneObject> Objects { get; set; } = [];

    // View / guide metadata (persisted optionally)
    public int GridSpacing { get; set; } = 40;
    public bool ShowGrid { get; set; }
    public bool SnapToGrid { get; set; }
    public bool ShowGuides { get; set; } = true;
    public List<float> VerticalGuides { get; set; } = [];
    public List<float> HorizontalGuides { get; set; } = [];

    // In-memory asset blobs (SHA-256 hex -> raw bytes) persisted in .imagenid ZIP /assets/
    [JsonIgnore]
    public Dictionary<string, (string Extension, byte[] Data)> Assets { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string AddAsset(byte[] data, string extension)
    {
        var ext = extension.StartsWith('.') ? extension.ToLowerInvariant() : "." + extension.ToLowerInvariant();
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).ToLowerInvariant()[..24];
        if (!Assets.ContainsKey(hash))
        {
            Assets[hash] = (ext, data);
        }
        return hash;
    }

    public SceneObject? FindObjectById(string id) => FindRecursive(Objects, id);

    private static SceneObject? FindRecursive(IEnumerable<SceneObject> list, string id)
    {
        foreach (var obj in list)
        {
            if (obj.Id == id) return obj;
            if (obj is GroupObject grp)
            {
                var found = FindRecursive(grp.Children, id);
                if (found != null) return found;
            }
        }
        return null;
    }

    public bool RemoveObjectById(string id) => RemoveRecursive(Objects, id);

    private static bool RemoveRecursive(List<SceneObject> list, string id)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Id == id)
            {
                list.RemoveAt(i);
                return true;
            }
            if (list[i] is GroupObject grp && RemoveRecursive(grp.Children, id))
                return true;
        }
        return false;
    }

    public static ProjectDocument CreateBlank(int width = 1080, int height = 1080, string title = "Untitled")
    {
        var doc = new ProjectDocument
        {
            Width = width,
            Height = height,
            Metadata = new ProjectMetadata { Title = title }
        };
        doc.Background.Fill = BrushDefinition.Solid(new ColorRgba(24, 28, 38, 255));
        return doc;
    }

    public static ProjectDocument CreateDefault(int width = 1080, int height = 1080, string title = "Untitled Project")
    {
        var doc = new ProjectDocument
        {
            Width = width,
            Height = height,
            Metadata = new ProjectMetadata { Title = title }
        };
        doc.Background.Fill = BrushDefinition.Radial(
            0.5f, 0.45f, 0.85f,
            (0f, "#3B4F7A"),
            (0.55f, "#1D243B"),
            (1f, "#0F1320"));

        var titleText = new TextObject
        {
            Name = "Headline",
            Text = "IMAGENID",
            FontFamily = "Segoe UI",
            FontSize = 104,
            Bold = true,
            LetterSpacing = 6,
            X = width * 0.5f,
            Y = height * 0.46f,
            Width = width * 0.72f,
            Height = 140,
            MaxWidth = width * 0.86f,
            Fill = BrushDefinition.Linear(25, (0f, "#FFFFFF"), (1f, "#C7D2FE")),
            Shadow = new ShadowEffect
            {
                Enabled = true,
                Color = new ColorRgba(0, 0, 0, 175),
                BlurRadius = 22,
                OffsetX = 0,
                OffsetY = 10
            },
            ThreeD = new ThreeDSettings
            {
                Enabled = true,
                Depth = 10,
                ViewType = ThreeDViewType.Perspective,
                Darken = 0.45f,
                LightingEnabled = true
            }
        };

        var subText = new TextObject
        {
            Name = "Subtitle",
            Text = "NaroTech Studio • Graphics & Typography",
            FontFamily = "Segoe UI",
            FontSize = 30,
            Bold = false,
            LetterSpacing = 1.5f,
            X = width * 0.5f,
            Y = height * 0.57f,
            Width = width * 0.65f,
            Height = 56,
            MaxWidth = width * 0.82f,
            Fill = BrushDefinition.Solid(new ColorRgba(203, 213, 225, 220))
        };

        doc.Objects.Add(subText);
        doc.Objects.Add(titleText);
        return doc;
    }

    public ProjectDocument CloneStructureOnly()
    {
        var json = JsonSerializer.Serialize(this, DocumentJson.CompactOptions);
        var copy = JsonSerializer.Deserialize<ProjectDocument>(json, DocumentJson.CompactOptions)!;
        copy.Assets = Assets;
        return copy;
    }
}

public static class DocumentJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public static readonly JsonSerializerOptions CompactOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };
}
