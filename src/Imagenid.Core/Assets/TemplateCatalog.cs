using Imagenid.Core.Model;

namespace Imagenid.Core.Assets;

public sealed record DesignTemplate(string Id, string Name, string Category, int Width, int Height, Func<ProjectDocument> Build);

public static class TemplateCatalog
{
    public static IReadOnlyList<DesignTemplate> Templates { get; } =
    [
        new("poster_launch", "3D Product Launch", "Posters", 1080, 1350, () =>
        {
            var doc = ProjectDocument.CreateBlank(1080, 1350, "Product Launch");
            doc.Background.Fill = BrushDefinition.Linear(135, (0f, "#0F172A"), (0.5f, "#312E81"), (1f, "#DB2777"));
            doc.Objects.Add(new ShapeObject { Name = "Glow Ring", Kind = ShapeKind.Circle, RingThicknessNormalized = 0.16f, X = 540, Y = 540, Width = 640, Height = 640, Fill = BrushDefinition.Linear(45, (0f, "#38BDF8"), (1f, "#F472B6")), Opacity = 0.45f });
            doc.Objects.Add(new TextObject { Name = "Headline", Text = "NEXT GEN\nDESIGN", FontSize = 112, Bold = true, X = 540, Y = 460, Width = 920, Height = 260, Fill = BrushDefinition.Linear(90, (0f, "#FFFFFF"), (1f, "#FDE68A")), ThreeD = new ThreeDSettings { Enabled = true, Depth = 22, Darken = 0.5f, LightingEnabled = true } });
            doc.Objects.Add(new TextObject { Name = "Subtitle", Text = "BUILT FOR WINDOWS 11 • 2027", FontSize = 28, Bold = true, LetterSpacing = 6, X = 540, Y = 740, Width = 860, Height = 60, Fill = BrushDefinition.SolidHex("#E2E8F0") });
            doc.Objects.Add(new FrameObject { Name = "Hero Photo Frame", Kind = FrameKind.RoundedArch, X = 540, Y = 1040, Width = 380, Height = 380, FrameBorderWidth = 6 });
            return doc;
        }),
        new("yt_bold", "YouTube Impact", "YouTube", 1280, 720, () =>
        {
            var doc = ProjectDocument.CreateBlank(1280, 720, "YouTube Thumbnail");
            doc.Background.Fill = BrushDefinition.Linear(120, (0f, "#090D1A"), (0.6f, "#1D4ED8"), (1f, "#06B6D4"));
            doc.Objects.Add(new ShapeObject { Name = "Slash Banner", Kind = ShapeKind.Rectangle, X = 390, Y = 360, Width = 780, Height = 760, Rotation = -8, Fill = BrushDefinition.SolidHex("#0B1120"), Opacity = 0.72f });
            doc.Objects.Add(new TextObject { Name = "Big Hook", Text = "10× FASTER\nWORKFLOW", FontSize = 104, Bold = true, AllCaps = true, Alignment = TextAlignmentMode.Left, X = 420, Y = 290, Width = 720, Height = 250, Fill = BrushDefinition.Linear(90, (0f, "#FEF08A"), (1f, "#F97316")), Stroke = new StrokeEffect { Enabled = true, Width = 7, Fill = BrushDefinition.SolidHex("#09090B") }, ThreeD = new ThreeDSettings { Enabled = true, Depth = 12, ViewType = ThreeDViewType.Oblique } });
            doc.Objects.Add(new TextObject { Name = "Badge", Text = "NEW UPDATE", FontSize = 30, Bold = true, X = 230, Y = 540, Width = 320, Height = 70, Fill = BrushDefinition.Solid(ColorRgba.White), Background = new TextBackgroundEffect { Enabled = true, Fill = BrushDefinition.SolidHex("#EF4444"), PaddingLeft = 26, PaddingRight = 26, PaddingTop = 12, PaddingBottom = 12, BorderRadius = 12 } });
            doc.Objects.Add(new FrameObject { Name = "Creator Cutout", Kind = FrameKind.Circle, X = 1010, Y = 360, Width = 420, Height = 420, FrameBorderColor = ColorRgba.FromHex("#38BDF8"), FrameBorderWidth = 8 });
            return doc;
        }),
        new("ig_editorial", "Minimal Editorial Post", "Social", 1080, 1080, () =>
        {
            var doc = ProjectDocument.CreateBlank(1080, 1080, "Editorial Post");
            doc.Background.Fill = BrushDefinition.SolidHex("#F8FAFC");
            doc.Objects.Add(new FrameObject { Name = "Photo Frame", Kind = FrameKind.Polaroid, X = 540, Y = 460, Width = 660, Height = 700, FrameBorderColor = ColorRgba.FromHex("#FFFFFF"), FrameBorderWidth = 10, Shadow = new ShadowEffect { Enabled = true, BlurRadius = 28, OffsetY = 14, Color = new ColorRgba(15, 23, 42, 75) } });
            doc.Objects.Add(new TextObject { Name = "Caption", Text = "Quiet Studio Moments", FontSize = 48, Italic = true, X = 540, Y = 920, Width = 780, Height = 80, Fill = BrushDefinition.SolidHex("#0F172A") });
            return doc;
        }),
        new("story_sale", "Story Promo Flash", "Social", 1080, 1920, () =>
        {
            var doc = ProjectDocument.CreateBlank(1080, 1920, "Flash Story");
            doc.Background.Fill = BrushDefinition.Linear(160, (0f, "#7C3AED"), (0.5f, "#EC4899"), (1f, "#F97316"));
            doc.Objects.Add(new TextObject { Name = "Top Tag", Text = "WEEKEND DROP", FontSize = 36, Bold = true, LetterSpacing = 8, X = 540, Y = 340, Width = 800, Height = 64, Fill = BrushDefinition.Solid(ColorRgba.White) });
            doc.Objects.Add(new TextObject { Name = "Percent", Text = "50%\nOFF", FontSize = 180, Bold = true, X = 540, Y = 720, Width = 820, Height = 400, Fill = BrushDefinition.SolidHex("#FEF08A"), Stroke = new StrokeEffect { Enabled = true, Width = 6, Fill = BrushDefinition.SolidHex("#3B0764") }, ThreeD = new ThreeDSettings { Enabled = true, Depth = 18, Darken = 0.55f } });
            doc.Objects.Add(new FrameObject { Name = "Product Circle", Kind = FrameKind.Circle, X = 540, Y = 1280, Width = 460, Height = 460, FrameBorderWidth = 8 });
            doc.Objects.Add(new TextObject { Name = "CTA", Text = "SWIPE UP TO SHOP", FontSize = 34, Bold = true, X = 540, Y = 1660, Width = 540, Height = 80, Fill = BrushDefinition.SolidHex("#1E1B4B"), Background = new TextBackgroundEffect { Enabled = true, Fill = BrushDefinition.Solid(ColorRgba.White), PaddingLeft = 36, PaddingRight = 36, PaddingTop = 16, PaddingBottom = 16, BorderRadius = 40 } });
            return doc;
        }),
        new("quote_dark", "Bold Quote Card", "Quotes", 1080, 1080, () =>
        {
            var doc = ProjectDocument.CreateBlank(1080, 1080, "Quote Card");
            doc.Background.Fill = BrushDefinition.Radial(0.5f, 0.3f, 0.9f, (0f, "#1E293B"), (1f, "#020617"));
            doc.Objects.Add(new TextObject { Name = "Mark", Text = "“", FontSize = 220, Bold = true, X = 210, Y = 250, Width = 180, Height = 180, Fill = BrushDefinition.SolidHex("#38BDF8"), Opacity = 0.45f });
            doc.Objects.Add(new TextObject { Name = "Quote", Text = "Simplicity is about subtracting the obvious and adding the meaningful.", FontSize = 54, Bold = true, Alignment = TextAlignmentMode.Left, X = 540, Y = 540, Width = 800, Height = 360, Fill = BrushDefinition.Solid(ColorRgba.White) });
            doc.Objects.Add(new ShapeObject { Name = "Accent Line", Kind = ShapeKind.Rectangle, X = 260, Y = 810, Width = 240, Height = 6, Fill = BrushDefinition.Linear(0, (0f, "#38BDF8"), (1f, "#A855F7")) });
            doc.Objects.Add(new TextObject { Name = "Author", Text = "— STUDIO NOTES", FontSize = 26, LetterSpacing = 5, Alignment = TextAlignmentMode.Left, X = 540, Y = 860, Width = 800, Height = 50, Fill = BrushDefinition.SolidHex("#94A3B8") });
            return doc;
        }),
        new("brand_card", "Business Identity", "Brand", 1050, 600, () =>
        {
            var doc = ProjectDocument.CreateBlank(1050, 600, "Business Card");
            doc.Background.Fill = BrushDefinition.Linear(135, (0f, "#0F172A"), (1f, "#1E293B"));
            doc.Objects.Add(new ShapeObject { Name = "Corner Accent", Kind = ShapeKind.Hexagon, X = 180, Y = 300, Width = 210, Height = 210, Fill = BrushDefinition.Linear(45, (0f, "#06B6D4"), (1f, "#8B5CF6")) });
            doc.Objects.Add(new TextObject { Name = "Monogram", Text = "ID", FontSize = 86, Bold = true, X = 180, Y = 300, Width = 160, Height = 120, Fill = BrushDefinition.Solid(ColorRgba.White) });
            doc.Objects.Add(new TextObject { Name = "Name", Text = "YOUR BRAND", FontSize = 54, Bold = true, Alignment = TextAlignmentMode.Left, X = 640, Y = 250, Width = 540, Height = 80, Fill = BrushDefinition.Solid(ColorRgba.White) });
            doc.Objects.Add(new TextObject { Name = "Role", Text = "CREATIVE DIRECTOR • STUDIO", FontSize = 22, LetterSpacing = 4, Alignment = TextAlignmentMode.Left, X = 640, Y = 325, Width = 540, Height = 50, Fill = BrushDefinition.SolidHex("#38BDF8") });
            doc.Objects.Add(new TextObject { Name = "Contact", Text = "hello@domain.com  •  domain.com", FontSize = 20, Alignment = TextAlignmentMode.Left, X = 640, Y = 410, Width = 540, Height = 40, Fill = BrushDefinition.SolidHex("#CBD5E1") });
            return doc;
        }),
        new("poster_music", "Concert / Event Flyer", "Posters", 1080, 1350, () =>
        {
            var doc = ProjectDocument.CreateBlank(1080, 1350, "Event Flyer");
            doc.Background.Fill = BrushDefinition.Linear(180, (0f, "#020617"), (0.55f, "#1E1B4B"), (1f, "#4C1D95"));
            doc.Objects.Add(new FrameObject { Name = "Artist Frame", Kind = FrameKind.Hexagon, X = 540, Y = 520, Width = 560, Height = 560, FrameBorderColor = ColorRgba.FromHex("#F472B6"), FrameBorderWidth = 8 });
            doc.Objects.Add(new TextObject { Name = "Title", Text = "MIDNIGHT LIVE", FontSize = 98, Bold = true, X = 540, Y = 960, Width = 920, Height = 120, Fill = BrushDefinition.Linear(0, (0f, "#38BDF8"), (1f, "#F472B6")), Shadow = new ShadowEffect { Enabled = true, OuterGlowEnabled = true, Color = new ColorRgba(236, 72, 153, 180), BlurRadius = 28 } });
            doc.Objects.Add(new TextObject { Name = "Details", Text = "FRI 8 PM  •  DOWNTOWN ARENA  •  TICKETS OPEN", FontSize = 26, Bold = true, LetterSpacing = 3, X = 540, Y = 1100, Width = 900, Height = 60, Fill = BrushDefinition.SolidHex("#E2E8F0") });
            return doc;
        }),
        new("yt_clean", "Tech Review Thumb", "YouTube", 1280, 720, () =>
        {
            var doc = ProjectDocument.CreateBlank(1280, 720, "Tech Review");
            doc.Background.Fill = BrushDefinition.Linear(135, (0f, "#F8FAFC"), (1f, "#E2E8F0"));
            doc.Objects.Add(new FrameObject { Name = "Device Shot", Kind = FrameKind.LaptopMockup, X = 860, Y = 370, Width = 620, Height = 420, FrameBorderColor = ColorRgba.FromHex("#0F172A"), FrameBorderWidth = 6 });
            doc.Objects.Add(new TextObject { Name = "Title", Text = "HONEST\nREVIEW", FontSize = 96, Bold = true, Alignment = TextAlignmentMode.Left, X = 320, Y = 330, Width = 500, Height = 240, Fill = BrushDefinition.SolidHex("#0F172A") });
            doc.Objects.Add(new TextObject { Name = "Tag", Text = "WORTH IT?", FontSize = 32, Bold = true, X = 230, Y = 530, Width = 280, Height = 68, Fill = BrushDefinition.Solid(ColorRgba.White), Background = new TextBackgroundEffect { Enabled = true, Fill = BrushDefinition.SolidHex("#2563EB"), PaddingLeft = 24, PaddingRight = 24, PaddingTop = 10, PaddingBottom = 10, BorderRadius = 10 } });
            return doc;
        })
    ];
}
