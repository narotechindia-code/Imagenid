using Imagenid.App.Controls;
using Imagenid.App.Dialogs;
using Imagenid.Core.Assets;
using Imagenid.Core.Model;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using SkiaSharp;

namespace Imagenid.App;

public sealed partial class MainWindow
{
    private StackPanel _activeSection = null!;

    private void RebuildInspector()
    {
        InspectorPanel.Children.Clear();
        _activeSection = InspectorPanel;

        if (CanvasControl.ActiveTool == EditorTool.Draw)
        {
            InspectorHeader.Text = "Drawing Brush";
            BeginSection("Pen & Brush", expanded: true);
            BuildDrawingInspector();
            return;
        }

        if (CanvasControl.SelectedIds.Count > 1)
        {
            InspectorHeader.Text = $"{CanvasControl.SelectedIds.Count} Layers Selected";
            BuildMultiSelectInspector();
            return;
        }

        var obj = GetPrimarySelected();
        if (obj == null)
        {
            InspectorHeader.Text = "Canvas & Background";
            BuildCanvasInspector();
            return;
        }

        InspectorHeader.Text = obj.ObjectType switch
        {
            SceneObjectType.Text => "Text Properties",
            SceneObjectType.Shape => "Shape Properties",
            SceneObjectType.Image => "Image Properties",
            SceneObjectType.Sticker => "Sticker Properties",
            SceneObjectType.Drawing => "Drawing Properties",
            SceneObjectType.Group => "Group Properties",
            _ => "Layer Properties"
        };

        // Native top identity card
        AddTextInput("Layer name", obj.Name, v => { obj.Name = v; RebuildLayersList(); CommitChange("Rename layer", "rename"); });

        switch (obj)
        {
            case TextObject txt:
                BuildTextInspector(txt);
                break;
            case ShapeObject shape:
                BuildShapeInspector(shape);
                break;
            case ImageObject img:
                BuildImageInspector(img);
                break;
            case StickerObject sticker:
                BuildStickerInspector(sticker);
                break;
            case DrawingObject draw:
                BeginSection("Drawing layer", expanded: true);
                AddToggle("Smooth strokes", draw.SmoothStrokes, v => { draw.SmoothStrokes = v; CommitChange("Toggle smooth"); CanvasControl.InvalidateCanvas(); });
                var paintMore = new Button { Content = "Continue painting", HorizontalAlignment = HorizontalAlignment.Stretch };
                paintMore.Click += (_, _) => ToolDraw_Click(paintMore, new RoutedEventArgs());
                AddControl(paintMore);
                break;
        }

        AddTransformSection(obj);

        if (obj is TextObject or ShapeObject or ImageObject or StickerObject)
        {
            BuildCommonEffectsInspector(obj);
        }
    }

    private void BeginSection(string title, bool expanded = false)
    {
        var body = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Stretch };
        var exp = new Expander
        {
            Header = new TextBlock { Text = title, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] },
            IsExpanded = expanded,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12, 10, 12, 12),
            Content = body
        };
        InspectorPanel.Children.Add(exp);
        _activeSection = body;
    }

    private void AddControl(UIElement element) => _activeSection.Children.Add(element);

    private void BuildCanvasInspector()
    {
        BeginSection("Background", expanded: true);
        AddToggle("Transparent canvas", _doc.Background.IsTransparent, v =>
        {
            _doc.Background.IsTransparent = v;
            CommitChange("Toggle transparent background");
            CanvasControl.InvalidateCanvas();
        });

        AddBrushRow("Fill", _doc.Background.Fill, b =>
        {
            _doc.Background.IsTransparent = false;
            _doc.Background.ImageAssetId = null;
            _doc.Background.Fill = b;
            CommitChange("Change background");
            CanvasControl.InvalidateCanvas();
        });

        var resizeBtn = new Button
        {
            Content = $"Resize canvas ({_doc.Width} × {_doc.Height})",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        resizeBtn.Click += ResizeCanvas_Click;
        AddControl(resizeBtn);

        BeginSection("Color adjustments", expanded: true);
        var fx = _doc.Effects;
        AddEnumCombo("Filter preset", fx.Preset, v => { fx.Preset = v; CommitChange("Canvas filter"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Rotation", -180, 180, fx.RotationDegrees, "°", v => { fx.RotationDegrees = v; CommitChange("Rotate canvas", "c_rot"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Brightness", -100, 100, fx.Brightness, "", v => { fx.Brightness = v; CommitChange("Canvas brightness", "c_bri"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Contrast", -100, 100, fx.Contrast, "", v => { fx.Contrast = v; CommitChange("Canvas contrast", "c_con"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Saturation", -100, 100, fx.Saturation, "", v => { fx.Saturation = v; CommitChange("Canvas saturation", "c_sat"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Hue", -180, 180, fx.Hue, "°", v => { fx.Hue = v; CommitChange("Canvas hue", "c_hue"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Temperature", -100, 100, fx.Temperature, "", v => { fx.Temperature = v; CommitChange("Canvas temp", "c_tmp"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Exposure", -100, 100, fx.Exposure, "", v => { fx.Exposure = v; CommitChange("Canvas exposure", "c_exp"); CanvasControl.InvalidateCanvas(); });

        BeginSection("Overlays", expanded: false);
        AddToggle("Vignette", fx.VignetteEnabled, v => { fx.VignetteEnabled = v; CommitChange("Toggle vignette"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Vignette strength", 0, 1, fx.VignetteIntensity, "", v => { fx.VignetteIntensity = v; CommitChange("Vignette", "c_vig"); CanvasControl.InvalidateCanvas(); }, 0.02);
        AddToggle("Noise grain", fx.NoiseEnabled, v => { fx.NoiseEnabled = v; CommitChange("Toggle noise"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Noise opacity", 0, 0.5f, fx.NoiseOpacity, "", v => { fx.NoiseOpacity = v; CommitChange("Noise", "c_noise"); CanvasControl.InvalidateCanvas(); }, 0.01);
        AddToggle("Diagonal stripes", fx.StripesEnabled, v => { fx.StripesEnabled = v; CommitChange("Toggle stripes"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Stripes opacity", 0, 0.6f, fx.StripesOpacity, "", v => { fx.StripesOpacity = v; CommitChange("Stripes", "c_str"); CanvasControl.InvalidateCanvas(); }, 0.02);
        AddSlider("Stripes count", 6, 80, fx.StripesCount, "", v => { fx.StripesCount = (int)v; CommitChange("Stripes count", "c_strc"); CanvasControl.InvalidateCanvas(); }, 1);
    }

    private void BuildDrawingInspector()
    {
        AddEnumCombo("Tool mode", CanvasControl.BrushMode, v => CanvasControl.BrushMode = v);
        AddColorButton("Color", CanvasControl.BrushColor, c => CanvasControl.BrushColor = c);
        AddSlider("Size", 1, 96, CanvasControl.BrushWidth, " px", v => CanvasControl.BrushWidth = v, 1);
        AddSlider("Softness", 0, 40, CanvasControl.BrushBlur, " px", v => CanvasControl.BrushBlur = v, 0.5);
        AddSlider("Opacity", 0.05f, 1f, CanvasControl.BrushOpacity, "", v => CanvasControl.BrushOpacity = v, 0.05);
        AddToggle("Fill closed shape", CanvasControl.BrushFilled, v => CanvasControl.BrushFilled = v);

        var clearBtn = new Button { Content = "Start new drawing layer", HorizontalAlignment = HorizontalAlignment.Stretch };
        clearBtn.Click += (_, _) => CanvasControl.ResetActiveDrawingObject();
        AddControl(clearBtn);
    }

    private void BuildMultiSelectInspector()
    {
        BeginSection("Align to canvas", expanded: true);
        var g = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        g.Children.Add(MiniBtn("L", AlignLeft_Click));
        g.Children.Add(MiniBtn("CH", AlignCenterH_Click));
        g.Children.Add(MiniBtn("R", AlignRight_Click));
        g.Children.Add(MiniBtn("T", AlignTop_Click));
        g.Children.Add(MiniBtn("CV", AlignCenterV_Click));
        g.Children.Add(MiniBtn("B", AlignBottom_Click));
        AddControl(g);

        BeginSection("Distribute & group", expanded: true);
        var dRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        dRow.Children.Add(MiniBtn("Distribute H", DistributeH_Click));
        dRow.Children.Add(MiniBtn("Distribute V", DistributeV_Click));
        dRow.Children.Add(MiniBtn("Group", Group_Click));
        AddControl(dRow);
    }

    private void BuildTextInspector(TextObject txt)
    {
        BeginSection("Text", expanded: true);

        var textBox = new TextBox
        {
            Text = txt.Text,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 88
        };
        textBox.TextChanged += (_, _) =>
        {
            txt.Text = textBox.Text;
            CanvasControl.InvalidateCanvas();
        };
        textBox.LostFocus += (_, _) => CommitChange("Edit text", "txt_edit");
        AddControl(textBox);

        var styleCombo = new ComboBox { Header = "Style preset", HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "Choose a style..." };
        foreach (var s in BuiltInCatalog.TextStyles) styleCombo.Items.Add(s.Name);
        styleCombo.SelectionChanged += (_, _) =>
        {
            if (styleCombo.SelectedIndex >= 0)
            {
                BuiltInCatalog.TextStyles[styleCombo.SelectedIndex].Apply(txt);
                CommitChange("Apply text style");
                RebuildInspector();
                CanvasControl.InvalidateCanvas();
            }
        };
        AddControl(styleCombo);

        var fontCombo = new ComboBox { Header = "Font", HorizontalAlignment = HorizontalAlignment.Stretch };
        var families = SKFontManager.Default.GetFontFamilies().OrderBy(f => f).ToList();
        foreach (var f in families) fontCombo.Items.Add(f);
        fontCombo.SelectedItem = families.FirstOrDefault(f => string.Equals(f, txt.FontFamily, StringComparison.OrdinalIgnoreCase)) ?? "Segoe UI";
        fontCombo.SelectionChanged += (_, _) =>
        {
            if (fontCombo.SelectedItem is string fam)
            {
                txt.CustomFontAssetId = null;
                txt.FontFamily = fam;
                CommitChange("Change font");
                CanvasControl.InvalidateCanvas();
            }
        };
        AddControl(fontCombo);

        var importFontBtn = new Button { Content = "Import font (.ttf / .otf)", HorizontalAlignment = HorizontalAlignment.Stretch };
        importFontBtn.Click += ImportFont_Click;
        AddControl(importFontBtn);

        AddSlider("Size", 8, 360, txt.FontSize, " pt", v => { txt.FontSize = v; CommitChange("Font size", "fsize"); CanvasControl.InvalidateCanvas(); }, 1);

        var fmtRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var bBtn = new ToggleButton { Content = "B", FontWeight = Microsoft.UI.Text.FontWeights.Bold, IsChecked = txt.Bold, Width = 38 };
        bBtn.Click += (_, _) => { txt.Bold = bBtn.IsChecked == true; CommitChange("Toggle bold"); CanvasControl.InvalidateCanvas(); };
        var iBtn = new ToggleButton { Content = "I", FontStyle = Windows.UI.Text.FontStyle.Italic, IsChecked = txt.Italic, Width = 38 };
        iBtn.Click += (_, _) => { txt.Italic = iBtn.IsChecked == true; CommitChange("Toggle italic"); CanvasControl.InvalidateCanvas(); };
        var uBtn = new ToggleButton { Content = "U", IsChecked = txt.Underline, Width = 38 };
        uBtn.Click += (_, _) => { txt.Underline = uBtn.IsChecked == true; CommitChange("Toggle underline"); CanvasControl.InvalidateCanvas(); };
        var cBtn = new ToggleButton { Content = "AA", IsChecked = txt.AllCaps, Width = 44 };
        cBtn.Click += (_, _) => { txt.AllCaps = cBtn.IsChecked == true; CommitChange("Toggle caps"); CanvasControl.InvalidateCanvas(); };
        fmtRow.Children.Add(bBtn);
        fmtRow.Children.Add(iBtn);
        fmtRow.Children.Add(uBtn);
        fmtRow.Children.Add(cBtn);
        AddControl(fmtRow);

        AddBrushRow("Fill", txt.Fill, b => { txt.Fill = b; CommitChange("Text fill"); CanvasControl.InvalidateCanvas(); });
        AddEnumCombo("Alignment", txt.Alignment, v => { txt.Alignment = v; CommitChange("Text align"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Letter spacing", -8, 48, txt.LetterSpacing, " px", v => { txt.LetterSpacing = v; CommitChange("Letter spacing", "ls"); CanvasControl.InvalidateCanvas(); }, 0.5);
        AddSlider("Line spacing", 0.6f, 2.5f, txt.LineSpacingMultiplier, "×", v => { txt.LineSpacingMultiplier = v; CommitChange("Line spacing", "lh"); CanvasControl.InvalidateCanvas(); }, 0.05);
        AddSlider("Curve", -350, 350, txt.CurveAngleDegrees, "°", v => { txt.CurveAngleDegrees = v; CommitChange("Curve text", "curve"); CanvasControl.InvalidateCanvas(); }, 1);
        AddSlider("Blur", 0, 24, txt.BlurRadius, " px", v => { txt.BlurRadius = v; CommitChange("Text blur", "tblur"); CanvasControl.InvalidateCanvas(); }, 0.5);

        BeginSection("Background box", expanded: txt.Background.Enabled);
        AddToggle("Enable background", txt.Background.Enabled, v => { txt.Background.Enabled = v; CommitChange("Text bg"); CanvasControl.InvalidateCanvas(); });
        AddBrushRow("Box fill", txt.Background.Fill, b => { txt.Background.Fill = b; CommitChange("Text bg fill"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Corner radius", 0, 80, txt.Background.BorderRadius, " px", v => { txt.Background.BorderRadius = v; CommitChange("Bg radius", "bgrad"); CanvasControl.InvalidateCanvas(); }, 1);
        AddSlider("Padding H", 0, 120, txt.Background.PaddingLeft, " px", v => { txt.Background.PaddingLeft = v; txt.Background.PaddingRight = v; CommitChange("Bg pad H", "bgph"); CanvasControl.InvalidateCanvas(); }, 1);
        AddSlider("Padding V", 0, 80, txt.Background.PaddingTop, " px", v => { txt.Background.PaddingTop = v; txt.Background.PaddingBottom = v; CommitChange("Bg pad V", "bgpv"); CanvasControl.InvalidateCanvas(); }, 1);

        BeginSection("Reflection", expanded: txt.Reflection.Enabled);
        AddToggle("Enable reflection", txt.Reflection.Enabled, v => { txt.Reflection.Enabled = v; CommitChange("Reflection"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Opacity", 0.05f, 1f, txt.Reflection.Opacity, "", v => { txt.Reflection.Opacity = v; CommitChange("Refl opacity", "ro"); CanvasControl.InvalidateCanvas(); }, 0.05);
        AddSlider("Gap", 0, 80, txt.Reflection.OffsetY, " px", v => { txt.Reflection.OffsetY = v; CommitChange("Refl offset", "ry"); CanvasControl.InvalidateCanvas(); }, 1);
    }

    private void BuildShapeInspector(ShapeObject shape)
    {
        BeginSection("Shape", expanded: true);
        AddEnumCombo("Type", shape.Kind, v => { shape.Kind = v; CommitChange("Shape kind"); CanvasControl.InvalidateCanvas(); });
        AddBrushRow("Fill", shape.Fill, b => { shape.Fill = b; CommitChange("Shape fill"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Corner radius", 0, 180, shape.CornerRadius, " px", v => { shape.CornerRadius = v; CommitChange("Corner radius", "cr"); CanvasControl.InvalidateCanvas(); }, 1);
        AddSlider("Sides / points", 3, 20, shape.PolygonSides, "", v => { shape.PolygonSides = (int)v; CommitChange("Polygon sides", "ps"); CanvasControl.InvalidateCanvas(); }, 1);
        AddSlider("Star inner ratio", 0.15f, 0.85f, shape.StarInnerRatio, "", v => { shape.StarInnerRatio = v; CommitChange("Star ratio", "sr"); CanvasControl.InvalidateCanvas(); }, 0.02);
    }

    private void BuildImageInspector(ImageObject img)
    {
        BeginSection("Image", expanded: true);
        var cutoutBtn = new Button { Content = "Remove background / Eraser...", HorizontalAlignment = HorizontalAlignment.Stretch };
        cutoutBtn.Click += RemoveBg_Click;
        AddControl(cutoutBtn);
        AddToggle("Circular crop", img.CircularCrop, v => { img.CircularCrop = v; CommitChange("Circular crop"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Corner radius", 0, 200, img.CornerRadius, " px", v => { img.CornerRadius = v; CommitChange("Image radius", "ir"); CanvasControl.InvalidateCanvas(); }, 1);

        BeginSection("Adjustments & filters", expanded: false);
        var a = img.Adjustments;
        AddEnumCombo("Filter preset", a.Preset, v => { a.Preset = v; CommitChange("Image filter"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Brightness", -100, 100, a.Brightness, "", v => { a.Brightness = v; CommitChange("Brightness", "ib"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Contrast", -100, 100, a.Contrast, "", v => { a.Contrast = v; CommitChange("Contrast", "ic"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Saturation", -100, 100, a.Saturation, "", v => { a.Saturation = v; CommitChange("Saturation", "is"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Hue", -180, 180, a.Hue, "°", v => { a.Hue = v; CommitChange("Hue", "ih"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Temperature", -100, 100, a.Temperature, "", v => { a.Temperature = v; CommitChange("Temperature", "it"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Exposure", -100, 100, a.Exposure, "", v => { a.Exposure = v; CommitChange("Exposure", "ie"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Blur", 0, 40, a.Blur, " px", v => { a.Blur = v; CommitChange("Blur", "ibl"); CanvasControl.InvalidateCanvas(); }, 0.5);
        AddSlider("Sharpen", 0, 100, a.Sharpen, "", v => { a.Sharpen = v; CommitChange("Sharpen", "ish"); CanvasControl.InvalidateCanvas(); }, 1);
        AddSlider("Vignette", 0, 100, a.Vignette, "", v => { a.Vignette = v; CommitChange("Vignette", "iv"); CanvasControl.InvalidateCanvas(); }, 1);
        AddToggle("Color overlay", a.ColorOverlayEnabled, v => { a.ColorOverlayEnabled = v; CommitChange("Overlay"); CanvasControl.InvalidateCanvas(); });
        AddBrushRow("Overlay fill", a.ColorOverlay, b => { a.ColorOverlay = b; CommitChange("Overlay fill"); CanvasControl.InvalidateCanvas(); });
    }

    private void BuildStickerInspector(StickerObject sticker)
    {
        BeginSection("Sticker", expanded: true);
        AddToggle("Apply color tint", sticker.UseTint, v => { sticker.UseTint = v; CommitChange("Sticker tint"); CanvasControl.InvalidateCanvas(); });
        AddBrushRow("Tint color", sticker.TintFill, b => { sticker.TintFill = b; CommitChange("Sticker tint color"); CanvasControl.InvalidateCanvas(); });
    }

    private void AddTransformSection(SceneObject obj)
    {
        BeginSection("Transform", expanded: true);
        AddSlider("Opacity", 0f, 1f, obj.Opacity, "", v => { obj.Opacity = v; CommitChange("Opacity", "op"); CanvasControl.InvalidateCanvas(); }, 0.02);
        AddSlider("Rotation", 0f, 360f, obj.Rotation, "°", v => { obj.Rotation = v; CommitChange("Rotation", "rot"); CanvasControl.InvalidateCanvas(); }, 1);
        AddEnumCombo("Blend mode", obj.BlendMode, v => { obj.BlendMode = v; CommitChange("Blend mode"); CanvasControl.InvalidateCanvas(); });

        var flips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var fh = new ToggleButton { Content = "Flip H", IsChecked = obj.FlipHorizontal };
        fh.Click += (_, _) => { obj.FlipHorizontal = fh.IsChecked == true; CommitChange("Flip H"); CanvasControl.InvalidateCanvas(); };
        var fv = new ToggleButton { Content = "Flip V", IsChecked = obj.FlipVertical };
        fv.Click += (_, _) => { obj.FlipVertical = fv.IsChecked == true; CommitChange("Flip V"); CanvasControl.InvalidateCanvas(); };
        var persp = new Button { Content = "Perspective" };
        persp.Click += TogglePerspective_Click;
        flips.Children.Add(fh);
        flips.Children.Add(fv);
        flips.Children.Add(persp);
        AddControl(flips);
    }

    private void BuildCommonEffectsInspector(SceneObject obj)
    {
        BeginSection("Stroke / Outline", expanded: obj.Stroke.Enabled);
        AddToggle("Enable stroke", obj.Stroke.Enabled, v => { obj.Stroke.Enabled = v; CommitChange("Toggle stroke"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Width", 0.5f, 32f, obj.Stroke.Width, " px", v => { obj.Stroke.Width = v; CommitChange("Stroke width", "sw"); CanvasControl.InvalidateCanvas(); }, 0.5);
        AddBrushRow("Fill", obj.Stroke.Fill, b => { obj.Stroke.Fill = b; CommitChange("Stroke fill"); CanvasControl.InvalidateCanvas(); });

        BeginSection("Shadow & glow", expanded: obj.Shadow.Enabled);
        AddToggle("Enable shadow", obj.Shadow.Enabled, v => { obj.Shadow.Enabled = v; CommitChange("Toggle shadow"); CanvasControl.InvalidateCanvas(); });
        AddToggle("Glow mode", obj.Shadow.OuterGlowEnabled, v => { obj.Shadow.OuterGlowEnabled = v; CommitChange("Toggle glow"); CanvasControl.InvalidateCanvas(); });
        AddColorButton("Color", obj.Shadow.Color, c => { obj.Shadow.Color = c; CommitChange("Shadow color"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Blur", 0, 60, obj.Shadow.BlurRadius, " px", v => { obj.Shadow.BlurRadius = v; CommitChange("Shadow blur", "shb"); CanvasControl.InvalidateCanvas(); }, 0.5);
        AddSlider("Offset X", -60, 60, obj.Shadow.OffsetX, " px", v => { obj.Shadow.OffsetX = v; CommitChange("Shadow X", "shx"); CanvasControl.InvalidateCanvas(); }, 1);
        AddSlider("Offset Y", -60, 60, obj.Shadow.OffsetY, " px", v => { obj.Shadow.OffsetY = v; CommitChange("Shadow Y", "shy"); CanvasControl.InvalidateCanvas(); }, 1);

        BeginSection("Inner shadow", expanded: obj.InnerShadow.Enabled);
        AddToggle("Enable inner shadow", obj.InnerShadow.Enabled, v => { obj.InnerShadow.Enabled = v; CommitChange("Inner shadow"); CanvasControl.InvalidateCanvas(); });
        AddColorButton("Color", obj.InnerShadow.Color, c => { obj.InnerShadow.Color = c; CommitChange("Inner color"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Blur", 0, 40, obj.InnerShadow.BlurRadius, " px", v => { obj.InnerShadow.BlurRadius = v; CommitChange("Inner blur", "inb"); CanvasControl.InvalidateCanvas(); }, 0.5);

        BeginSection("Emboss & bevel", expanded: obj.Emboss.Enabled);
        AddToggle("Enable emboss", obj.Emboss.Enabled, v => { obj.Emboss.Enabled = v; CommitChange("Toggle emboss"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Light angle", 0, 360, obj.Emboss.LightAngleDegrees, "°", v => { obj.Emboss.LightAngleDegrees = v; CommitChange("Emboss angle", "ea"); CanvasControl.InvalidateCanvas(); }, 1);
        AddSlider("Intensity", 0.1f, 2f, obj.Emboss.Intensity, "", v => { obj.Emboss.Intensity = v; CommitChange("Emboss intensity", "ei"); CanvasControl.InvalidateCanvas(); }, 0.05);
        AddSlider("Bevel", 0.1f, 1f, obj.Emboss.Bevel, "", v => { obj.Emboss.Bevel = v; CommitChange("Emboss bevel", "eb"); CanvasControl.InvalidateCanvas(); }, 0.05);

        BeginSection("3D extrusion", expanded: obj.ThreeD.Enabled);
        var td = obj.ThreeD;
        AddToggle("Enable 3D", td.Enabled, v => { td.Enabled = v; CommitChange("Toggle 3D"); CanvasControl.InvalidateCanvas(); });
        AddEnumCombo("Projection", td.ViewType, v => { td.ViewType = v; CommitChange("3D mode"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Depth", 1, 80, td.Depth, "", v => { td.Depth = v; CommitChange("3D depth", "3dd"); CanvasControl.InvalidateCanvas(); }, 1);
        AddSlider("Direction", 0, 360, td.ObliqueAngleDegrees, "°", v => { td.ObliqueAngleDegrees = v; CommitChange("3D angle", "3da"); CanvasControl.InvalidateCanvas(); }, 1);
        AddSlider("Darken", 0.1f, 0.9f, td.Darken, "", v => { td.Darken = v; CommitChange("3D darken", "3dk"); CanvasControl.InvalidateCanvas(); }, 0.02);
        AddSlider("Tilt X", -60, 60, td.RotationX, "°", v => { td.RotationX = v; CommitChange("3D rot X", "3drx"); CanvasControl.InvalidateCanvas(); }, 1);
        AddSlider("Tilt Y", -60, 60, td.RotationY, "°", v => { td.RotationY = v; CommitChange("3D rot Y", "3dry"); CanvasControl.InvalidateCanvas(); }, 1);
        AddEnumCombo("Depth material", td.DepthFillMode, v => { td.DepthFillMode = v; CommitChange("3D fill mode"); CanvasControl.InvalidateCanvas(); });
        AddToggle("Lighting", td.LightingEnabled, v => { td.LightingEnabled = v; CommitChange("3D light"); CanvasControl.InvalidateCanvas(); });
        AddToggle("Ground shadow", td.GroundShadowEnabled, v => { td.GroundShadowEnabled = v; CommitChange("3D ground shadow"); CanvasControl.InvalidateCanvas(); });
    }

    // === Native Windows 11 Fluent Control Helpers ===

    private void AddTextInput(string label, string value, Action<string> onChanged)
    {
        var tb = new TextBox { Header = label, Text = value };
        tb.LostFocus += (_, _) => { if (tb.Text != value) onChanged(tb.Text); };
        AddControl(tb);
    }

    private void AddToggle(string label, bool value, Action<bool> onChanged)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tb = new TextBlock
        {
            Text = label,
            Style = (Style)Application.Current.Resources["BodyTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center
        };
        var ts = new ToggleSwitch
        {
            IsOn = value,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            Margin = new Thickness(0, -4, -12, -4)
        };
        ts.Toggled += (_, _) => onChanged(ts.IsOn);

        Grid.SetColumn(tb, 0);
        Grid.SetColumn(ts, 1);
        row.Children.Add(tb);
        row.Children.Add(ts);
        AddControl(row);
    }

    private void AddSlider(string label, double min, double max, float value, string unit, Action<float> onChanged, double step = 1)
    {
        var wrap = new StackPanel { Spacing = 2 };
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var lbl = new TextBlock
        {
            Text = label,
            Style = (Style)Application.Current.Resources["BodyTextBlockStyle"]
        };
        var val = new TextBlock
        {
            Text = $"{value:0.##}{unit}",
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(lbl, 0);
        Grid.SetColumn(val, 1);
        header.Children.Add(lbl);
        header.Children.Add(val);

        var s = new Slider
        {
            Minimum = min, Maximum = max, StepFrequency = step,
            Value = Math.Clamp(value, min, max),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        s.ValueChanged += (_, e) =>
        {
            val.Text = $"{e.NewValue:0.##}{unit}";
            onChanged((float)e.NewValue);
        };

        wrap.Children.Add(header);
        wrap.Children.Add(s);
        AddControl(wrap);
    }

    private void AddEnumCombo<T>(string label, T current, Action<T> onChanged) where T : struct, Enum
    {
        var combo = new ComboBox { Header = label, HorizontalAlignment = HorizontalAlignment.Stretch };
        var values = Enum.GetValues<T>();
        foreach (var v in values) combo.Items.Add(v.ToString());
        combo.SelectedItem = current.ToString();
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex >= 0) onChanged(values[combo.SelectedIndex]);
        };
        AddControl(combo);
    }

    private void AddColorButton(string label, ColorRgba current, Action<ColorRgba> onPicked)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        row.Children.Add(new TextBlock
        {
            Text = label,
            Style = (Style)Application.Current.Resources["BodyTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center
        });

        var btn = new Button
        {
            Height = 28,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(EditorDialogs.ToWinUIColor(current)),
            CornerRadius = new CornerRadius(4)
        };
        btn.Click += async (_, _) =>
        {
            var picked = await EditorDialogs.ShowColorPickerAsync(RootGrid.XamlRoot, current, label);
            if (picked != null)
            {
                btn.Background = new SolidColorBrush(EditorDialogs.ToWinUIColor(picked));
                onPicked(picked);
            }
        };
        Grid.SetColumn(btn, 1);
        row.Children.Add(btn);
        AddControl(row);
    }

    private void AddBrushRow(string label, BrushDefinition current, Action<BrushDefinition> onPicked)
    {
        var row = new Grid { ColumnSpacing = 6 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        row.Children.Add(new TextBlock
        {
            Text = label,
            Style = (Style)Application.Current.Resources["BodyTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center
        });

        var colBtn = new Button
        {
            Height = 28,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(EditorDialogs.ToWinUIColor(current.SolidColor)),
            CornerRadius = new CornerRadius(4)
        };
        ToolTipService.SetToolTip(colBtn, "Solid color");
        colBtn.Click += async (_, _) =>
        {
            var picked = await EditorDialogs.ShowColorPickerAsync(RootGrid.XamlRoot, current.SolidColor, label);
            if (picked != null)
            {
                colBtn.Background = new SolidColorBrush(EditorDialogs.ToWinUIColor(picked));
                onPicked(BrushDefinition.Solid(picked));
            }
        };

        var gradBtn = new Button { Content = "Gradient", Padding = new Thickness(10, 4, 10, 4) };
        gradBtn.Click += async (_, _) =>
        {
            var picked = await EditorDialogs.ShowGradientBuilderAsync(RootGrid.XamlRoot, current, label);
            if (picked != null) onPicked(picked);
        };

        Grid.SetColumn(colBtn, 1);
        Grid.SetColumn(gradBtn, 2);
        row.Children.Add(colBtn);
        row.Children.Add(gradBtn);
        AddControl(row);
    }

    private static Button MiniBtn(string text, RoutedEventHandler click)
    {
        var b = new Button { Content = text, Padding = new Thickness(10, 4, 10, 4) };
        b.Click += click;
        return b;
    }
}
