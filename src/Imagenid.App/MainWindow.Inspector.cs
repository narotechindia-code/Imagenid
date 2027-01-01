using Imagenid.App.Controls;
using Imagenid.App.Dialogs;
using Imagenid.App.Services;
using Imagenid.Core.Assets;
using Imagenid.Core.Geometry;
using Imagenid.Core.Model;
using Imagenid.Core.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using SkiaSharp;
using System.Text.Json;

namespace Imagenid.App;

public sealed partial class MainWindow
{
    private StackPanel _activeSection = null!;
    private static List<string>? _cachedFontFamilies;
    private string? _inspectorTargetKey;

    private static List<string> GetSystemFontFamilies() =>
        _cachedFontFamilies ??= SKFontManager.Default.GetFontFamilies().OrderBy(f => f).ToList();

    private string ComputeInspectorTargetKey()
    {
        if (CanvasControl.ActiveTool == EditorTool.Draw) return "tool:draw";
        if (CanvasControl.SelectedIds.Count > 1) return $"multi:{CanvasControl.SelectedIds.Count}";
        var obj = GetPrimarySelected();
        return obj == null ? "canvas" : $"obj:{obj.Id}:{obj.ObjectType}";
    }

    private void RebuildInspector(bool force = false)
    {
        var key = ComputeInspectorTargetKey();
        if (!force && key == _inspectorTargetKey && InspectorPanel.Children.Count > 0)
            return;
        _inspectorTargetKey = key;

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
            SceneObjectType.Frame => "Frame Properties",
            _ => "Layer Properties"
        };

        // Native top identity card
        AddTextInput("Layer name", obj.Name, v =>
        {
            obj.Name = v;
            UpdateLayerRowName(obj);
            CommitChange("Rename layer", "rename");
        });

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
                AddEnumCombo("Symmetry", draw.SymmetryMode, v => { draw.SymmetryMode = v; CommitChange("Drawing symmetry"); CanvasControl.InvalidateCanvas(); });
                var undoStroke = new Button { Content = "Undo last stroke", HorizontalAlignment = HorizontalAlignment.Stretch };
                undoStroke.Click += (_, _) => CanvasControl.UndoLastDrawingStroke();
                AddControl(undoStroke);
                var paintMore = new Button { Content = "Continue painting", HorizontalAlignment = HorizontalAlignment.Stretch };
                paintMore.Click += (_, _) => ToolDraw_Click(paintMore, new RoutedEventArgs());
                AddControl(paintMore);
                break;
            case GroupObject grp:
                BuildGroupInspector(grp);
                break;
            case FrameObject frame:
                BuildFrameInspector(frame);
                break;
        }

        AddTransformSection(obj);

        if (obj is TextObject or ShapeObject or ImageObject or StickerObject or GroupObject or FrameObject)
        {
            BuildCommonEffectsInspector(obj);
        }
    }

    private void BuildGroupInspector(GroupObject grp)
    {
        BeginSection($"Group ({grp.Children.Count} layers)", expanded: true);
        var ungroupBtn = new Button { Content = "Ungroup layers", HorizontalAlignment = HorizontalAlignment.Stretch };
        ungroupBtn.Click += Ungroup_Click;
        AddControl(ungroupBtn);
        var flattenBtn = new Button { Content = "Flatten group to image", HorizontalAlignment = HorizontalAlignment.Stretch };
        flattenBtn.Click += (_, _) => FlattenGroup(grp);
        AddControl(flattenBtn);
    }

    private void BuildFrameInspector(FrameObject frame)
    {
        BeginSection("Photo Frame", expanded: true);
        AddEnumCombo("Frame shape", frame.Kind, v => { frame.Kind = v; CommitChange("Frame shape"); CanvasControl.InvalidateCanvas(); });
        var assignBtn = new Button { Content = "Assign Photo...", HorizontalAlignment = HorizontalAlignment.Stretch };
        assignBtn.Click += (_, _) => AssignPhotoToFrame(frame);
        AddControl(assignBtn);
        if (!string.IsNullOrEmpty(frame.ImageAssetId))
        {
            var clearBtn = new Button { Content = "Clear Photo", HorizontalAlignment = HorizontalAlignment.Stretch };
            clearBtn.Click += (_, _) => { frame.ImageAssetId = null; CommitChange("Clear frame photo"); RebuildInspector(force: true); CanvasControl.InvalidateCanvas(); };
            AddControl(clearBtn);
        }
        AddSlider("Inner zoom", 0.4f, 4f, frame.ImageScale, "×", v => { frame.ImageScale = v; CommitPreview("Frame zoom", "fr_z"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.05);
        AddSlider("Offset X", -400, 400, frame.ImageOffsetX, " px", v => { frame.ImageOffsetX = v; CommitPreview("Frame pan X", "fr_x"); CanvasControl.InvalidateCanvas(interactive: true); }, 2);
        AddSlider("Offset Y", -400, 400, frame.ImageOffsetY, " px", v => { frame.ImageOffsetY = v; CommitPreview("Frame pan Y", "fr_y"); CanvasControl.InvalidateCanvas(interactive: true); }, 2);
        AddSlider("Corner radius", 0, 120, frame.CornerRadius, " px", v => { frame.CornerRadius = v; CommitPreview("Frame radius", "fr_r"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        AddSlider("Border width", 0, 24, frame.FrameBorderWidth, " px", v => { frame.FrameBorderWidth = v; CommitPreview("Frame border", "fr_bw"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        AddColorButton("Border color", frame.FrameBorderColor, c => { frame.FrameBorderColor = c; CommitChange("Frame border color"); CanvasControl.InvalidateCanvas(); });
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
        AddSlider("Rotation", -180, 180, fx.RotationDegrees, "°", v => { fx.RotationDegrees = v; CommitPreview("Rotate canvas", "c_rot"); CanvasControl.InvalidateCanvas(interactive: true); });
        AddSlider("Brightness", -100, 100, fx.Brightness, "", v => { fx.Brightness = v; CommitPreview("Canvas brightness", "c_bri"); CanvasControl.InvalidateCanvas(interactive: true); });
        AddSlider("Contrast", -100, 100, fx.Contrast, "", v => { fx.Contrast = v; CommitPreview("Canvas contrast", "c_con"); CanvasControl.InvalidateCanvas(interactive: true); });
        AddSlider("Saturation", -100, 100, fx.Saturation, "", v => { fx.Saturation = v; CommitPreview("Canvas saturation", "c_sat"); CanvasControl.InvalidateCanvas(interactive: true); });
        AddSlider("Hue", -180, 180, fx.Hue, "°", v => { fx.Hue = v; CommitPreview("Canvas hue", "c_hue"); CanvasControl.InvalidateCanvas(interactive: true); });
        AddSlider("Temperature", -100, 100, fx.Temperature, "", v => { fx.Temperature = v; CommitPreview("Canvas temp", "c_tmp"); CanvasControl.InvalidateCanvas(interactive: true); });
        AddSlider("Exposure", -100, 100, fx.Exposure, "", v => { fx.Exposure = v; CommitPreview("Canvas exposure", "c_exp"); CanvasControl.InvalidateCanvas(interactive: true); });

        BeginSection("Overlays", expanded: false);
        AddToggle("Vignette", fx.VignetteEnabled, v => { fx.VignetteEnabled = v; CommitChange("Toggle vignette"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Vignette strength", 0, 1, fx.VignetteIntensity, "", v => { fx.VignetteIntensity = v; CommitPreview("Vignette", "c_vig"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.02);
        AddColorButton("Vignette color", fx.VignetteColor, c => { fx.VignetteColor = c; CommitChange("Vignette color"); CanvasControl.InvalidateCanvas(); });
        AddToggle("Noise grain", fx.NoiseEnabled, v => { fx.NoiseEnabled = v; CommitChange("Toggle noise"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Noise opacity", 0, 0.5f, fx.NoiseOpacity, "", v => { fx.NoiseOpacity = v; CommitPreview("Noise", "c_noise"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.01);
        AddToggle("Diagonal stripes", fx.StripesEnabled, v => { fx.StripesEnabled = v; CommitChange("Toggle stripes"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Stripes opacity", 0, 0.6f, fx.StripesOpacity, "", v => { fx.StripesOpacity = v; CommitPreview("Stripes", "c_str"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.02);
        AddSlider("Stripes count", 6, 80, fx.StripesCount, "", v => { fx.StripesCount = (int)v; CommitPreview("Stripes count", "c_strc"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        AddSlider("Stripes angle", 0, 180, fx.StripesAngleDegrees, "°", v => { fx.StripesAngleDegrees = v; CommitPreview("Stripes angle", "c_stra"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        AddSlider("Grid spacing", 8, 256, _doc.GridSpacing, " px", v => { _doc.GridSpacing = (int)v; CommitPreview("Grid spacing", "c_grid"); CanvasControl.InvalidateCanvas(interactive: true, preserveSnapshot: true); }, 4);
    }

    private void BuildDrawingInspector()
    {
        AddEnumCombo("Tool mode", CanvasControl.BrushMode, v => { CanvasControl.BrushMode = v; RebuildInspector(force: true); });
        AddColorButton("Color", CanvasControl.BrushColor, c => CanvasControl.BrushColor = c);
        AddSlider("Size", 1, 96, CanvasControl.BrushWidth, " px", v => CanvasControl.BrushWidth = v, 1);
        AddSlider("Softness", 0, 40, CanvasControl.BrushBlur, " px", v => CanvasControl.BrushBlur = v, 0.5);
        AddSlider("Opacity", 0.05f, 1f, CanvasControl.BrushOpacity, "", v => CanvasControl.BrushOpacity = v, 0.05);
        if (CanvasControl.BrushMode == DrawingPenMode.Dashed)
        {
            AddSlider("Dash length", 2, 60, CanvasControl.BrushDashLength, " px", v => CanvasControl.BrushDashLength = v, 1);
            AddSlider("Dash gap", 2, 60, CanvasControl.BrushDashGap, " px", v => CanvasControl.BrushDashGap = v, 1);
        }
        AddEnumCombo("Symmetry", CanvasControl.BrushSymmetry, v => CanvasControl.BrushSymmetry = v);
        AddToggle("Fill closed shape", CanvasControl.BrushFilled, v => CanvasControl.BrushFilled = v);

        var undoBtn = new Button { Content = "Undo last stroke", HorizontalAlignment = HorizontalAlignment.Stretch };
        undoBtn.Click += (_, _) => CanvasControl.UndoLastDrawingStroke();
        AddControl(undoBtn);

        var clearBtn = new Button { Content = "Start new drawing layer", HorizontalAlignment = HorizontalAlignment.Stretch };
        clearBtn.Click += (_, _) => CanvasControl.ResetActiveDrawingObject();
        AddControl(clearBtn);
    }

    private void BuildMultiSelectInspector()
    {
        BeginSection("Align", expanded: true);
        AddToggle("Align to selection bounds", _alignToSelection, v => _alignToSelection = v);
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
        dRow.Children.Add(MiniBtn("Dist H", DistributeH_Click));
        dRow.Children.Add(MiniBtn("Dist V", DistributeV_Click));
        dRow.Children.Add(MiniBtn("Group", Group_Click));
        dRow.Children.Add(MiniBtn("Merge", (_, _) => MergeSelectedLayers()));
        AddControl(dRow);

        var selectedShapes = CanvasControl.SelectedIds
            .Select(id => _doc.FindObjectById(id))
            .OfType<ShapeObject>()
            .ToList();
        if (selectedShapes.Count >= 2)
        {
            BeginSection("Boolean shape ops", expanded: true);
            var bRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            bRow.Children.Add(MiniBtn("Union", (_, _) => ApplyBooleanOp(selectedShapes, BooleanShapeOp.Union)));
            bRow.Children.Add(MiniBtn("Sub", (_, _) => ApplyBooleanOp(selectedShapes, BooleanShapeOp.Subtract)));
            bRow.Children.Add(MiniBtn("Int", (_, _) => ApplyBooleanOp(selectedShapes, BooleanShapeOp.Intersect)));
            bRow.Children.Add(MiniBtn("XOR", (_, _) => ApplyBooleanOp(selectedShapes, BooleanShapeOp.Xor)));
            AddControl(bRow);
        }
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
            CommitPreview("Edit text", "txt_edit");
            CanvasControl.InvalidateCanvas(interactive: true);
        };
        textBox.LostFocus += (_, _) => FlushPendingHistory();
        AddControl(textBox);

        var savedStyles = App.Database.GetSavedTextStyles();
        var styleCombo = new ComboBox { Header = "Style preset", HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "Choose a style..." };
        foreach (var s in BuiltInCatalog.TextStyles) styleCombo.Items.Add(s.Name);
        foreach (var cs in savedStyles) styleCombo.Items.Add($"★ {cs.Name}");
        styleCombo.SelectionChanged += (_, _) =>
        {
            int idx = styleCombo.SelectedIndex;
            if (idx >= 0 && idx < BuiltInCatalog.TextStyles.Count)
            {
                BuiltInCatalog.TextStyles[idx].Apply(txt);
                CommitChange("Apply text style");
                RebuildInspector(force: true);
                CanvasControl.InvalidateCanvas();
            }
            else if (idx >= BuiltInCatalog.TextStyles.Count)
            {
                var cs = savedStyles[idx - BuiltInCatalog.TextStyles.Count];
                var parsed = JsonSerializer.Deserialize<TextObject>(cs.StyleJson, DocumentJson.CompactOptions);
                if (parsed != null)
                {
                    ApplyCopiedStyle(parsed, txt, copyTextProps: true);
                    CommitChange("Apply saved style");
                    RebuildInspector(force: true);
                    CanvasControl.InvalidateCanvas();
                }
            }
        };
        AddControl(styleCombo);

        var styleBtnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var saveStyleBtn = new Button { Content = "Save style..." };
        saveStyleBtn.Click += async (_, _) =>
        {
            var name = await EditorDialogs.ShowTextPromptAsync(RootGrid.XamlRoot, "Save Custom Text Style", "Preset name", $"{txt.FontFamily} Style");
            if (string.IsNullOrEmpty(name)) return;
            var json = JsonSerializer.Serialize<SceneObject>(txt, DocumentJson.CompactOptions);
            App.Database.SaveTextStyle(new SavedTextStyleItem(Guid.NewGuid().ToString("N")[..10], name, json, DateTime.UtcNow));
            StatusMessage.Text = $"Saved text style \"{name}\"";
            RebuildInspector(force: true);
        };
        var copyStyleBtn = new Button { Content = "Copy style" };
        copyStyleBtn.Click += CopyStyle_Click;
        var pasteStyleBtn = new Button { Content = "Paste style" };
        pasteStyleBtn.Click += PasteStyle_Click;
        styleBtnRow.Children.Add(saveStyleBtn);
        styleBtnRow.Children.Add(copyStyleBtn);
        styleBtnRow.Children.Add(pasteStyleBtn);
        AddControl(styleBtnRow);

        var fontCombo = new ComboBox { Header = "Font", HorizontalAlignment = HorizontalAlignment.Stretch };
        var installedCustom = GoogleFontsService.GetInstalledFontFamilies();
        foreach (var cf in installedCustom) fontCombo.Items.Add($"★ {cf}");
        var families = GetSystemFontFamilies();
        foreach (var f in families) fontCombo.Items.Add(f);
        var matchCustom = installedCustom.FirstOrDefault(f => string.Equals(f, txt.FontFamily, StringComparison.OrdinalIgnoreCase));
        fontCombo.SelectedItem = matchCustom != null
            ? $"★ {matchCustom}"
            : (families.FirstOrDefault(f => string.Equals(f, txt.FontFamily, StringComparison.OrdinalIgnoreCase)) ?? "Segoe UI");
        fontCombo.SelectionChanged += (_, _) =>
        {
            if (fontCombo.SelectedItem is string famRaw)
            {
                bool isCustom = famRaw.StartsWith("★ ", StringComparison.Ordinal);
                var fam = isCustom ? famRaw[2..] : famRaw;
                if (string.Equals(fam, txt.FontFamily, StringComparison.OrdinalIgnoreCase) && !isCustom) return;
                if (isCustom)
                {
                    var bytes = GoogleFontsService.TryReadInstalledFontBytes(fam);
                    if (bytes != null)
                    {
                        var aid = _doc.AddAsset(bytes, ".ttf");
                        txt.CustomFontAssetId = aid;
                        CanvasControl.Renderer.InvalidateAsset(aid);
                    }
                }
                else
                {
                    txt.CustomFontAssetId = null;
                }
                txt.FontFamily = fam;
                CommitChange("Change font");
                CanvasControl.InvalidateCanvas();
            }
        };
        AddControl(fontCombo);

        var fontBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var googleFontBtn = new Button { Content = "Install Google Fonts..." };
        googleFontBtn.Click += OpenGoogleFonts_Click;
        var importFontBtn = new Button { Content = "Local .ttf/.otf" };
        importFontBtn.Click += ImportFont_Click;
        fontBtns.Children.Add(googleFontBtn);
        fontBtns.Children.Add(importFontBtn);
        AddControl(fontBtns);

        AddSlider("Size", 8, 360, txt.FontSize, " pt", v => { txt.FontSize = v; CommitPreview("Font size", "fsize"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);

        var fmtRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var bBtn = new ToggleButton { Content = "B", FontWeight = Microsoft.UI.Text.FontWeights.Bold, IsChecked = txt.Bold, Width = 36 };
        bBtn.Click += (_, _) => { txt.Bold = bBtn.IsChecked == true; CommitChange("Toggle bold"); CanvasControl.InvalidateCanvas(); };
        var iBtn = new ToggleButton { Content = "I", FontStyle = Windows.UI.Text.FontStyle.Italic, IsChecked = txt.Italic, Width = 36 };
        iBtn.Click += (_, _) => { txt.Italic = iBtn.IsChecked == true; CommitChange("Toggle italic"); CanvasControl.InvalidateCanvas(); };
        var uBtn = new ToggleButton { Content = "U", IsChecked = txt.Underline, Width = 36 };
        uBtn.Click += (_, _) => { txt.Underline = uBtn.IsChecked == true; CommitChange("Toggle underline"); CanvasControl.InvalidateCanvas(); };
        var sBtn = new ToggleButton { Content = "S", IsChecked = txt.Strikethrough, Width = 36 };
        sBtn.Click += (_, _) => { txt.Strikethrough = sBtn.IsChecked == true; CommitChange("Toggle strikethrough"); CanvasControl.InvalidateCanvas(); };
        var cBtn = new ToggleButton { Content = "AA", IsChecked = txt.AllCaps, Width = 42 };
        cBtn.Click += (_, _) => { txt.AllCaps = cBtn.IsChecked == true; CommitChange("Toggle caps"); CanvasControl.InvalidateCanvas(); };
        fmtRow.Children.Add(bBtn);
        fmtRow.Children.Add(iBtn);
        fmtRow.Children.Add(uBtn);
        fmtRow.Children.Add(sBtn);
        fmtRow.Children.Add(cBtn);
        AddControl(fmtRow);

        AddEnumCombo("Script mode", txt.ScriptMode, v => { txt.ScriptMode = v; CommitChange("Script mode"); CanvasControl.InvalidateCanvas(); });
        AddToggle("Auto-fit font to width", txt.AutoFitFontSize, v => { txt.AutoFitFontSize = v; CommitChange("Auto-fit font"); CanvasControl.InvalidateCanvas(); });
        AddEnumCombo("Text warp", txt.WarpKind, v => { txt.WarpKind = v; CommitChange("Text warp"); CanvasControl.InvalidateCanvas(); });

        AddBrushRow("Fill", txt.Fill, b => { txt.Fill = b; CommitChange("Text fill"); CanvasControl.InvalidateCanvas(); });
        AddEnumCombo("Alignment", txt.Alignment, v => { txt.Alignment = v; CommitChange("Text align"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Letter spacing", -8, 48, txt.LetterSpacing, " px", v => { txt.LetterSpacing = v; CommitPreview("Letter spacing", "ls"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.5);
        AddSlider("Line spacing", 0.6f, 2.5f, txt.LineSpacingMultiplier, "×", v => { txt.LineSpacingMultiplier = v; CommitPreview("Line spacing", "lh"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.05);
        AddSlider("Curve", -350, 350, txt.CurveAngleDegrees, "°", v => { txt.CurveAngleDegrees = v; CommitPreview("Curve text", "curve"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        AddSlider("Blur", 0, 24, txt.BlurRadius, " px", v => { txt.BlurRadius = v; CommitPreview("Text blur", "tblur"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.5);

        BeginSection("Background box", expanded: txt.Background.Enabled);
        AddToggle("Enable background", txt.Background.Enabled, v => { txt.Background.Enabled = v; CommitChange("Text bg"); CanvasControl.InvalidateCanvas(); });
        AddBrushRow("Box fill", txt.Background.Fill, b => { txt.Background.Fill = b; CommitChange("Text bg fill"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Corner radius", 0, 80, txt.Background.BorderRadius, " px", v => { txt.Background.BorderRadius = v; CommitPreview("Bg radius", "bgrad"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        AddSlider("Padding H", 0, 120, txt.Background.PaddingLeft, " px", v => { txt.Background.PaddingLeft = v; txt.Background.PaddingRight = v; CommitPreview("Bg pad H", "bgph"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        AddSlider("Padding V", 0, 80, txt.Background.PaddingTop, " px", v => { txt.Background.PaddingTop = v; txt.Background.PaddingBottom = v; CommitPreview("Bg pad V", "bgpv"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);

        BeginSection("Reflection", expanded: txt.Reflection.Enabled);
        AddToggle("Enable reflection", txt.Reflection.Enabled, v => { txt.Reflection.Enabled = v; CommitChange("Reflection"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Opacity", 0.05f, 1f, txt.Reflection.Opacity, "", v => { txt.Reflection.Opacity = v; CommitPreview("Refl opacity", "ro"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.05);
        AddSlider("Gap", 0, 80, txt.Reflection.OffsetY, " px", v => { txt.Reflection.OffsetY = v; CommitPreview("Refl offset", "ry"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
    }

    private void BuildShapeInspector(ShapeObject shape)
    {
        BeginSection("Shape", expanded: true);
        AddEnumCombo("Type", shape.Kind, v => { shape.CombinedSvgPathData = null; shape.Kind = v; CommitChange("Shape kind"); RebuildInspector(force: true); CanvasControl.InvalidateCanvas(); });
        AddBrushRow("Fill", shape.Fill, b => { shape.Fill = b; CommitChange("Shape fill"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Corner radius", 0, 180, shape.CornerRadius, " px", v => { shape.CornerRadius = v; CommitPreview("Corner radius", "cr"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        if (shape.Kind == ShapeKind.RoundedRectangle)
        {
            AddToggle("Per-corner radii", shape.UsePerCornerRadius, v => { shape.UsePerCornerRadius = v; CommitChange("Per-corner toggle"); RebuildInspector(force: true); CanvasControl.InvalidateCanvas(); });
            if (shape.UsePerCornerRadius)
            {
                AddSlider("Top-left", 0, 180, shape.CornerTL, " px", v => { shape.CornerTL = v; CommitPreview("Corner TL", "ctl"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
                AddSlider("Top-right", 0, 180, shape.CornerTR, " px", v => { shape.CornerTR = v; CommitPreview("Corner TR", "ctr"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
                AddSlider("Bottom-right", 0, 180, shape.CornerBR, " px", v => { shape.CornerBR = v; CommitPreview("Corner BR", "cbr"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
                AddSlider("Bottom-left", 0, 180, shape.CornerBL, " px", v => { shape.CornerBL = v; CommitPreview("Corner BL", "cbl"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
            }
        }
        AddSlider("Ring cutout", 0, 0.9f, shape.RingThicknessNormalized, "", v => { shape.RingThicknessNormalized = v; CommitPreview("Ring cutout", "ring"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.02);
        if (shape.Kind is ShapeKind.Polygon or ShapeKind.Star)
            AddSlider("Sides / points", 3, 24, shape.PolygonSides, "", v => { shape.PolygonSides = (int)v; CommitPreview("Polygon sides", "ps"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        if (shape.Kind == ShapeKind.Star)
            AddSlider("Star inner ratio", 0.15f, 0.85f, shape.StarInnerRatio, "", v => { shape.StarInnerRatio = v; CommitPreview("Star ratio", "sr"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.02);
        if (shape.Kind is ShapeKind.Arrow or ShapeKind.DoubleArrow or ShapeKind.VerticalArrow)
        {
            AddSlider("Arrow head size", 0.12f, 0.5f, shape.ArrowHeadSize, "", v => { shape.ArrowHeadSize = v; CommitPreview("Arrow head", "ah"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.01);
            AddSlider("Shaft thickness", 0.1f, 0.85f, shape.ArrowShaftThickness, "", v => { shape.ArrowShaftThickness = v; CommitPreview("Arrow shaft", "as"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.01);
        }
        if (shape.Kind == ShapeKind.Arc)
        {
            AddSlider("Arc start", 0, 360, shape.ArcStartDegrees, "°", v => { shape.ArcStartDegrees = v; CommitPreview("Arc start", "arcs"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
            AddSlider("Arc sweep", 10, 359, shape.ArcSweepDegrees, "°", v => { shape.ArcSweepDegrees = v; CommitPreview("Arc sweep", "arcw"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        }
    }

    private void BuildImageInspector(ImageObject img)
    {
        BeginSection("Image", expanded: true);
        var cutoutBtn = new Button { Content = "Remove background / Eraser...", HorizontalAlignment = HorizontalAlignment.Stretch };
        cutoutBtn.Click += RemoveBg_Click;
        AddControl(cutoutBtn);
        AddToggle("Circular crop", img.CircularCrop, v => { img.CircularCrop = v; CommitChange("Circular crop"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Corner radius", 0, 200, img.CornerRadius, " px", v => { img.CornerRadius = v; CommitPreview("Image radius", "ir"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);

        BeginSection("Adjustments & filters", expanded: false);
        var a = img.Adjustments;
        AddEnumCombo("Filter preset", a.Preset, v => { a.Preset = v; CommitChange("Image filter"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Brightness", -100, 100, a.Brightness, "", v => { a.Brightness = v; CommitPreview("Brightness", "ib"); CanvasControl.InvalidateCanvas(interactive: true); });
        AddSlider("Contrast", -100, 100, a.Contrast, "", v => { a.Contrast = v; CommitPreview("Contrast", "ic"); CanvasControl.InvalidateCanvas(interactive: true); });
        AddSlider("Saturation", -100, 100, a.Saturation, "", v => { a.Saturation = v; CommitPreview("Saturation", "is"); CanvasControl.InvalidateCanvas(interactive: true); });
        AddSlider("Hue", -180, 180, a.Hue, "°", v => { a.Hue = v; CommitPreview("Hue", "ih"); CanvasControl.InvalidateCanvas(interactive: true); });
        AddSlider("Temperature", -100, 100, a.Temperature, "", v => { a.Temperature = v; CommitPreview("Temperature", "it"); CanvasControl.InvalidateCanvas(interactive: true); });
        AddSlider("Exposure", -100, 100, a.Exposure, "", v => { a.Exposure = v; CommitPreview("Exposure", "ie"); CanvasControl.InvalidateCanvas(interactive: true); });
        AddSlider("Highlights", -100, 100, a.Highlights, "", v => { a.Highlights = v; CommitPreview("Highlights", "ihl"); CanvasControl.InvalidateCanvas(interactive: true); });
        AddSlider("Shadows", -100, 100, a.Shadows, "", v => { a.Shadows = v; CommitPreview("Shadows", "ishd"); CanvasControl.InvalidateCanvas(interactive: true); });
        AddSlider("Clarity", 0, 100, a.Clarity, "", v => { a.Clarity = v; CommitPreview("Clarity", "iclr"); CanvasControl.InvalidateCanvas(interactive: true); });
        AddSlider("Blur", 0, 40, a.Blur, " px", v => { a.Blur = v; CommitPreview("Blur", "ibl"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.5);
        AddSlider("Sharpen", 0, 100, a.Sharpen, "", v => { a.Sharpen = v; CommitPreview("Sharpen", "ish"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        AddSlider("Grain", 0, 100, a.Grain, "", v => { a.Grain = v; CommitPreview("Grain", "igr"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        AddSlider("Pixelate", 0, 100, a.Pixelate, "", v => { a.Pixelate = v; CommitPreview("Pixelate", "ipix"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        AddSlider("Chromatic shift", 0, 100, a.ChromaticAberration, "", v => { a.ChromaticAberration = v; CommitPreview("Chromatic", "ichr"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        AddToggle("Halftone dots", a.HalftoneEnabled, v => { a.HalftoneEnabled = v; CommitChange("Halftone"); CanvasControl.InvalidateCanvas(); });
        AddToggle("Duotone", a.DuotoneEnabled, v => { a.DuotoneEnabled = v; CommitChange("Duotone"); RebuildInspector(force: true); CanvasControl.InvalidateCanvas(); });
        if (a.DuotoneEnabled)
        {
            AddColorButton("Duotone dark", a.DuotoneDark, c => { a.DuotoneDark = c; CommitChange("Duotone dark"); CanvasControl.InvalidateCanvas(); });
            AddColorButton("Duotone light", a.DuotoneLight, c => { a.DuotoneLight = c; CommitChange("Duotone light"); CanvasControl.InvalidateCanvas(); });
        }
        AddSlider("Vignette", 0, 100, a.Vignette, "", v => { a.Vignette = v; CommitPreview("Vignette", "iv"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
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

        // Exact numeric X, Y, W, H inputs with Lock Aspect Ratio
        bool lockAspect = true;
        float aspect = obj.Width / Math.Max(1f, obj.Height);
        bool syncingDims = false;

        var xyGrid = new Grid { ColumnSpacing = 6 };
        xyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        xyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var xBox = new NumberBox { Header = "X", Value = Math.Round(obj.X, 1), SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden };
        var yBox = new NumberBox { Header = "Y", Value = Math.Round(obj.Y, 1), SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden };
        xBox.ValueChanged += (_, e) => { if (!double.IsNaN(e.NewValue)) { obj.X = (float)e.NewValue; CommitPreview("Position X", "pos_x"); CanvasControl.InvalidateCanvas(interactive: true); } };
        yBox.ValueChanged += (_, e) => { if (!double.IsNaN(e.NewValue)) { obj.Y = (float)e.NewValue; CommitPreview("Position Y", "pos_y"); CanvasControl.InvalidateCanvas(interactive: true); } };
        Grid.SetColumn(xBox, 0); Grid.SetColumn(yBox, 1);
        xyGrid.Children.Add(xBox); xyGrid.Children.Add(yBox);
        AddControl(xyGrid);

        var whGrid = new Grid { ColumnSpacing = 6 };
        whGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        whGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var wBox = new NumberBox { Header = "W", Value = Math.Round(obj.Width, 1), Minimum = 8, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden };
        var hBox = new NumberBox { Header = "H", Value = Math.Round(obj.Height, 1), Minimum = 8, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Hidden };
        wBox.ValueChanged += (_, e) =>
        {
            if (syncingDims || double.IsNaN(e.NewValue) || e.NewValue < 8) return;
            syncingDims = true;
            obj.Width = (float)e.NewValue;
            if (lockAspect) { obj.Height = Math.Max(8f, obj.Width / Math.Max(0.05f, aspect)); hBox.Value = Math.Round(obj.Height, 1); }
            syncingDims = false;
            CommitPreview("Width", "dim_w"); CanvasControl.InvalidateCanvas(interactive: true);
        };
        hBox.ValueChanged += (_, e) =>
        {
            if (syncingDims || double.IsNaN(e.NewValue) || e.NewValue < 8) return;
            syncingDims = true;
            obj.Height = (float)e.NewValue;
            if (lockAspect) { obj.Width = Math.Max(8f, obj.Height * Math.Max(0.05f, aspect)); wBox.Value = Math.Round(obj.Width, 1); }
            syncingDims = false;
            CommitPreview("Height", "dim_h"); CanvasControl.InvalidateCanvas(interactive: true);
        };
        Grid.SetColumn(wBox, 0); Grid.SetColumn(hBox, 1);
        whGrid.Children.Add(wBox); whGrid.Children.Add(hBox);
        AddControl(whGrid);
        AddToggle("Lock aspect ratio", lockAspect, v => lockAspect = v);

        AddSlider("Opacity", 0f, 1f, obj.Opacity, "", v => { obj.Opacity = v; CommitPreview("Opacity", "op"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.02);
        AddSlider("Rotation", 0f, 360f, obj.Rotation, "°", v => { obj.Rotation = v; CommitPreview("Rotation", "rot"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        AddEnumCombo("Blend mode", obj.BlendMode, v => { obj.BlendMode = v; CommitChange("Blend mode"); CanvasControl.InvalidateCanvas(); });
        AddToggle("Clip to layer below", obj.ClipToPrevious, v => { obj.ClipToPrevious = v; CommitChange("Clip mask"); CanvasControl.InvalidateCanvas(); });

        // Layer color tag swatches
        var tagRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        (string? Tag, string Hex)[] tags = [(null, "#64748B"), ("Red", "#EF4444"), ("Orange", "#F97316"), ("Green", "#10B981"), ("Blue", "#3B82F6"), ("Purple", "#A855F7")];
        foreach (var (tag, hex) in tags)
        {
            var tb = new Button
            {
                Width = 18, Height = 18, Padding = new Thickness(0), CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(EditorDialogs.ToWinUIColor(ColorRgba.FromHex(hex))),
                Opacity = obj.ColorTag == tag ? 1.0 : 0.45
            };
            ToolTipService.SetToolTip(tb, tag ?? "No tag");
            tb.Click += (_, _) => { obj.ColorTag = tag; CommitChange("Layer tag"); RefreshAll(); };
            tagRow.Children.Add(tb);
        }
        AddControl(tagRow);

        var flips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var fh = new ToggleButton { Content = "Flip H", IsChecked = obj.FlipHorizontal };
        fh.Click += (_, _) => { obj.FlipHorizontal = fh.IsChecked == true; CommitChange("Flip H"); CanvasControl.InvalidateCanvas(); };
        var fv = new ToggleButton { Content = "Flip V", IsChecked = obj.FlipVertical };
        fv.Click += (_, _) => { obj.FlipVertical = fv.IsChecked == true; CommitChange("Flip V"); CanvasControl.InvalidateCanvas(); };
        var r90 = MiniBtn("+90°", (_, _) => { obj.Rotation = (obj.Rotation + 90f) % 360f; CommitChange("Rotate 90°"); RefreshAll(); });
        var persp = MiniBtn("Persp", TogglePerspective_Click);
        flips.Children.Add(fh);
        flips.Children.Add(fv);
        flips.Children.Add(r90);
        flips.Children.Add(persp);
        AddControl(flips);
    }

    private void BuildCommonEffectsInspector(SceneObject obj)
    {
        BeginSection("Stroke / Outline", expanded: obj.Stroke.Enabled);
        AddToggle("Enable stroke", obj.Stroke.Enabled, v => { obj.Stroke.Enabled = v; CommitChange("Toggle stroke"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Width", 0.5f, 32f, obj.Stroke.Width, " px", v => { obj.Stroke.Width = v; CommitPreview("Stroke width", "sw"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.5);
        AddBrushRow("Fill", obj.Stroke.Fill, b => { obj.Stroke.Fill = b; CommitChange("Stroke fill"); CanvasControl.InvalidateCanvas(); });
        AddEnumCombo("Join", obj.Stroke.Join, v => { obj.Stroke.Join = v; CommitChange("Stroke join"); CanvasControl.InvalidateCanvas(); });
        AddEnumCombo("Cap", obj.Stroke.Cap, v => { obj.Stroke.Cap = v; CommitChange("Stroke cap"); CanvasControl.InvalidateCanvas(); });
        AddToggle("Dashed stroke", obj.Stroke.Dashed, v => { obj.Stroke.Dashed = v; CommitChange("Dashed stroke"); CanvasControl.InvalidateCanvas(); });
        if (obj.Stroke.Dashed)
        {
            AddSlider("Dash length", 2, 60, obj.Stroke.DashLength, " px", v => { obj.Stroke.DashLength = v; CommitPreview("Dash length", "sd_l"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
            AddSlider("Dash gap", 2, 60, obj.Stroke.DashGap, " px", v => { obj.Stroke.DashGap = v; CommitPreview("Dash gap", "sd_g"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        }

        BeginSection("Shadow & glow", expanded: obj.Shadow.Enabled);
        AddToggle("Enable shadow", obj.Shadow.Enabled, v => { obj.Shadow.Enabled = v; CommitChange("Toggle shadow"); CanvasControl.InvalidateCanvas(); });
        AddToggle("Glow mode", obj.Shadow.OuterGlowEnabled, v => { obj.Shadow.OuterGlowEnabled = v; CommitChange("Toggle glow"); CanvasControl.InvalidateCanvas(); });
        AddColorButton("Color", obj.Shadow.Color, c => { obj.Shadow.Color = c; CommitChange("Shadow color"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Blur", 0, 60, obj.Shadow.BlurRadius, " px", v => { obj.Shadow.BlurRadius = v; CommitPreview("Shadow blur", "shb"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.5);
        AddSlider("Spread", 0, 24, obj.Shadow.Spread, " px", v => { obj.Shadow.Spread = v; CommitPreview("Shadow spread", "shsp"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.5);
        AddSlider("Offset X", -60, 60, obj.Shadow.OffsetX, " px", v => { obj.Shadow.OffsetX = v; CommitPreview("Shadow X", "shx"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        AddSlider("Offset Y", -60, 60, obj.Shadow.OffsetY, " px", v => { obj.Shadow.OffsetY = v; CommitPreview("Shadow Y", "shy"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);

        BeginSection("Inner shadow", expanded: obj.InnerShadow.Enabled);
        AddToggle("Enable inner shadow", obj.InnerShadow.Enabled, v => { obj.InnerShadow.Enabled = v; CommitChange("Inner shadow"); CanvasControl.InvalidateCanvas(); });
        AddColorButton("Color", obj.InnerShadow.Color, c => { obj.InnerShadow.Color = c; CommitChange("Inner color"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Blur", 0, 40, obj.InnerShadow.BlurRadius, " px", v => { obj.InnerShadow.BlurRadius = v; CommitPreview("Inner blur", "inb"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.5);
        AddSlider("Offset X", -30, 30, obj.InnerShadow.OffsetX, " px", v => { obj.InnerShadow.OffsetX = v; CommitPreview("Inner X", "inx"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        AddSlider("Offset Y", -30, 30, obj.InnerShadow.OffsetY, " px", v => { obj.InnerShadow.OffsetY = v; CommitPreview("Inner Y", "iny"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);

        BeginSection("Emboss & bevel", expanded: obj.Emboss.Enabled);
        AddToggle("Enable emboss", obj.Emboss.Enabled, v => { obj.Emboss.Enabled = v; CommitChange("Toggle emboss"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Light angle", 0, 360, obj.Emboss.LightAngleDegrees, "°", v => { obj.Emboss.LightAngleDegrees = v; CommitPreview("Emboss angle", "ea"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        AddSlider("Intensity", 0.1f, 2f, obj.Emboss.Intensity, "", v => { obj.Emboss.Intensity = v; CommitPreview("Emboss intensity", "ei"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.05);
        AddSlider("Ambient", 0.05f, 1.5f, obj.Emboss.Ambient, "", v => { obj.Emboss.Ambient = v; CommitPreview("Emboss ambient", "eam"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.05);
        AddSlider("Specular hardness", 0.1f, 1f, obj.Emboss.SpecularHardness, "", v => { obj.Emboss.SpecularHardness = v; CommitPreview("Emboss spec", "esp"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.05);
        AddSlider("Bevel", 0.1f, 1f, obj.Emboss.Bevel, "", v => { obj.Emboss.Bevel = v; CommitPreview("Emboss bevel", "eb"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.05);
        AddToggle("Include stroke", obj.Emboss.IncludeStroke, v => { obj.Emboss.IncludeStroke = v; CommitChange("Emboss stroke"); CanvasControl.InvalidateCanvas(); });

        BeginSection("3D extrusion", expanded: obj.ThreeD.Enabled);
        var td = obj.ThreeD;
        AddToggle("Enable 3D", td.Enabled, v => { td.Enabled = v; CommitChange("Toggle 3D"); CanvasControl.InvalidateCanvas(); });
        AddEnumCombo("Projection", td.ViewType, v => { td.ViewType = v; CommitChange("3D mode"); CanvasControl.InvalidateCanvas(); });
        AddSlider("Depth", 1, 80, td.Depth, "", v => { td.Depth = v; CommitPreview("3D depth", "3dd"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        AddSlider("Quality", 8, 48, td.Quality, "", v => { td.Quality = (int)v; CommitPreview("3D quality", "3dq"); CanvasControl.InvalidateCanvas(interactive: true); }, 2);
        AddSlider("Direction", 0, 360, td.ObliqueAngleDegrees, "°", v => { td.ObliqueAngleDegrees = v; CommitPreview("3D angle", "3da"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        AddSlider("Darken", 0.1f, 0.9f, td.Darken, "", v => { td.Darken = v; CommitPreview("3D darken", "3dk"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.02);
        AddSlider("Tilt X", -60, 60, td.RotationX, "°", v => { td.RotationX = v; CommitPreview("3D rot X", "3drx"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        AddSlider("Tilt Y", -60, 60, td.RotationY, "°", v => { td.RotationY = v; CommitPreview("3D rot Y", "3dry"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        AddEnumCombo("Depth material", td.DepthFillMode, v => { td.DepthFillMode = v; CommitChange("3D fill mode"); RebuildInspector(force: true); CanvasControl.InvalidateCanvas(); });
        if (td.DepthFillMode != ThreeDFillMode.AutoDarken)
            AddBrushRow("Side fill", td.DepthFill, b => { td.DepthFill = b; CommitChange("3D side fill"); CanvasControl.InvalidateCanvas(); });
        AddToggle("Include stroke", td.IncludeStroke, v => { td.IncludeStroke = v; CommitChange("3D stroke"); CanvasControl.InvalidateCanvas(); });
        AddToggle("Lighting", td.LightingEnabled, v => { td.LightingEnabled = v; CommitChange("3D light"); CanvasControl.InvalidateCanvas(); });
        if (td.LightingEnabled)
        {
            AddSlider("Light angle", 0, 360, td.LightAngleDegrees, "°", v => { td.LightAngleDegrees = v; CommitPreview("3D light angle", "3dla"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
            AddSlider("Light intensity", 0.1f, 1.5f, td.LightIntensity, "", v => { td.LightIntensity = v; CommitPreview("3D intensity", "3dli"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.05);
            AddSlider("Light shadow", 0f, 1f, td.LightShadow, "", v => { td.LightShadow = v; CommitPreview("3D light shadow", "3dls"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.05);
        }
        AddToggle("Ground shadow", td.GroundShadowEnabled, v => { td.GroundShadowEnabled = v; CommitChange("3D ground shadow"); RebuildInspector(force: true); CanvasControl.InvalidateCanvas(); });
        if (td.GroundShadowEnabled)
        {
            AddColorButton("Ground color", td.GroundShadowColor, c => { td.GroundShadowColor = c; CommitChange("3D gs color"); CanvasControl.InvalidateCanvas(); });
            AddSlider("Ground blur", 0, 60, td.GroundShadowBlur, " px", v => { td.GroundShadowBlur = v; CommitPreview("3D gs blur", "3dgb"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
            AddSlider("Ground expand", -30, 80, td.GroundShadowExpand, " px", v => { td.GroundShadowExpand = v; CommitPreview("3D gs expand", "3dge"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
            AddSlider("Ground opacity", 0.05f, 1f, td.GroundShadowOpacity, "", v => { td.GroundShadowOpacity = v; CommitPreview("3D gs opacity", "3dgo"); CanvasControl.InvalidateCanvas(interactive: true); }, 0.05);
            AddSlider("Ground offset Y", -30, 80, td.GroundShadowOffsetY, " px", v => { td.GroundShadowOffsetY = v; CommitPreview("3D gs Y", "3dgy"); CanvasControl.InvalidateCanvas(interactive: true); }, 1);
        }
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
        bool ready = false;
        s.Loaded += (_, _) => ready = true;
        s.ValueChanged += (_, e) =>
        {
            if (!ready && Math.Abs(e.NewValue - Math.Clamp(value, min, max)) < 0.0001) return;
            val.Text = $"{e.NewValue:0.##}{unit}";
            onChanged((float)e.NewValue);
        };
        s.PointerCaptureLost += (_, _) => FlushPendingHistory();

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
            if (combo.SelectedIndex >= 0 && !EqualityComparer<T>.Default.Equals(values[combo.SelectedIndex], current))
            {
                current = values[combo.SelectedIndex];
                onChanged(current);
            }
        };
        AddControl(combo);
    }

    private void AddColorButton(string label, ColorRgba current, Action<ColorRgba> onPicked)
    {
        var row = new Grid { ColumnSpacing = 4 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock
        {
            Text = label,
            Style = (Style)Application.Current.Resources["BodyTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center
        });

        var swatchCol = current.Clone();
        var btn = new Button
        {
            Height = 28,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(EditorDialogs.ToWinUIColor(swatchCol)),
            CornerRadius = new CornerRadius(4)
        };
        ToolTipService.SetToolTip(btn, "Live color picker");

        void StartEye() => StartTargetedEyedropper(label, sampled =>
        {
            swatchCol = sampled.Clone();
            btn.Background = new SolidColorBrush(EditorDialogs.ToWinUIColor(sampled));
            onPicked(sampled);
        });

        btn.Click += (_, _) =>
        {
            var flyout = EditorDialogs.BuildLiveColorPickerFlyout(
                RootGrid.XamlRoot,
                swatchCol,
                live =>
                {
                    swatchCol = live.Clone();
                    btn.Background = new SolidColorBrush(EditorDialogs.ToWinUIColor(live));
                    onPicked(live);
                    CanvasControl.InvalidateCanvas(interactive: true);
                },
                committed =>
                {
                    onPicked(committed);
                    FlushPendingHistory();
                    CanvasControl.InvalidateCanvas();
                },
                StartEye);
            flyout.ShowAt(btn);
        };

        var eyeBtn = new Button
        {
            Width = 28, Height = 28, Padding = new Thickness(0),
            Content = new FontIcon { Glyph = "\uEF3C", FontSize = 12 }
        };
        ToolTipService.SetToolTip(eyeBtn, $"Pick {label} from canvas");
        eyeBtn.Click += (_, _) => StartEye();

        Grid.SetColumn(btn, 1);
        Grid.SetColumn(eyeBtn, 2);
        row.Children.Add(btn);
        row.Children.Add(eyeBtn);
        AddControl(row);
    }

    private void AddBrushRow(string label, BrushDefinition current, Action<BrushDefinition> onPicked)
    {
        var row = new Grid { ColumnSpacing = 4 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        row.Children.Add(new TextBlock
        {
            Text = label,
            Style = (Style)Application.Current.Resources["BodyTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center
        });

        var solidCol = current.SolidColor.Clone();
        var colBtn = new Button
        {
            Height = 28,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(EditorDialogs.ToWinUIColor(solidCol)),
            CornerRadius = new CornerRadius(4)
        };
        ToolTipService.SetToolTip(colBtn, "Live solid color picker");

        void StartEye() => StartTargetedEyedropper(label, sampled =>
        {
            solidCol = sampled.Clone();
            colBtn.Background = new SolidColorBrush(EditorDialogs.ToWinUIColor(sampled));
            onPicked(BrushDefinition.Solid(sampled));
        });

        colBtn.Click += (_, _) =>
        {
            var flyout = EditorDialogs.BuildLiveColorPickerFlyout(
                RootGrid.XamlRoot,
                solidCol,
                live =>
                {
                    solidCol = live.Clone();
                    colBtn.Background = new SolidColorBrush(EditorDialogs.ToWinUIColor(live));
                    onPicked(BrushDefinition.Solid(live));
                    CanvasControl.InvalidateCanvas(interactive: true);
                },
                committed =>
                {
                    onPicked(BrushDefinition.Solid(committed));
                    FlushPendingHistory();
                    CanvasControl.InvalidateCanvas();
                },
                StartEye);
            flyout.ShowAt(colBtn);
        };

        var eyeBtn = new Button
        {
            Width = 28, Height = 28, Padding = new Thickness(0),
            Content = new FontIcon { Glyph = "\uEF3C", FontSize = 12 }
        };
        ToolTipService.SetToolTip(eyeBtn, $"Pick {label} from canvas");
        eyeBtn.Click += (_, _) => StartEye();

        var gradBtn = new Button { Content = "Grad", Padding = new Thickness(8, 4, 8, 4) };
        ToolTipService.SetToolTip(gradBtn, "Edit linear / radial / sweep gradient");
        gradBtn.Click += async (_, _) =>
        {
            var picked = await EditorDialogs.ShowGradientBuilderAsync(
                RootGrid.XamlRoot,
                current,
                label,
                liveBrush =>
                {
                    onPicked(liveBrush);
                    CanvasControl.InvalidateCanvas(interactive: true);
                });
            if (picked != null)
            {
                onPicked(picked);
                CanvasControl.InvalidateCanvas();
            }
        };

        Grid.SetColumn(colBtn, 1);
        Grid.SetColumn(eyeBtn, 2);
        Grid.SetColumn(gradBtn, 3);
        row.Children.Add(colBtn);
        row.Children.Add(eyeBtn);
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
