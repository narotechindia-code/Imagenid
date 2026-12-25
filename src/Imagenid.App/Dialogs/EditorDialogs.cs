using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Imagenid.App.Services;
using Imagenid.Core.Assets;
using Imagenid.Core.BackgroundRemoval;
using Imagenid.Core.Export;
using Imagenid.Core.Model;
using Imagenid.Core.Rendering;
using Imagenid.Core.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SkiaSharp;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;

namespace Imagenid.App.Dialogs;

public static class EditorDialogs
{
    public static Color ToWinUIColor(ColorRgba c) => Color.FromArgb(c.A, c.R, c.G, c.B);
    public static ColorRgba ToRgba(Color c) => new(c.R, c.G, c.B, c.A);

    public static async Task<ColorRgba?> ShowColorPickerAsync(XamlRoot xamlRoot, ColorRgba initial, string title = "Pick Color")
    {
        var picker = new ColorPicker
        {
            Color = ToWinUIColor(initial),
            IsAlphaEnabled = true,
            IsAlphaTextInputVisible = true,
            IsColorPreviewVisible = true,
            IsHexInputVisible = true,
            IsMoreButtonVisible = true,
            ColorSpectrumShape = ColorSpectrumShape.Box
        };

        var swatches = new WrapPanelFallback();
        string[] quick = ["#FFFFFF", "#000000", "#EF4444", "#F97316", "#F59E0B", "#10B981", "#06B6D4", "#3B82F6", "#6366F1", "#A855F7", "#EC4899", "#64748B"];
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var hex in quick)
        {
            var c = ColorRgba.FromHex(hex);
            var btn = new Button
            {
                Width = 24, Height = 24, Padding = new Thickness(0),
                Background = new SolidColorBrush(ToWinUIColor(c)),
                CornerRadius = new CornerRadius(4)
            };
            btn.Click += (_, _) => picker.Color = ToWinUIColor(c);
            row.Children.Add(btn);
        }

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(picker);
        panel.Children.Add(row);

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = title,
            Content = panel,
            PrimaryButtonText = "Apply",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        return await dlg.ShowAsync() == ContentDialogResult.Primary ? ToRgba(picker.Color) : null;
    }

    public static async Task<BrushDefinition?> ShowGradientBuilderAsync(XamlRoot xamlRoot, BrushDefinition current, string title = "Fill & Gradient Editor")
    {
        var working = current.Clone();
        if (working.Kind == BrushKind.Solid)
        {
            working.Kind = BrushKind.LinearGradient;
            working.Stops = [new(0f, working.SolidColor.Clone()), new(1f, working.SolidColor.Darken(0.45f))];
        }

        var previewImg = new Image { Height = 96, Stretch = Stretch.Fill };
        var previewBorder = new Border
        {
            Height = 96,
            CornerRadius = new CornerRadius(6),
            Child = previewImg,
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255))
        };

        var kindCombo = new ComboBox { Header = "Fill Mode", HorizontalAlignment = HorizontalAlignment.Stretch };
        kindCombo.Items.Add("Linear Gradient");
        kindCombo.Items.Add("Radial Gradient");
        kindCombo.Items.Add("Solid Color");
        kindCombo.SelectedIndex = working.Kind switch
        {
            BrushKind.RadialGradient => 1,
            BrushKind.Solid => 2,
            _ => 0
        };

        var angleSlider = new Slider { Header = "Angle (°)", Minimum = 0, Maximum = 360, Value = working.GradientAngleDegrees };
        var radiusSlider = new Slider { Header = "Radial Radius", Minimum = 0.2, Maximum = 1.6, StepFrequency = 0.05, Value = working.RadialRadius };
        var stopsPanel = new StackPanel { Spacing = 6 };

        void RefreshPreview()
        {
            const int w = 380, h = 96;
            var bmp = new WriteableBitmap(w, h);
            var buf = new byte[w * h * 4];
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(buf, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul), handle.AddrOfPinnedObject(), w * 4);
                using var p = new SKPaint { IsAntialias = true };
                BrushShaderBuilder.ApplyBrush(p, working, SKRect.Create(0, 0, w, h), null);
                surface.Canvas.DrawRect(SKRect.Create(0, 0, w, h), p);
            }
            finally { handle.Free(); }
            using (var s = bmp.PixelBuffer.AsStream()) s.Write(buf, 0, buf.Length);
            previewImg.Source = bmp;
            angleSlider.Visibility = working.Kind == BrushKind.LinearGradient ? Visibility.Visible : Visibility.Collapsed;
            radiusSlider.Visibility = working.Kind == BrushKind.RadialGradient ? Visibility.Visible : Visibility.Collapsed;
        }

        void RebuildStops()
        {
            stopsPanel.Children.Clear();
            for (int i = 0; i < working.Stops.Count; i++)
            {
                int idx = i;
                var stop = working.Stops[idx];
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });

                var swatch = new Button
                {
                    Width = 32, Height = 26, Padding = new Thickness(0),
                    Background = new SolidColorBrush(ToWinUIColor(stop.Color)),
                    CornerRadius = new CornerRadius(4)
                };
                swatch.Click += async (_, _) =>
                {
                    var picked = await ShowColorPickerAsync(xamlRoot, stop.Color, $"Stop {idx + 1} Color");
                    if (picked != null)
                    {
                        stop.Color = picked;
                        swatch.Background = new SolidColorBrush(ToWinUIColor(picked));
                        RefreshPreview();
                    }
                };
                var pos = new Slider { Minimum = 0, Maximum = 1, StepFrequency = 0.01, Value = stop.Offset };
                pos.ValueChanged += (_, e) => { stop.Offset = (float)e.NewValue; RefreshPreview(); };
                var del = new Button { Content = "✕", Padding = new Thickness(4, 2, 4, 2), IsEnabled = working.Stops.Count > 2 };
                del.Click += (_, _) =>
                {
                    if (working.Stops.Count > 2)
                    {
                        working.Stops.RemoveAt(idx);
                        RebuildStops();
                        RefreshPreview();
                    }
                };
                Grid.SetColumn(swatch, 0);
                Grid.SetColumn(pos, 1);
                Grid.SetColumn(del, 2);
                row.Children.Add(swatch);
                row.Children.Add(pos);
                row.Children.Add(del);
                stopsPanel.Children.Add(row);
            }
        }

        kindCombo.SelectionChanged += (_, _) =>
        {
            working.Kind = kindCombo.SelectedIndex switch
            {
                1 => BrushKind.RadialGradient,
                2 => BrushKind.Solid,
                _ => BrushKind.LinearGradient
            };
            RefreshPreview();
        };
        angleSlider.ValueChanged += (_, e) => { working.GradientAngleDegrees = (float)e.NewValue; RefreshPreview(); };
        radiusSlider.ValueChanged += (_, e) => { working.RadialRadius = (float)e.NewValue; RefreshPreview(); };

        var addStopBtn = new Button { Content = "+ Add Stop", HorizontalAlignment = HorizontalAlignment.Left };
        addStopBtn.Click += (_, _) =>
        {
            working.Stops.Add(new Imagenid.Core.Model.GradientStop(0.5f, new ColorRgba(255, 255, 255)));
            RebuildStops();
            RefreshPreview();
        };

        var presetsCombo = new ComboBox { Header = "Presets", HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "Apply preset..." };
        foreach (var pr in BuiltInCatalog.Gradients) presetsCombo.Items.Add(pr.Name);
        presetsCombo.SelectionChanged += (_, _) =>
        {
            if (presetsCombo.SelectedIndex >= 0)
            {
                working = BuiltInCatalog.Gradients[presetsCombo.SelectedIndex].Brush.Clone();
                kindCombo.SelectedIndex = working.Kind == BrushKind.RadialGradient ? 1 : 0;
                angleSlider.Value = working.GradientAngleDegrees;
                radiusSlider.Value = working.RadialRadius;
                RebuildStops();
                RefreshPreview();
            }
        };

        RebuildStops();
        RefreshPreview();

        var root = new StackPanel { Spacing = 10, MinWidth = 400 };
        root.Children.Add(previewBorder);
        root.Children.Add(kindCombo);
        root.Children.Add(presetsCombo);
        root.Children.Add(angleSlider);
        root.Children.Add(radiusSlider);
        root.Children.Add(new TextBlock { Text = "Color Stops", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        root.Children.Add(stopsPanel);
        root.Children.Add(addStopBtn);

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = title,
            Content = new ScrollViewer { Content = root, MaxHeight = 480 },
            PrimaryButtonText = "Apply",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        return await dlg.ShowAsync() == ContentDialogResult.Primary ? working : null;
    }

    public static async Task<(int Width, int Height, string Title, bool Transparent)?> ShowCanvasSizeDialogAsync(
        XamlRoot xamlRoot, int currentW, int currentH, string currentTitle, bool isNewProject)
    {
        var titleBox = new TextBox { Header = "Project Title", Text = currentTitle };
        var presetCombo = new ComboBox { Header = "Size Preset", HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "Choose preset..." };
        foreach (var p in BuiltInCatalog.CanvasSizes)
            presetCombo.Items.Add($"{p.Name} — {p.Width} × {p.Height}");

        var wBox = new NumberBox { Header = "Width (px)", Value = currentW, Minimum = 64, Maximum = 8192, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var hBox = new NumberBox { Header = "Height (px)", Value = currentH, Minimum = 64, Maximum = 8192, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var lockRatio = new CheckBox { Content = "Lock aspect ratio", IsChecked = false };
        var transparentCheck = new CheckBox { Content = "Transparent background", IsChecked = false, Visibility = isNewProject ? Visibility.Visible : Visibility.Collapsed };
        double ratio = (double)currentW / Math.Max(1, currentH);
        bool updating = false;

        presetCombo.SelectionChanged += (_, _) =>
        {
            if (presetCombo.SelectedIndex >= 0)
            {
                updating = true;
                var pr = BuiltInCatalog.CanvasSizes[presetCombo.SelectedIndex];
                wBox.Value = pr.Width;
                hBox.Value = pr.Height;
                ratio = (double)pr.Width / pr.Height;
                updating = false;
            }
        };
        wBox.ValueChanged += (_, _) =>
        {
            if (!updating && lockRatio.IsChecked == true && !double.IsNaN(wBox.Value))
            {
                updating = true;
                hBox.Value = Math.Clamp(Math.Round(wBox.Value / ratio), 64, 8192);
                updating = false;
            }
        };
        hBox.ValueChanged += (_, _) =>
        {
            if (!updating && lockRatio.IsChecked == true && !double.IsNaN(hBox.Value))
            {
                updating = true;
                wBox.Value = Math.Clamp(Math.Round(hBox.Value * ratio), 64, 8192);
                updating = false;
            }
        };

        var dims = new Grid { ColumnSpacing = 12 };
        dims.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dims.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(wBox, 0);
        Grid.SetColumn(hBox, 1);
        dims.Children.Add(wBox);
        dims.Children.Add(hBox);

        var panel = new StackPanel { Spacing = 10, MinWidth = 380 };
        if (isNewProject) panel.Children.Add(titleBox);
        panel.Children.Add(presetCombo);
        panel.Children.Add(dims);
        panel.Children.Add(lockRatio);
        panel.Children.Add(transparentCheck);

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = isNewProject ? "New Project" : "Resize Canvas",
            Content = panel,
            PrimaryButtonText = isNewProject ? "Create" : "Resize",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return null;
        return ((int)Math.Clamp(wBox.Value, 64, 8192), (int)Math.Clamp(hBox.Value, 64, 8192), titleBox.Text.Trim(), transparentCheck.IsChecked == true);
    }

    public static async Task ShowExportDialogAsync(XamlRoot xamlRoot, Window window, ProjectDocument doc)
    {
        var previewImg = new Image { MaxHeight = 190, Stretch = Stretch.Uniform };
        var previewBorder = new Border
        {
            Height = 200,
            Background = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)),
            CornerRadius = new CornerRadius(6),
            Child = previewImg
        };

        var fmtCombo = new ComboBox { Header = "Format", HorizontalAlignment = HorizontalAlignment.Stretch };
        fmtCombo.Items.Add("PNG (Lossless, Transparency)");
        fmtCombo.Items.Add("JPEG (Smaller file)");
        fmtCombo.Items.Add("WebP (Modern, High Quality)");
        fmtCombo.SelectedIndex = 0;

        var scaleCombo = new ComboBox { Header = "Export Scale", HorizontalAlignment = HorizontalAlignment.Stretch };
        scaleCombo.Items.Add($"1× ({doc.Width} × {doc.Height})");
        scaleCombo.Items.Add($"1.5× ({(int)(doc.Width * 1.5)} × {(int)(doc.Height * 1.5)})");
        scaleCombo.Items.Add($"2× ({doc.Width * 2} × {doc.Height * 2})");
        scaleCombo.Items.Add($"4× ({doc.Width * 4} × {doc.Height * 4})");
        scaleCombo.SelectedIndex = 0;

        var wBox = new NumberBox { Header = "Width", Value = doc.Width, Minimum = 64, Maximum = 12000 };
        var hBox = new NumberBox { Header = "Height", Value = doc.Height, Minimum = 64, Maximum = 12000 };
        var qualitySlider = new Slider { Header = "Quality (JPEG / WebP)", Minimum = 10, Maximum = 100, Value = 95 };
        var alphaCheck = new CheckBox { Content = "Transparent background (PNG / WebP)", IsChecked = doc.Background.IsTransparent };
        var infoText = new TextBlock { FontSize = 12, Opacity = 0.8 };

        ExportOptions BuildOpts() => new()
        {
            Format = fmtCombo.SelectedIndex switch { 1 => ExportImageFormat.Jpeg, 2 => ExportImageFormat.WebP, _ => ExportImageFormat.Png },
            Width = (int)Math.Clamp(wBox.Value, 64, 12000),
            Height = (int)Math.Clamp(hBox.Value, 64, 12000),
            Quality = (int)qualitySlider.Value,
            TransparentBackground = alphaCheck.IsChecked == true && fmtCombo.SelectedIndex != 1
        };

        void UpdatePreview()
        {
            var opts = BuildOpts();
            alphaCheck.IsEnabled = opts.Format != ExportImageFormat.Jpeg;
            qualitySlider.IsEnabled = opts.Format != ExportImageFormat.Png;
            var thumbBytes = ProjectExporter.RenderToBytes(doc, new ExportOptions
            {
                Format = ExportImageFormat.Png,
                Width = Math.Min(380, opts.Width),
                Height = Math.Min(200, Math.Max(60, (int)Math.Round(Math.Min(380, opts.Width) * ((double)opts.Height / Math.Max(1, opts.Width))))),
                TransparentBackground = opts.TransparentBackground
            });
            var bmp = new BitmapImage();
            using (var ms = new MemoryStream(thumbBytes))
                bmp.SetSource(ms.AsRandomAccessStream());
            previewImg.Source = bmp;
            infoText.Text = $"Output: {opts.Width} × {opts.Height} px • {opts.Format.ToString().ToUpperInvariant()}";
        }

        scaleCombo.SelectionChanged += (_, _) =>
        {
            double s = scaleCombo.SelectedIndex switch { 1 => 1.5, 2 => 2.0, 3 => 4.0, _ => 1.0 };
            wBox.Value = Math.Round(doc.Width * s);
            hBox.Value = Math.Round(doc.Height * s);
            UpdatePreview();
        };
        fmtCombo.SelectionChanged += (_, _) => UpdatePreview();
        alphaCheck.Click += (_, _) => UpdatePreview();
        qualitySlider.ValueChanged += (_, _) => UpdatePreview();

        UpdatePreview();

        var dims = new Grid { ColumnSpacing = 12 };
        dims.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dims.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(wBox, 0);
        Grid.SetColumn(hBox, 1);
        dims.Children.Add(wBox);
        dims.Children.Add(hBox);

        var root = new StackPanel { Spacing = 10, MinWidth = 440 };
        root.Children.Add(previewBorder);
        root.Children.Add(fmtCombo);
        root.Children.Add(scaleCombo);
        root.Children.Add(dims);
        root.Children.Add(qualitySlider);
        root.Children.Add(alphaCheck);
        root.Children.Add(infoText);

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Export Image",
            Content = root,
            PrimaryButtonText = "Export...",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
        var finalOpts = BuildOpts();

        var (filter, defExt) = finalOpts.Format switch
        {
            ExportImageFormat.Jpeg => ("JPEG Image (*.jpg;*.jpeg)|*.jpg;*.jpeg|All Files|*.*", "jpg"),
            ExportImageFormat.WebP => ("WebP Image (*.webp)|*.webp|All Files|*.*", "webp"),
            _ => ("PNG Image (*.png)|*.png|All Files|*.*", "png")
        };
        var suggested = string.IsNullOrWhiteSpace(doc.Metadata.Title) ? "imagenid-export" : doc.Metadata.Title;
        var savePath = NativeFileDialogs.SaveFile(WindowNative.GetWindowHandle(window), "Export Image", filter, suggested, defExt);
        if (string.IsNullOrEmpty(savePath)) return;

        ProjectExporter.ExportToFile(doc, finalOpts, savePath);
    }

    public static async Task<bool> ShowBackgroundRemovalDialogAsync(XamlRoot xamlRoot, ProjectDocument doc, ImageObject img)
    {
        if (string.IsNullOrEmpty(img.AssetId) || !doc.Assets.TryGetValue(img.AssetId, out var rawAsset))
            return false;

        using var sourceBmp = SKBitmap.Decode(rawAsset.Data);
        if (sourceBmp == null) return false;

        var workingChroma = new ChromaKeySettings
        {
            Enabled = img.ChromaKey.Enabled,
            TargetColor = img.ChromaKey.TargetColor.Clone(),
            Tolerance = img.ChromaKey.Tolerance,
            SmoothEdge = img.ChromaKey.SmoothEdge,
            SpillSuppression = img.ChromaKey.SpillSuppression
        };

        SKBitmap maskBmp;
        if (!string.IsNullOrEmpty(img.EraseMaskAssetId) && doc.Assets.TryGetValue(img.EraseMaskAssetId, out var existingMask))
            maskBmp = SKBitmap.Decode(existingMask.Data) ?? BackgroundRemover.CreateOpaqueMask(sourceBmp.Width, sourceBmp.Height);
        else
            maskBmp = BackgroundRemover.CreateOpaqueMask(sourceBmp.Width, sourceBmp.Height);

        var previewImage = new Image { Stretch = Stretch.Uniform, MaxHeight = 340, MaxWidth = 520 };
        var previewHost = new Border
        {
            Width = 520, Height = 340,
            Background = new SolidColorBrush(Color.FromArgb(255, 38, 41, 48)),
            CornerRadius = new CornerRadius(6),
            Child = previewImage
        };

        var chromaToggle = new ToggleSwitch { Header = "Remove Color (Chroma Key)", IsOn = workingChroma.Enabled };
        var pickColorBtn = new Button { Content = "Pick Key Color" };
        var tolSlider = new Slider { Header = "Tolerance", Minimum = 0, Maximum = 100, Value = workingChroma.Tolerance };
        var smoothSlider = new Slider { Header = "Edge Smooth", Minimum = 0, Maximum = 100, Value = workingChroma.SmoothEdge };
        var spillCheck = new CheckBox { Content = "Color spill suppression", IsChecked = workingChroma.SpillSuppression };

        var modeCombo = new ComboBox { Header = "Manual Brush Tool", HorizontalAlignment = HorizontalAlignment.Stretch };
        modeCombo.Items.Add("Erase Brush");
        modeCombo.Items.Add("Restore Brush");
        modeCombo.Items.Add("Eyedropper (Click to pick key color)");
        modeCombo.SelectedIndex = 0;

        var brushSize = new Slider { Header = "Brush Radius", Minimum = 4, Maximum = 120, Value = 28 };
        var featherSlider = new Slider { Header = "Feather", Minimum = 0, Maximum = 1, StepFrequency = 0.05, Value = 0.25 };
        var resetMaskBtn = new Button { Content = "Reset Mask" };

        void Refresh()
        {
            using var keyed = workingChroma.Enabled ? BackgroundRemover.ApplyChromaKey(sourceBmp, workingChroma) : sourceBmp.Copy();
            using var final = BackgroundRemover.ApplyMask(keyed, maskBmp);

            // Render over checkerboard preview
            const int pw = 520, ph = 340;
            var wb = new WriteableBitmap(pw, ph);
            var buf = new byte[pw * ph * 4];
            var h = System.Runtime.InteropServices.GCHandle.Alloc(buf, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                using var s = SKSurface.Create(new SKImageInfo(pw, ph, SKColorType.Bgra8888, SKAlphaType.Premul), h.AddrOfPinnedObject(), pw * 4);
                var c = s.Canvas;
                using var l = new SKPaint { Color = new SKColor(225, 229, 236) };
                using var d = new SKPaint { Color = new SKColor(190, 196, 206) };
                c.Clear(new SKColor(40, 44, 52));
                float scale = Math.Min((float)pw / final.Width, (float)ph / final.Height);
                float dw = final.Width * scale, dh = final.Height * scale;
                float dx = (pw - dw) * 0.5f, dy = (ph - dh) * 0.5f;
                var rect = SKRect.Create(dx, dy, dw, dh);
                c.Save();
                c.ClipRect(rect);
                for (float y = dy; y < dy + dh; y += 14)
                    for (float x = dx; x < dx + dw; x += 14)
                        c.DrawRect(SKRect.Create(x, y, 14, 14), (((int)((x - dx) / 14) + (int)((y - dy) / 14)) % 2 == 0) ? l : d);
                c.DrawBitmap(final, rect);
                c.Restore();
            }
            finally { h.Free(); }
            using (var st = wb.PixelBuffer.AsStream()) st.Write(buf, 0, buf.Length);
            previewImage.Source = wb;
        }

        bool painting = false;
        float lastMx = 0, lastMy = 0;

        (float Mx, float My, bool Inside) MapToMask(PointerRoutedEventArgs e)
        {
            var pt = e.GetCurrentPoint(previewHost).Position;
            float scale = Math.Min(520f / sourceBmp.Width, 340f / sourceBmp.Height);
            float dw = sourceBmp.Width * scale, dh = sourceBmp.Height * scale;
            float dx = (520f - dw) * 0.5f, dy = (340f - dh) * 0.5f;
            float mx = ((float)pt.X - dx) / scale;
            float my = ((float)pt.Y - dy) / scale;
            bool inside = mx >= 0 && my >= 0 && mx < sourceBmp.Width && my < sourceBmp.Height;
            return (Math.Clamp(mx, 0, sourceBmp.Width - 1), Math.Clamp(my, 0, sourceBmp.Height - 1), inside);
        }

        previewHost.PointerPressed += (_, e) =>
        {
            var (mx, my, inside) = MapToMask(e);
            if (!inside) return;
            if (modeCombo.SelectedIndex == 2)
            {
                var c = sourceBmp.GetPixel((int)mx, (int)my);
                workingChroma.TargetColor = ColorRgba.FromSKColor(c);
                workingChroma.Enabled = true;
                chromaToggle.IsOn = true;
                pickColorBtn.Background = new SolidColorBrush(ToWinUIColor(workingChroma.TargetColor));
                Refresh();
                return;
            }
            painting = true;
            lastMx = mx; lastMy = my;
            BackgroundRemover.PaintMaskStroke(maskBmp, mx, my, mx, my, (float)brushSize.Value, (float)featherSlider.Value, modeCombo.SelectedIndex == 0);
            Refresh();
        };
        previewHost.PointerMoved += (_, e) =>
        {
            if (!painting) return;
            var (mx, my, _) = MapToMask(e);
            BackgroundRemover.PaintMaskStroke(maskBmp, lastMx, lastMy, mx, my, (float)brushSize.Value, (float)featherSlider.Value, modeCombo.SelectedIndex == 0);
            lastMx = mx; lastMy = my;
            Refresh();
        };
        previewHost.PointerReleased += (_, _) => painting = false;

        chromaToggle.Toggled += (_, _) => { workingChroma.Enabled = chromaToggle.IsOn; Refresh(); };
        tolSlider.ValueChanged += (_, e) => { workingChroma.Tolerance = (float)e.NewValue; Refresh(); };
        smoothSlider.ValueChanged += (_, e) => { workingChroma.SmoothEdge = (float)e.NewValue; Refresh(); };
        spillCheck.Click += (_, _) => { workingChroma.SpillSuppression = spillCheck.IsChecked == true; Refresh(); };
        pickColorBtn.Click += async (_, _) =>
        {
            var picked = await ShowColorPickerAsync(xamlRoot, workingChroma.TargetColor, "Chroma Key Color");
            if (picked != null)
            {
                workingChroma.TargetColor = picked;
                workingChroma.Enabled = true;
                chromaToggle.IsOn = true;
                Refresh();
            }
        };
        resetMaskBtn.Click += (_, _) =>
        {
            maskBmp.Dispose();
            maskBmp = BackgroundRemover.CreateOpaqueMask(sourceBmp.Width, sourceBmp.Height);
            Refresh();
        };

        Refresh();

        var controls = new StackPanel { Spacing = 8, Width = 240 };
        controls.Children.Add(chromaToggle);
        controls.Children.Add(pickColorBtn);
        controls.Children.Add(tolSlider);
        controls.Children.Add(smoothSlider);
        controls.Children.Add(spillCheck);
        controls.Children.Add(new MenuFlyoutSeparator());
        controls.Children.Add(modeCombo);
        controls.Children.Add(brushSize);
        controls.Children.Add(featherSlider);
        controls.Children.Add(resetMaskBtn);

        var body = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        body.Children.Add(previewHost);
        body.Children.Add(controls);

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Remove Background & Eraser",
            Content = body,
            PrimaryButtonText = "Apply",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        var result = await dlg.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            img.ChromaKey = workingChroma;
            var maskBytes = BackgroundRemover.EncodeMaskPng(maskBmp);
            img.EraseMaskAssetId = doc.AddAsset(maskBytes, ".png");
            maskBmp.Dispose();
            return true;
        }
        maskBmp.Dispose();
        return false;
    }

    public static async Task<(StickerDefinition? Sticker, string? Emoji)?> ShowStickerPickerAsync(XamlRoot xamlRoot)
    {
        StickerDefinition? selectedSticker = null;
        string? selectedEmoji = null;

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Stickers & Emoji",
            CloseButtonText = "Cancel"
        };

        var pivot = new Pivot { Width = 460, Height = 320 };

        var stickerGrid = new GridView { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true };
        foreach (var s in BuiltInCatalog.Stickers)
        {
            var card = new StackPanel { Width = 96, Spacing = 4, Padding = new Thickness(6) };
            var tb = new TextBlock { Text = s.Name, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            var cat = new TextBlock { Text = s.Category, FontSize = 10, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Center };
            card.Children.Add(tb);
            card.Children.Add(cat);
            var b = new Button { Content = card, Tag = s, Width = 102, Height = 64, Margin = new Thickness(3) };
            b.Click += (_, _) => { selectedSticker = s; dlg.Hide(); };
            stickerGrid.Items.Add(b);
        }
        pivot.Items.Add(new PivotItem { Header = "Vector Stickers", Content = new ScrollViewer { Content = stickerGrid } });

        var emojiGrid = new GridView { SelectionMode = ListViewSelectionMode.None };
        foreach (var em in BuiltInCatalog.EmojiPalette)
        {
            var b = new Button { Content = new TextBlock { Text = em, FontSize = 26 }, Width = 54, Height = 54, Margin = new Thickness(3) };
            b.Click += (_, _) => { selectedEmoji = em; dlg.Hide(); };
            emojiGrid.Items.Add(b);
        }
        pivot.Items.Add(new PivotItem { Header = "Emoji", Content = new ScrollViewer { Content = emojiGrid } });

        dlg.Content = pivot;
        await dlg.ShowAsync();
        if (selectedSticker == null && selectedEmoji == null) return null;
        return (selectedSticker, selectedEmoji);
    }

    public static async Task<string?> ShowRecentProjectsDialogAsync(XamlRoot xamlRoot, LocalDatabase db)
    {
        var recents = db.GetRecentProjects(20);
        string? chosen = null;

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Recent Projects",
            CloseButtonText = "Close"
        };

        if (recents.Count == 0)
        {
            dlg.Content = new TextBlock { Text = "No recent projects yet. Save a project as .imagenid to see it here.", Opacity = 0.75 };
            await dlg.ShowAsync();
            return null;
        }

        var list = new StackPanel { Spacing = 6, MinWidth = 440 };
        foreach (var item in recents)
        {
            var btn = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 8, 10, 8) };
            var info = new StackPanel { Spacing = 2 };
            info.Children.Add(new TextBlock { Text = item.Title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            info.Children.Add(new TextBlock { Text = $"{item.Width}×{item.Height} • {item.FilePath}", FontSize = 11, Opacity = 0.7 });
            btn.Content = info;
            btn.Click += (_, _) => { chosen = item.FilePath; dlg.Hide(); };
            list.Children.Add(btn);
        }
        dlg.Content = new ScrollViewer { Content = list, MaxHeight = 360 };
        await dlg.ShowAsync();
        return chosen;
    }

    public static async Task ShowShortcutsDialogAsync(XamlRoot xamlRoot)
    {
        var text = """
            Ctrl + T             New Tab (Blank)
            Ctrl + W             Close Active Tab
            Ctrl + N             New Project Dialog
            Ctrl + O             Open Project (.imagenid)
            Ctrl + S             Save Project
            Ctrl + Shift + S     Save As...
            Ctrl + E             Export Image (PNG/JPEG/WebP)
            Ctrl + Z             Undo
            Ctrl + Y             Redo
            Ctrl + C / X / V     Copy / Cut / Paste (Objects & Images)
            Ctrl + D             Duplicate Selected Object
            Delete               Delete Selected Object
            Ctrl + A             Select All Layers
            Ctrl + G             Group Selected Layers
            Ctrl + Shift + G     Ungroup
            Ctrl + + / -         Zoom In / Out
            Ctrl + 0             Fit Canvas
            Ctrl + 1             Actual Size (100%)
            Space + Drag         Pan Canvas
            Arrow Keys           Nudge Selected (Shift = 10px)
            Right-Click Object   Custom Context Menu
            Double-Click Text    Quick Edit Text
            Click Active Tab     Rename Tab Inline
            Escape               Exit Perspective / Drawing / Deselect
            """;
        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Keyboard Shortcuts",
            Content = new TextBlock { Text = text, FontFamily = new FontFamily("Consolas"), FontSize = 12.5, LineHeight = 20 },
            CloseButtonText = "Close"
        };
        await dlg.ShowAsync();
    }

    public static async Task ShowAboutDialogAsync(XamlRoot xamlRoot, bool isPortable, string dataRoot)
    {
        var mode = isPortable ? "Portable Edition" : "Installed Edition";
        var panel = new StackPanel { Spacing = 8, MinWidth = 360 };
        panel.Children.Add(new TextBlock { Text = $"Imagenid v{UpdateService.CurrentVersion}", FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = "Developed by NaroTech Studio • Windows 11", Opacity = 0.85 });
        panel.Children.Add(new TextBlock { Text = $"Mode: {mode}", FontSize = 12 });
        panel.Children.Add(new TextBlock { Text = $"Data directory: {dataRoot}", FontSize = 11.5, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = "Built with native WinUI 3, Windows 11 Mica, SkiaSharp, HarfBuzz, Svg.Skia, and SQLite.", FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "About Imagenid",
            Content = panel,
            CloseButtonText = "Close"
        };
        await dlg.ShowAsync();
    }

    private sealed class WrapPanelFallback { }
}
