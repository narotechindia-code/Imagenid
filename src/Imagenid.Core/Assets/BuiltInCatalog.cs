using Imagenid.Core.Model;

namespace Imagenid.Core.Assets;

public sealed record CanvasSizePreset(string Name, int Width, int Height, string Category);
public sealed record GradientPreset(string Name, BrushDefinition Brush);
public sealed record StickerDefinition(string Id, string Name, string Category, string SvgContent);
public sealed record TextStylePreset(string Name, Action<TextObject> Apply);

public static class BuiltInCatalog
{
    public static IReadOnlyList<CanvasSizePreset> CanvasSizes { get; } =
    [
        new("Square (1:1)", 1080, 1080, "Social"),
        new("Instagram Post (4:5)", 1080, 1350, "Social"),
        new("Instagram Story (9:16)", 1080, 1920, "Social"),
        new("YouTube Thumbnail (16:9)", 1280, 720, "YouTube"),
        new("YouTube Banner", 2560, 1440, "YouTube"),
        new("Profile Avatar", 1024, 1024, "Social"),
        new("Facebook Cover", 1640, 624, "Social"),
        new("X / Twitter Header", 1500, 500, "Social"),
        new("HD Canvas (1080p)", 1920, 1080, "Video"),
        new("4K Poster (UHD)", 3840, 2160, "Print"),
        new("A4 Portrait (150 DPI)", 1240, 1754, "Print"),
        new("A4 Landscape (150 DPI)", 1754, 1240, "Print"),
        new("Business Card", 1050, 600, "Print"),
        new("Logo Emblem", 1200, 1200, "Brand")
    ];

    public static IReadOnlyList<GradientPreset> Gradients { get; } =
    [
        new("Midnight Aurora", BrushDefinition.Linear(135, (0f, "#0F172A"), (0.5f, "#1E3A8A"), (1f, "#7C3AED"))),
        new("Sunset Glow", BrushDefinition.Linear(35, (0f, "#FF512F"), (0.55f, "#F09819"), (1f, "#FFD200"))),
        new("Neon Cyber", BrushDefinition.Linear(45, (0f, "#00F5D4"), (0.5f, "#00BBF9"), (1f, "#9B5DE5"))),
        new("Royal Gold", BrushDefinition.Linear(120, (0f, "#BF953F"), (0.35f, "#FCF6BA"), (0.7f, "#B38728"), (1f, "#AA771C"))),
        new("Berry Pop", BrushDefinition.Linear(135, (0f, "#EC4899"), (0.5f, "#8B5CF6"), (1f, "#3B82F6"))),
        new("Forest Sage", BrushDefinition.Radial(0.5f, 0.45f, 0.85f, (0f, "#5C7457"), (0.55f, "#2F4858"), (1f, "#17212B"))),
        new("Slate Studio", BrushDefinition.Linear(180, (0f, "#334155"), (1f, "#0F172A"))),
        new("Ocean Mist", BrushDefinition.Linear(145, (0f, "#0EA5E9"), (0.5f, "#2563EB"), (1f, "#1E1B4B"))),
        new("Crimson Pulse", BrushDefinition.Linear(45, (0f, "#7F1D1D"), (0.5f, "#DC2626"), (1f, "#FB7185"))),
        new("Soft Paper", BrushDefinition.Linear(180, (0f, "#F8FAFC"), (1f, "#E2E8F0"))),
        new("Emerald Spark", BrushDefinition.Linear(135, (0f, "#064E3B"), (0.5f, "#059669"), (1f, "#34D399"))),
        new("Chrome Silver", BrushDefinition.Linear(90, (0f, "#E2E8F0"), (0.4f, "#94A3B8"), (0.6f, "#F1F5F9"), (1f, "#475569")))
    ];

    public static IReadOnlyList<TextStylePreset> TextStyles { get; } =
    [
        new("Clean Bold", t =>
        {
            t.FontFamily = "Segoe UI"; t.Bold = true; t.Italic = false;
            t.Fill = BrushDefinition.Solid(ColorRgba.White);
            t.Stroke.Enabled = false; t.Shadow.Enabled = false; t.ThreeD.Enabled = false; t.Background.Enabled = false; t.Reflection.Enabled = false;
        }),
        new("Gold 3D", t =>
        {
            t.Bold = true;
            t.Fill = BrushDefinition.Linear(110, (0f, "#FFF3B0"), (0.45f, "#F59E0B"), (1f, "#B45309"));
            t.Stroke = new StrokeEffect { Enabled = true, Width = 3, Fill = BrushDefinition.SolidHex("#78350F") };
            t.ThreeD = new ThreeDSettings { Enabled = true, Depth = 14, Darken = 0.45f, LightingEnabled = true, ViewType = ThreeDViewType.Perspective };
            t.Shadow = new ShadowEffect { Enabled = true, Color = new ColorRgba(0, 0, 0, 190), BlurRadius = 18, OffsetY = 10 };
        }),
        new("Neon Cyan", t =>
        {
            t.Bold = true;
            t.Fill = BrushDefinition.SolidHex("#E0F2FE");
            t.Stroke = new StrokeEffect { Enabled = true, Width = 3, Fill = BrushDefinition.SolidHex("#06B6D4") };
            t.Shadow = new ShadowEffect { Enabled = true, OuterGlowEnabled = true, Color = new ColorRgba(6, 182, 212, 220), BlurRadius = 26, OffsetX = 0, OffsetY = 0 };
            t.ThreeD.Enabled = false;
        }),
        new("YouTube Impact", t =>
        {
            t.Bold = true; t.AllCaps = true; t.LetterSpacing = 2;
            t.Fill = BrushDefinition.Linear(90, (0f, "#FEF08A"), (1f, "#F97316"));
            t.Stroke = new StrokeEffect { Enabled = true, Width = 8, Fill = BrushDefinition.SolidHex("#09090B") };
            t.Shadow = new ShadowEffect { Enabled = true, Color = new ColorRgba(0, 0, 0, 230), BlurRadius = 12, OffsetX = 5, OffsetY = 6 };
            t.ThreeD = new ThreeDSettings { Enabled = true, Depth = 8, Darken = 0.55f, ViewType = ThreeDViewType.Oblique, ObliqueAngleDegrees = 225 };
        }),
        new("Label Badge", t =>
        {
            t.Bold = true;
            t.Fill = BrushDefinition.Solid(ColorRgba.White);
            t.Background = new TextBackgroundEffect
            {
                Enabled = true, Fill = BrushDefinition.SolidHex("#4F46E5"),
                PaddingLeft = 28, PaddingRight = 28, PaddingTop = 12, PaddingBottom = 12, BorderRadius = 14
            };
            t.Stroke.Enabled = false; t.ThreeD.Enabled = false;
            t.Shadow = new ShadowEffect { Enabled = true, Color = new ColorRgba(0, 0, 0, 120), BlurRadius = 14, OffsetY = 6 };
        }),
        new("Mirror Chrome", t =>
        {
            t.Bold = true;
            t.Fill = BrushDefinition.Linear(90, (0f, "#F8FAFC"), (0.45f, "#94A3B8"), (0.55f, "#FFFFFF"), (1f, "#475569"));
            t.Stroke = new StrokeEffect { Enabled = true, Width = 2, Fill = BrushDefinition.SolidHex("#1E293B") };
            t.Reflection = new ReflectionEffect { Enabled = true, OffsetY = 6, Opacity = 0.4f, FadeLength = 0.65f };
            t.ThreeD.Enabled = false;
        }),
        new("Embossed Slate", t =>
        {
            t.Bold = true;
            t.Fill = BrushDefinition.SolidHex("#CBD5E1");
            t.Emboss = new EmbossEffect { Enabled = true, LightAngleDegrees = 120, Intensity = 0.8f, Ambient = 0.35f, Bevel = 0.4f };
            t.Shadow = new ShadowEffect { Enabled = true, Color = new ColorRgba(0, 0, 0, 140), BlurRadius = 10, OffsetY = 4 };
        })
    ];

    // Original, independently authored geometric SVG stickers (zero third-party assets)
    public static IReadOnlyList<StickerDefinition> Stickers { get; } =
    [
        new("burst_12", "Promo Burst", "Badges",
            """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100"><polygon points="50,2 61,16 78,10 80,27 97,32 88,48 97,64 80,69 78,86 61,80 50,96 39,80 22,86 20,69 3,64 12,48 3,32 20,27 22,10 39,16" fill="#EF4444" stroke="#FFFFFF" stroke-width="3"/></svg>"""),
        new("verified_badge", "Verified Check", "Badges",
            """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100"><circle cx="50" cy="50" r="44" fill="#2563EB" stroke="#FFFFFF" stroke-width="4"/><path d="M30 52 L44 66 L72 36" fill="none" stroke="#FFFFFF" stroke-width="9" stroke-linecap="round" stroke-linejoin="round"/></svg>"""),
        new("crown_gold", "Crown", "Badges",
            """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100"><path d="M12 74 L16 30 L36 48 L50 20 L64 48 L84 30 L88 74 Z" fill="#F59E0B" stroke="#FEF3C7" stroke-width="3" stroke-linejoin="round"/><rect x="12" y="76" width="76" height="10" rx="5" fill="#D97706"/></svg>"""),
        new("ribbon_banner", "Ribbon Banner", "Frames",
            """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 160 60"><path d="M4 16 L30 16 L30 48 L4 48 L14 32 Z" fill="#B91C1C"/><path d="M156 16 L130 16 L130 48 L156 48 L146 32 Z" fill="#B91C1C"/><rect x="20" y="8" width="120" height="36" rx="4" fill="#EF4444" stroke="#FCA5A5" stroke-width="2"/></svg>"""),
        new("frame_corner", "Neon Frame", "Frames",
            """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100"><rect x="6" y="6" width="88" height="88" rx="10" fill="none" stroke="#38BDF8" stroke-width="6"/><rect x="16" y="16" width="68" height="68" rx="6" fill="none" stroke="#A78BFA" stroke-width="2.5"/></svg>"""),
        new("frame_brackets", "Corner Brackets", "Frames",
            """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100"><path d="M8 30 L8 8 L30 8 M70 8 L92 8 L92 30 M92 70 L92 92 L70 92 M30 92 L8 92 L8 70" fill="none" stroke="#F8FAFC" stroke-width="6" stroke-linecap="round"/></svg>"""),
        new("sparkle_trio", "Sparkles", "Accents",
            """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100"><path d="M50 8 Q54 44 90 48 Q54 52 50 88 Q46 52 10 48 Q46 44 50 8 Z" fill="#FDE047"/><path d="M80 12 Q82 22 92 24 Q82 26 80 36 Q78 26 68 24 Q78 22 80 12 Z" fill="#FFFFFF"/><path d="M22 68 Q23 76 31 78 Q23 80 22 88 Q21 80 13 78 Q21 76 22 68 Z" fill="#BAE6FD"/></svg>"""),
        new("arrow_curve", "Curved Arrow", "Arrows",
            """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 120 80"><path d="M12 62 Q42 12 96 34" fill="none" stroke="#F43F5E" stroke-width="8" stroke-linecap="round"/><path d="M82 18 L104 36 L78 48" fill="none" stroke="#F43F5E" stroke-width="8" stroke-linecap="round" stroke-linejoin="round"/></svg>"""),
        new("target_ring", "Target Rings", "Accents",
            """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100"><circle cx="50" cy="50" r="44" fill="none" stroke="#F97316" stroke-width="7"/><circle cx="50" cy="50" r="28" fill="none" stroke="#FFFFFF" stroke-width="7"/><circle cx="50" cy="50" r="12" fill="#F97316"/></svg>"""),
        new("play_button", "Play Badge", "Social",
            """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 120 84"><rect x="4" y="4" width="112" height="76" rx="18" fill="#DC2626"/><polygon points="48,24 84,42 48,60" fill="#FFFFFF"/></svg>"""),
        new("flame_icon", "Flame", "Accents",
            """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 100"><path d="M52 8 C74 30 86 48 80 68 C74 86 58 94 46 92 C28 89 16 74 20 56 C22 44 30 34 36 28 C34 40 40 46 46 42 C46 30 48 18 52 8 Z" fill="#F97316"/><path d="M50 42 C60 54 64 64 60 76 C56 84 44 86 38 80 C30 72 34 58 50 42 Z" fill="#FDE047"/></svg>"""),
        new("shield_emblem", "Shield Crest", "Badges",
            """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 100 110"><path d="M50 6 L90 22 L84 62 C78 82 64 96 50 104 C36 96 22 82 16 62 L10 22 Z" fill="#0F172A" stroke="#38BDF8" stroke-width="5"/><polygon points="50,30 57,46 74,48 61,60 65,77 50,68 35,77 39,60 26,48 43,46" fill="#38BDF8"/></svg>""")
    ];

    public static IReadOnlyList<string> EmojiPalette { get; } =
    [
        "🔥", "⭐", "✨", "🚀", "💎", "👑", "🎯", "🏆", "⚡", "💡",
        "❤️", "💜", "💙", "🧡", "🎉", "🎨", "📸", "🎬", "🎧", "🎵",
        "✔️", "✅", "❌", "⚠️", "➡️", "⬅️", "⬆️", "⬇️", "🌟", "💥",
        "😎", "🤩", "😍", "🥳", "🙌", "👏", "👍", "💯", "📌", "🔔"
    ];
}
