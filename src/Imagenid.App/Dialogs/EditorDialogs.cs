using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Imagenid.App.Services;
using Imagenid.Core.Assets;
using Imagenid.Core.BackgroundRemoval;
using Imagenid.Core.Export;
using Imagenid.Core.Layout;
using Imagenid.Core.Model;
using Imagenid.Core.Rendering;
using Imagenid.Core.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SkiaSharp;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.UI;
using WinRT.Interop;

namespace Imagenid.App.Dialogs;

public static class EditorDialogs
{
    public static Color ToWinUIColor(ColorRgba c) => Color.FromArgb(c.A, c.R, c.G, c.B);
    public static ColorRgba ToRgba(Color c) => new(c.R, c.G, c.B, c.A);

    public static async Task<ColorRgba?> ShowColorPickerAsync(
        XamlRoot xamlRoot,
        ColorRgba initial,
        string title = "Pick Color",
        Action<ColorRgba>? onPreview = null,
        Action? onEyedropper = null)
    {
        bool startEyedropper = false;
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

        string[] quick = ["#FFFFFF", "#000000", "#EF4444", "#F97316", "#F59E0B", "#10B981", "#06B6D4", "#3B82F6", "#6366F1", "#A855F7", "#EC4899", "#64748B"];
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var hex in quick)
        {
            var c = ColorRgba.FromHex(hex);
            var btn = new Button
            {
                Width = 22, Height = 22, Padding = new Thickness(0),
                Background = new SolidColorBrush(ToWinUIColor(c)),
                CornerRadius = new CornerRadius(4)
            };
            btn.Click += (_, _) => picker.Color = ToWinUIColor(c);
            row.Children.Add(btn);
        }

        // Recent colors from SQLite
        var recentRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var recents = App.Database.GetRecentColors(12);
        foreach (var hex in recents)
        {
            var c = ColorRgba.FromHex(hex);
            var btn = new Button
            {
                Width = 20, Height = 20, Padding = new Thickness(0),
                Background = new SolidColorBrush(ToWinUIColor(c)),
                CornerRadius = new CornerRadius(3)
            };
            ToolTipService.SetToolTip(btn, hex);
            btn.Click += (_, _) => picker.Color = ToWinUIColor(c);
            recentRow.Children.Add(btn);
        }

        // Harmonies + WCAG contrast badge
        var harmonyRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var contrastText = new TextBlock { FontSize = 11, Opacity = 0.8 };

        static double Luminance(Color c)
        {
            static double Lin(byte v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
            return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
        }
        static double Contrast(Color a, Color b)
        {
            double l1 = Luminance(a), l2 = Luminance(b);
            return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
        }
        void UpdateMeta(Color col)
        {
            double cw = Contrast(col, Color.FromArgb(255, 255, 255, 255));
            double cb = Contrast(col, Color.FromArgb(255, 0, 0, 0));
            string gradeW = cw >= 7 ? "AAA" : cw >= 4.5 ? "AA" : "Low";
            string gradeB = cb >= 7 ? "AAA" : cb >= 4.5 ? "AA" : "Low";
            contrastText.Text = $"WCAG vs White: {cw:0.0}:1 ({gradeW})  •  vs Black: {cb:0.0}:1 ({gradeB})";

            var sk = new SKColor(col.R, col.G, col.B);
            sk.ToHsl(out float h, out float s, out float l);
            harmonyRow.Children.Clear();
            (string Name, float Shift)[] shifts = [("Comp", 180), ("Ana-", -30), ("Ana+", 30), ("Tri1", 120), ("Tri2", 240)];
            foreach (var (name, shift) in shifts)
            {
                var hc = SKColor.FromHsl((h + shift + 360) % 360f, s, l);
                var b = new Button
                {
                    Width = 22, Height = 22, Padding = new Thickness(0),
                    Background = new SolidColorBrush(Color.FromArgb(255, hc.Red, hc.Green, hc.Blue)),
                    CornerRadius = new CornerRadius(11)
                };
                ToolTipService.SetToolTip(b, $"{name}: #{hc.Red:X2}{hc.Green:X2}{hc.Blue:X2}");
                b.Click += (_, _) => picker.Color = Color.FromArgb(col.A, hc.Red, hc.Green, hc.Blue);
                harmonyRow.Children.Add(b);
            }
        }
        picker.ColorChanged += (_, e) =>
        {
            UpdateMeta(e.NewColor);
            onPreview?.Invoke(ToRgba(e.NewColor));
        };
        UpdateMeta(picker.Color);

        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(picker);
        panel.Children.Add(row);
        if (recents.Count > 0)
        {
            panel.Children.Add(new TextBlock { Text = "Recent", FontSize = 11, Opacity = 0.7 });
            panel.Children.Add(recentRow);
        }
        panel.Children.Add(new TextBlock { Text = "Harmonies", FontSize = 11, Opacity = 0.7 });
        panel.Children.Add(harmonyRow);
        panel.Children.Add(contrastText);

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = title,
            Content = new ScrollViewer { Content = panel, MaxHeight = 560 },
            PrimaryButtonText = "Apply",
            SecondaryButtonText = onEyedropper != null ? "Eyedropper" : "",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        var result = await dlg.ShowAsync();
        if (result == ContentDialogResult.Secondary && onEyedropper != null)
        {
            onPreview?.Invoke(initial);
            startEyedropper = true;
            onEyedropper();
            return null;
        }
        if (result != ContentDialogResult.Primary)
        {
            if (!startEyedropper) onPreview?.Invoke(initial);
            return null;
        }
        var rgba = ToRgba(picker.Color);
        App.Database.AddRecentColor(rgba.ToHex(includeAlpha: false));
        return rgba;
    }

    public static Flyout BuildLiveColorPickerFlyout(
        XamlRoot xamlRoot,
        ColorRgba initial,
        Action<ColorRgba> onLiveChanged,
        Action<ColorRgba> onCommitted,
        Action? onEyedropper)
    {
        var flyout = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Left };
        var current = initial.Clone();
        var picker = new ColorPicker
        {
            Color = ToWinUIColor(initial),
            IsAlphaEnabled = true,
            IsAlphaTextInputVisible = true,
            IsColorPreviewVisible = true,
            IsHexInputVisible = true,
            IsMoreButtonVisible = false,
            ColorSpectrumShape = ColorSpectrumShape.Box
        };

        var quickRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        string[] quick = ["#FFFFFF", "#000000", "#EF4444", "#F59E0B", "#10B981", "#06B6D4", "#3B82F6", "#8B5CF6", "#EC4899"];
        foreach (var hex in quick)
        {
            var c = ColorRgba.FromHex(hex);
            var b = new Button
            {
                Width = 22, Height = 22, Padding = new Thickness(0), CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(ToWinUIColor(c))
            };
            b.Click += (_, _) => picker.Color = ToWinUIColor(c);
            quickRow.Children.Add(b);
        }

        var topActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (onEyedropper != null)
        {
            var eyeBtn = new Button
            {
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { new FontIcon { Glyph = "\uEF3C", FontSize = 12 }, new TextBlock { Text = "Pick from Canvas", FontSize = 11.5 } } },
                Padding = new Thickness(8, 3, 8, 3)
            };
            eyeBtn.Click += (_, _) => { flyout.Hide(); onEyedropper(); };
            topActions.Children.Add(eyeBtn);
        }
        var doneBtn = new Button { Content = "Done", Padding = new Thickness(12, 3, 12, 3), Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        doneBtn.Click += (_, _) => flyout.Hide();
        topActions.Children.Add(doneBtn);

        var recentsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        foreach (var hex in App.Database.GetRecentColors(10))
        {
            var c = ColorRgba.FromHex(hex);
            var b = new Button { Width = 20, Height = 20, Padding = new Thickness(0), CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(ToWinUIColor(c)) };
            ToolTipService.SetToolTip(b, hex);
            b.Click += (_, _) => picker.Color = ToWinUIColor(c);
            recentsRow.Children.Add(b);
        }

        picker.ColorChanged += (_, e) =>
        {
            current = ToRgba(e.NewColor);
            onLiveChanged(current);
        };

        var root = new StackPanel { Spacing = 6, MaxWidth = 300 };
        root.Children.Add(picker);
        root.Children.Add(quickRow);
        if (recentsRow.Children.Count > 0) root.Children.Add(recentsRow);
        root.Children.Add(topActions);

        flyout.Content = root;
        flyout.Closed += (_, _) =>
        {
            App.Database.AddRecentColor(current.ToHex(includeAlpha: false));
            onCommitted(current);
        };
        return flyout;
    }

    public static async Task<BrushDefinition?> ShowGradientBuilderAsync(
        XamlRoot xamlRoot,
        BrushDefinition current,
        string title = "Fill & Gradient Editor",
        Action<BrushDefinition>? onPreview = null)
    {
        var original = current.Clone();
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
        kindCombo.Items.Add("Sweep (Conic) Gradient");
        kindCombo.Items.Add("Solid Color");
        kindCombo.SelectedIndex = working.Kind switch
        {
            BrushKind.RadialGradient => 1,
            BrushKind.SweepGradient => 2,
            BrushKind.Solid => 3,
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
            angleSlider.Visibility = working.Kind is BrushKind.LinearGradient or BrushKind.SweepGradient ? Visibility.Visible : Visibility.Collapsed;
            radiusSlider.Visibility = working.Kind == BrushKind.RadialGradient ? Visibility.Visible : Visibility.Collapsed;
            onPreview?.Invoke(working.Clone());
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
                2 => BrushKind.SweepGradient,
                3 => BrushKind.Solid,
                _ => BrushKind.LinearGradient
            };
            RefreshPreview();
        };
        angleSlider.ValueChanged += (_, e) => { working.GradientAngleDegrees = (float)e.NewValue; RefreshPreview(); };
        radiusSlider.ValueChanged += (_, e) => { working.RadialRadius = (float)e.NewValue; RefreshPreview(); };

        var addStopBtn = new Button { Content = "+ Stop" };
        addStopBtn.Click += (_, _) =>
        {
            working.Stops.Add(new Imagenid.Core.Model.GradientStop(0.5f, new ColorRgba(255, 255, 255)));
            RebuildStops();
            RefreshPreview();
        };
        var revBtn = new Button { Content = "Reverse" };
        revBtn.Click += (_, _) =>
        {
            foreach (var st in working.Stops) st.Offset = 1f - st.Offset;
            working.Stops = working.Stops.OrderBy(s => s.Offset).ToList();
            RebuildStops();
            RefreshPreview();
        };
        var distBtn = new Button { Content = "Distribute" };
        distBtn.Click += (_, _) =>
        {
            if (working.Stops.Count < 2) return;
            for (int i = 0; i < working.Stops.Count; i++)
                working.Stops[i].Offset = (float)i / (working.Stops.Count - 1);
            RebuildStops();
            RefreshPreview();
        };
        var randBtn = new Button { Content = "Random" };
        randBtn.Click += (_, _) =>
        {
            var rng = new Random();
            float baseHue = (float)rng.NextDouble() * 360f;
            for (int i = 0; i < working.Stops.Count; i++)
            {
                var c = SKColor.FromHsl((baseHue + i * 58f) % 360f, 80f, 55f);
                working.Stops[i].Color = new ColorRgba(c.Red, c.Green, c.Blue, 255);
            }
            RebuildStops();
            RefreshPreview();
        };
        var saveGradBtn = new Button { Content = "Save Preset" };
        saveGradBtn.Click += (_, _) =>
        {
            var json = System.Text.Json.JsonSerializer.Serialize(working, DocumentJson.CompactOptions);
            App.Database.SaveCustomGradient(new CustomGradientItem(Guid.NewGuid().ToString("N")[..10], $"Custom {DateTime.Now:HH:mm:ss}", json, DateTime.UtcNow));
        };

        var stopActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        stopActions.Children.Add(addStopBtn);
        stopActions.Children.Add(revBtn);
        stopActions.Children.Add(distBtn);
        stopActions.Children.Add(randBtn);
        stopActions.Children.Add(saveGradBtn);

        var customGrads = App.Database.GetCustomGradients();
        var presetsCombo = new ComboBox { Header = "Presets", HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "Apply preset..." };
        foreach (var pr in BuiltInCatalog.Gradients) presetsCombo.Items.Add(pr.Name);
        foreach (var cg in customGrads) presetsCombo.Items.Add($"★ {cg.Name}");
        presetsCombo.SelectionChanged += (_, _) =>
        {
            int idx = presetsCombo.SelectedIndex;
            if (idx >= 0 && idx < BuiltInCatalog.Gradients.Count)
            {
                working = BuiltInCatalog.Gradients[idx].Brush.Clone();
            }
            else if (idx >= BuiltInCatalog.Gradients.Count)
            {
                var cg = customGrads[idx - BuiltInCatalog.Gradients.Count];
                var parsed = System.Text.Json.JsonSerializer.Deserialize<BrushDefinition>(cg.BrushJson, DocumentJson.CompactOptions);
                if (parsed != null) working = parsed;
            }
            kindCombo.SelectedIndex = working.Kind switch
            {
                BrushKind.RadialGradient => 1,
                BrushKind.SweepGradient => 2,
                BrushKind.Solid => 3,
                _ => 0
            };
            angleSlider.Value = working.GradientAngleDegrees;
            radiusSlider.Value = working.RadialRadius;
            RebuildStops();
            RefreshPreview();
        };

        RebuildStops();
        RefreshPreview();

        var root = new StackPanel { Spacing = 10, MinWidth = 420 };
        root.Children.Add(previewBorder);
        root.Children.Add(kindCombo);
        root.Children.Add(presetsCombo);
        root.Children.Add(angleSlider);
        root.Children.Add(radiusSlider);
        root.Children.Add(new TextBlock { Text = "Color Stops", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        root.Children.Add(stopsPanel);
        root.Children.Add(stopActions);

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = title,
            Content = new ScrollViewer { Content = root, MaxHeight = 480 },
            PrimaryButtonText = "Apply",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        if (await dlg.ShowAsync() == ContentDialogResult.Primary) return working;
        onPreview?.Invoke(original);
        return null;
    }

    public static async Task<(int Width, int Height, string Title, bool Transparent, bool MagicReflow)?> ShowCanvasSizeDialogAsync(
        XamlRoot xamlRoot, int currentW, int currentH, string currentTitle, bool isNewProject)
    {
        var titleBox = new TextBox { Header = "Project Title", Text = currentTitle };
        var presetCombo = new ComboBox { Header = "Size Preset", HorizontalAlignment = HorizontalAlignment.Stretch, PlaceholderText = "Choose preset..." };
        foreach (var p in BuiltInCatalog.CanvasSizes)
            presetCombo.Items.Add($"{p.Name} — {p.Width} × {p.Height}");

        var wBox = new NumberBox { Header = "Width (px)", Value = currentW, Minimum = 64, Maximum = 8192, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var hBox = new NumberBox { Header = "Height (px)", Value = currentH, Minimum = 64, Maximum = 8192, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var lockRatio = new CheckBox { Content = "Lock aspect ratio", IsChecked = false };
        var magicReflow = new CheckBox { Content = "Magic Resize (scale & reflow existing layers)", IsChecked = !isNewProject, Visibility = isNewProject ? Visibility.Collapsed : Visibility.Visible };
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
        panel.Children.Add(magicReflow);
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
        return ((int)Math.Clamp(wBox.Value, 64, 8192), (int)Math.Clamp(hBox.Value, 64, 8192), titleBox.Text.Trim(), transparentCheck.IsChecked == true, magicReflow.IsChecked == true);
    }

    public static async Task ShowExportDialogAsync(XamlRoot xamlRoot, Window window, ProjectDocument doc)
    {
        var previewImg = new Image { MaxHeight = 180, Stretch = Stretch.Uniform };
        var previewBorder = new Border
        {
            Height = 190,
            Background = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)),
            CornerRadius = new CornerRadius(6),
            Child = previewImg
        };

        var fmtCombo = new ComboBox { Header = "Format", HorizontalAlignment = HorizontalAlignment.Stretch };
        fmtCombo.Items.Add("PNG (Lossless, Transparency)");
        fmtCombo.Items.Add("JPEG (Smaller file)");
        fmtCombo.Items.Add("WebP (Modern, High Quality)");
        fmtCombo.Items.Add("ICO (Multi-size Windows Icon)");
        fmtCombo.Items.Add("PDF (Print Document)");
        fmtCombo.SelectedIndex = 0;

        var scaleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        var wBox = new NumberBox { Header = "Width", Value = doc.Width, Minimum = 64, Maximum = 12000 };
        var hBox = new NumberBox { Header = "Height", Value = doc.Height, Minimum = 64, Maximum = 12000 };
        var dpiBox = new NumberBox { Header = "DPI", Value = Math.Clamp(doc.Dpi, 72, 600), Minimum = 72, Maximum = 600 };
        var qualitySlider = new Slider { Header = "Quality (JPEG / WebP)", Minimum = 10, Maximum = 100, Value = 95 };
        var alphaCheck = new CheckBox { Content = "Transparent background (PNG / WebP / ICO)", IsChecked = doc.Background.IsTransparent };
        var matteColor = ColorRgba.White;
        var matteBtn = new Button { Content = "Matte Color (JPEG/PDF)", Background = new SolidColorBrush(ToWinUIColor(matteColor)) };
        var infoText = new TextBlock { FontSize = 12, Opacity = 0.85 };
        CancellationTokenSource? sizeCts = null;

        ExportOptions BuildOpts() => new()
        {
            Format = fmtCombo.SelectedIndex switch
            {
                1 => ExportImageFormat.Jpeg,
                2 => ExportImageFormat.WebP,
                3 => ExportImageFormat.Ico,
                4 => ExportImageFormat.Pdf,
                _ => ExportImageFormat.Png
            },
            Width = (int)Math.Clamp(double.IsNaN(wBox.Value) ? doc.Width : wBox.Value, 64, 12000),
            Height = (int)Math.Clamp(double.IsNaN(hBox.Value) ? doc.Height : hBox.Value, 64, 12000),
            Quality = (int)qualitySlider.Value,
            Dpi = (int)Math.Clamp(double.IsNaN(dpiBox.Value) ? 96 : dpiBox.Value, 72, 600),
            TransparentBackground = alphaCheck.IsChecked == true && fmtCombo.SelectedIndex != 1,
            FallbackBackground = matteColor
        };

        void UpdatePreview()
        {
            var opts = BuildOpts();
            alphaCheck.IsEnabled = opts.Format != ExportImageFormat.Jpeg;
            qualitySlider.IsEnabled = opts.Format is ExportImageFormat.Jpeg or ExportImageFormat.WebP;
            matteBtn.Visibility = opts.Format is ExportImageFormat.Jpeg or ExportImageFormat.Pdf ? Visibility.Visible : Visibility.Collapsed;

            var thumbBytes = ProjectExporter.RenderToBytes(doc, new ExportOptions
            {
                Format = ExportImageFormat.Png,
                Width = Math.Min(380, opts.Width),
                Height = Math.Min(190, Math.Max(60, (int)Math.Round(Math.Min(380, opts.Width) * ((double)opts.Height / Math.Max(1, opts.Width))))),
                TransparentBackground = opts.TransparentBackground,
                FallbackBackground = opts.FallbackBackground
            });
            var bmp = new BitmapImage();
            using (var ms = new MemoryStream(thumbBytes))
                bmp.SetSource(ms.AsRandomAccessStream());
            previewImg.Source = bmp;
            infoText.Text = $"Output: {opts.Width} × {opts.Height} px • {opts.Format.ToString().ToUpperInvariant()} • Estimating size...";

            // Off-UI-thread debounced file-size estimator
            sizeCts?.Cancel();
            sizeCts = new CancellationTokenSource();
            var ct = sizeCts.Token;
            var snapDoc = doc.CloneStructureOnly();
            snapDoc.Assets = new Dictionary<string, (string Extension, byte[] Data)>(doc.Assets, StringComparer.OrdinalIgnoreCase);
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(220, ct);
                    var est = ProjectExporter.RenderToBytes(snapDoc, opts);
                    if (ct.IsCancellationRequested) return;
                    string sizeStr = est.Length >= 1024 * 1024
                        ? $"~{est.Length / (1024.0 * 1024.0):0.00} MB"
                        : $"~{est.Length / 1024.0:0} KB";
                    infoText.DispatcherQueue.TryEnqueue(() =>
                    {
                        if (!ct.IsCancellationRequested)
                            infoText.Text = $"Output: {opts.Width} × {opts.Height} px • {opts.Format.ToString().ToUpperInvariant()} • {sizeStr}";
                    });
                }
                catch { }
            }, ct);
        }

        foreach (var mult in new[] { 0.5, 1.0, 2.0, 3.0, 4.0 })
        {
            var b = new Button { Content = $"{mult:0.#}×", Padding = new Thickness(10, 3, 10, 3) };
            b.Click += (_, _) =>
            {
                wBox.Value = Math.Clamp(Math.Round(doc.Width * mult), 64, 12000);
                hBox.Value = Math.Clamp(Math.Round(doc.Height * mult), 64, 12000);
                UpdatePreview();
            };
            scaleRow.Children.Add(b);
        }

        matteBtn.Click += async (_, _) =>
        {
            var picked = await ShowColorPickerAsync(xamlRoot, matteColor, "Matte Background Color");
            if (picked != null)
            {
                matteColor = picked;
                matteBtn.Background = new SolidColorBrush(ToWinUIColor(matteColor));
                UpdatePreview();
            }
        };

        fmtCombo.SelectionChanged += (_, _) => UpdatePreview();
        alphaCheck.Click += (_, _) => UpdatePreview();
        qualitySlider.ValueChanged += (_, _) => UpdatePreview();
        wBox.ValueChanged += (_, _) => UpdatePreview();
        hBox.ValueChanged += (_, _) => UpdatePreview();

        UpdatePreview();

        var dims = new Grid { ColumnSpacing = 10 };
        dims.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dims.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dims.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        Grid.SetColumn(wBox, 0);
        Grid.SetColumn(hBox, 1);
        Grid.SetColumn(dpiBox, 2);
        dims.Children.Add(wBox);
        dims.Children.Add(hBox);
        dims.Children.Add(dpiBox);

        var root = new StackPanel { Spacing = 8, MinWidth = 460 };
        root.Children.Add(previewBorder);
        root.Children.Add(fmtCombo);
        root.Children.Add(new TextBlock { Text = "Scale Presets", FontSize = 11.5, Opacity = 0.75 });
        root.Children.Add(scaleRow);
        root.Children.Add(dims);
        root.Children.Add(qualitySlider);
        root.Children.Add(alphaCheck);
        root.Children.Add(matteBtn);
        root.Children.Add(infoText);

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Export Image / Document",
            Content = new ScrollViewer { Content = root, MaxHeight = 560 },
            PrimaryButtonText = "Export...",
            SecondaryButtonText = "Copy PNG",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        var result = await dlg.ShowAsync();
        sizeCts?.Cancel();

        if (result == ContentDialogResult.Secondary)
        {
            var pngBytes = ProjectExporter.RenderToBytes(doc, new ExportOptions
            {
                Format = ExportImageFormat.Png,
                Width = (int)Math.Clamp(double.IsNaN(wBox.Value) ? doc.Width : wBox.Value, 64, 8192),
                Height = (int)Math.Clamp(double.IsNaN(hBox.Value) ? doc.Height : hBox.Value, 64, 8192),
                TransparentBackground = alphaCheck.IsChecked == true
            });
            var ras = new InMemoryRandomAccessStream();
            await ras.WriteAsync(pngBytes.AsBuffer());
            ras.Seek(0);
            var dp = new DataPackage();
            dp.SetBitmap(RandomAccessStreamReference.CreateFromStream(ras));
            Clipboard.SetContent(dp);
            Clipboard.Flush();
            return;
        }

        if (result != ContentDialogResult.Primary) return;
        var finalOpts = BuildOpts();

        var (filter, defExt) = finalOpts.Format switch
        {
            ExportImageFormat.Jpeg => ("JPEG Image (*.jpg;*.jpeg)|*.jpg;*.jpeg|All Files|*.*", "jpg"),
            ExportImageFormat.WebP => ("WebP Image (*.webp)|*.webp|All Files|*.*", "webp"),
            ExportImageFormat.Ico => ("Windows Icon (*.ico)|*.ico|All Files|*.*", "ico"),
            ExportImageFormat.Pdf => ("PDF Document (*.pdf)|*.pdf|All Files|*.*", "pdf"),
            _ => ("PNG Image (*.png)|*.png|All Files|*.*", "png")
        };
        var suggested = string.IsNullOrWhiteSpace(doc.Metadata.Title) ? "imagenid-export" : doc.Metadata.Title;
        var savePath = NativeFileDialogs.SaveFile(WindowNative.GetWindowHandle(window), "Export", filter, suggested, defExt);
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
        var autoDetectBtn = new Button { Content = "Auto-Detect Corner Color", HorizontalAlignment = HorizontalAlignment.Stretch };
        var pickColorBtn = new Button { Content = "Pick Key Color", HorizontalAlignment = HorizontalAlignment.Stretch };
        var tolSlider = new Slider { Header = "Tolerance", Minimum = 0, Maximum = 100, Value = workingChroma.Tolerance };
        var smoothSlider = new Slider { Header = "Edge Smooth", Minimum = 0, Maximum = 100, Value = workingChroma.SmoothEdge };
        var spillCheck = new CheckBox { Content = "Color spill suppression", IsChecked = workingChroma.SpillSuppression };

        var backdropCombo = new ComboBox { Header = "Preview Backdrop", HorizontalAlignment = HorizontalAlignment.Stretch };
        backdropCombo.Items.Add("Checkerboard");
        backdropCombo.Items.Add("Dark");
        backdropCombo.Items.Add("White");
        backdropCombo.Items.Add("Magenta (Spot Halos)");
        backdropCombo.SelectedIndex = 0;

        var splitSlider = new Slider { Header = "Before / After Split (%)", Minimum = 0, Maximum = 100, Value = 100 };

        var modeCombo = new ComboBox { Header = "Manual Brush Tool", HorizontalAlignment = HorizontalAlignment.Stretch };
        modeCombo.Items.Add("Erase Brush");
        modeCombo.Items.Add("Restore Brush");
        modeCombo.Items.Add("Eyedropper (Click to pick key color)");
        modeCombo.SelectedIndex = 0;

        var brushSize = new Slider { Header = "Brush Radius", Minimum = 4, Maximum = 120, Value = 28 };
        var featherSlider = new Slider { Header = "Feather", Minimum = 0, Maximum = 1, StepFrequency = 0.05, Value = 0.25 };
        var undoMaskStack = new Stack<byte[]>();
        var redoMaskStack = new Stack<byte[]>();
        var undoMaskBtn = new Button { Content = "Undo", IsEnabled = false };
        var redoMaskBtn = new Button { Content = "Redo", IsEnabled = false };
        var resetMaskBtn = new Button { Content = "Reset" };

        void PushMaskUndo()
        {
            undoMaskStack.Push(BackgroundRemover.EncodeMaskPng(maskBmp));
            redoMaskStack.Clear();
            undoMaskBtn.IsEnabled = undoMaskStack.Count > 0;
            redoMaskBtn.IsEnabled = false;
        }

        void Refresh()
        {
            using var keyed = workingChroma.Enabled ? BackgroundRemover.ApplyChromaKey(sourceBmp, workingChroma) : sourceBmp.Copy();
            using var final = BackgroundRemover.ApplyMask(keyed, maskBmp);

            const int pw = 520, ph = 340;
            var wb = new WriteableBitmap(pw, ph);
            var buf = new byte[pw * ph * 4];
            var h = System.Runtime.InteropServices.GCHandle.Alloc(buf, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                using var s = SKSurface.Create(new SKImageInfo(pw, ph, SKColorType.Bgra8888, SKAlphaType.Premul), h.AddrOfPinnedObject(), pw * 4);
                var c = s.Canvas;
                c.Clear(new SKColor(40, 44, 52));
                float scale = Math.Min((float)pw / final.Width, (float)ph / final.Height);
                float dw = final.Width * scale, dh = final.Height * scale;
                float dx = (pw - dw) * 0.5f, dy = (ph - dh) * 0.5f;
                var rect = SKRect.Create(dx, dy, dw, dh);
                c.Save();
                c.ClipRect(rect);

                if (backdropCombo.SelectedIndex == 0)
                {
                    using var l = new SKPaint { Color = new SKColor(225, 229, 236) };
                    using var d = new SKPaint { Color = new SKColor(190, 196, 206) };
                    for (float y = dy; y < dy + dh; y += 14)
                        for (float x = dx; x < dx + dw; x += 14)
                            c.DrawRect(SKRect.Create(x, y, 14, 14), (((int)((x - dx) / 14) + (int)((y - dy) / 14)) % 2 == 0) ? l : d);
                }
                else
                {
                    var bgCol = backdropCombo.SelectedIndex switch
                    {
                        1 => new SKColor(16, 18, 24),
                        2 => SKColors.White,
                        _ => new SKColor(255, 0, 200)
                    };
                    c.Clear(bgCol);
                }

                float splitX = dx + dw * (float)(splitSlider.Value / 100.0);
                // After (cutout) left of split
                c.Save();
                c.ClipRect(SKRect.Create(dx, dy, Math.Max(0, splitX - dx), dh));
                c.DrawBitmap(final, rect);
                c.Restore();
                // Before (original) right of split
                if (splitSlider.Value < 99.5)
                {
                    c.Save();
                    c.ClipRect(SKRect.Create(splitX, dy, Math.Max(0, dx + dw - splitX), dh));
                    c.DrawBitmap(sourceBmp, rect);
                    c.Restore();
                    using var lineP = new SKPaint { Color = SKColors.Cyan, StrokeWidth = 2f };
                    c.DrawLine(splitX, dy, splitX, dy + dh, lineP);
                }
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
            PushMaskUndo();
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

        autoDetectBtn.Click += (_, _) =>
        {
            workingChroma.TargetColor = BackgroundRemover.AutoDetectCornerColor(sourceBmp);
            workingChroma.Enabled = true;
            chromaToggle.IsOn = true;
            pickColorBtn.Background = new SolidColorBrush(ToWinUIColor(workingChroma.TargetColor));
            Refresh();
        };
        backdropCombo.SelectionChanged += (_, _) => Refresh();
        splitSlider.ValueChanged += (_, _) => Refresh();
        undoMaskBtn.Click += (_, _) =>
        {
            if (undoMaskStack.Count == 0) return;
            redoMaskStack.Push(BackgroundRemover.EncodeMaskPng(maskBmp));
            var bytes = undoMaskStack.Pop();
            maskBmp.Dispose();
            maskBmp = SKBitmap.Decode(bytes) ?? BackgroundRemover.CreateOpaqueMask(sourceBmp.Width, sourceBmp.Height);
            undoMaskBtn.IsEnabled = undoMaskStack.Count > 0;
            redoMaskBtn.IsEnabled = redoMaskStack.Count > 0;
            Refresh();
        };
        redoMaskBtn.Click += (_, _) =>
        {
            if (redoMaskStack.Count == 0) return;
            undoMaskStack.Push(BackgroundRemover.EncodeMaskPng(maskBmp));
            var bytes = redoMaskStack.Pop();
            maskBmp.Dispose();
            maskBmp = SKBitmap.Decode(bytes) ?? BackgroundRemover.CreateOpaqueMask(sourceBmp.Width, sourceBmp.Height);
            undoMaskBtn.IsEnabled = undoMaskStack.Count > 0;
            redoMaskBtn.IsEnabled = redoMaskStack.Count > 0;
            Refresh();
        };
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
            PushMaskUndo();
            maskBmp.Dispose();
            maskBmp = BackgroundRemover.CreateOpaqueMask(sourceBmp.Width, sourceBmp.Height);
            Refresh();
        };

        Refresh();

        var maskActionRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        maskActionRow.Children.Add(undoMaskBtn);
        maskActionRow.Children.Add(redoMaskBtn);
        maskActionRow.Children.Add(resetMaskBtn);

        var controls = new StackPanel { Spacing = 6, Width = 250 };
        controls.Children.Add(chromaToggle);
        controls.Children.Add(autoDetectBtn);
        controls.Children.Add(pickColorBtn);
        controls.Children.Add(tolSlider);
        controls.Children.Add(smoothSlider);
        controls.Children.Add(spillCheck);
        controls.Children.Add(backdropCombo);
        controls.Children.Add(splitSlider);
        controls.Children.Add(new MenuFlyoutSeparator());
        controls.Children.Add(modeCombo);
        controls.Children.Add(brushSize);
        controls.Children.Add(featherSlider);
        controls.Children.Add(maskActionRow);

        var body = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14 };
        body.Children.Add(previewHost);
        body.Children.Add(new ScrollViewer { Content = controls, MaxHeight = 460 });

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

    public static async Task<(string Find, string Replace, bool MatchCase)?> ShowFindReplaceDialogAsync(XamlRoot xamlRoot)
    {
        var findBox = new TextBox { Header = "Find text", PlaceholderText = "Search across text layers..." };
        var repBox = new TextBox { Header = "Replace with" };
        var caseCheck = new CheckBox { Content = "Match case" };
        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Find & Replace in Text Layers",
            Content = new StackPanel { Spacing = 10, MinWidth = 360, Children = { findBox, repBox, caseCheck } },
            PrimaryButtonText = "Replace All",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary || string.IsNullOrEmpty(findBox.Text)) return null;
        return (findBox.Text, repBox.Text, caseCheck.IsChecked == true);
    }

    public static async Task<(bool Radial, int RowsOrCount, int Cols, float SpacingXOrRadius, float SpacingY)?> ShowStepAndRepeatDialogAsync(XamlRoot xamlRoot)
    {
        var modeCombo = new ComboBox { Header = "Pattern", HorizontalAlignment = HorizontalAlignment.Stretch };
        modeCombo.Items.Add("Grid Array");
        modeCombo.Items.Add("Radial Circle");
        modeCombo.SelectedIndex = 0;

        var rowsBox = new NumberBox { Header = "Rows / Count", Value = 3, Minimum = 2, Maximum = 20 };
        var colsBox = new NumberBox { Header = "Columns", Value = 3, Minimum = 1, Maximum = 20 };
        var gapXBox = new NumberBox { Header = "Spacing X / Radius (px)", Value = 160, Minimum = 10, Maximum = 2000 };
        var gapYBox = new NumberBox { Header = "Spacing Y (px)", Value = 160, Minimum = 10, Maximum = 2000 };

        modeCombo.SelectionChanged += (_, _) =>
        {
            bool radial = modeCombo.SelectedIndex == 1;
            colsBox.Visibility = radial ? Visibility.Collapsed : Visibility.Visible;
            gapYBox.Visibility = radial ? Visibility.Collapsed : Visibility.Visible;
        };

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Step & Repeat (Duplicate Pattern)",
            Content = new StackPanel { Spacing = 8, MinWidth = 360, Children = { modeCombo, rowsBox, colsBox, gapXBox, gapYBox } },
            PrimaryButtonText = "Create Pattern",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return null;
        return (modeCombo.SelectedIndex == 1,
            (int)Math.Clamp(double.IsNaN(rowsBox.Value) ? 3 : rowsBox.Value, 2, 20),
            (int)Math.Clamp(double.IsNaN(colsBox.Value) ? 3 : colsBox.Value, 1, 20),
            (float)Math.Clamp(double.IsNaN(gapXBox.Value) ? 160 : gapXBox.Value, 10, 2000),
            (float)Math.Clamp(double.IsNaN(gapYBox.Value) ? 160 : gapYBox.Value, 10, 2000));
    }

    public static async Task<string?> ShowBatchExportDialogAsync(XamlRoot xamlRoot, Window window, ProjectDocument activeDoc, IReadOnlyList<DocumentTab> tabs)
    {
        var modeCombo = new ComboBox { Header = "Batch Mode", HorizontalAlignment = HorizontalAlignment.Stretch };
        modeCombo.Items.Add("All Social Sizes (1:1, 16:9, 9:16, 4:5) via Magic Resize");
        modeCombo.Items.Add($"All Open Tabs ({tabs.Count})");
        modeCombo.SelectedIndex = 0;

        var fmtCombo = new ComboBox { Header = "Format", HorizontalAlignment = HorizontalAlignment.Stretch };
        fmtCombo.Items.Add("PNG");
        fmtCombo.Items.Add("JPEG");
        fmtCombo.Items.Add("WebP");
        fmtCombo.SelectedIndex = 0;

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Batch Export",
            Content = new StackPanel { Spacing = 10, MinWidth = 390, Children = { modeCombo, fmtCombo } },
            PrimaryButtonText = "Choose Folder & Export...",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };

        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return null;

        var folderPicker = new FolderPicker();
        folderPicker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(folderPicker, WindowNative.GetWindowHandle(window));
        var folder = await folderPicker.PickSingleFolderAsync();
        if (folder == null) return null;

        var fmt = fmtCombo.SelectedIndex switch { 1 => ExportImageFormat.Jpeg, 2 => ExportImageFormat.WebP, _ => ExportImageFormat.Png };
        string ext = fmt switch { ExportImageFormat.Jpeg => ".jpg", ExportImageFormat.WebP => ".webp", _ => ".png" };
        int count = 0;

        if (modeCombo.SelectedIndex == 0)
        {
            (string Name, int W, int H)[] sizes =
            [
                ("square_1x1", 1080, 1080),
                ("landscape_16x9", 1920, 1080),
                ("story_9x16", 1080, 1920),
                ("portrait_4x5", 1080, 1350)
            ];
            var baseName = string.IsNullOrWhiteSpace(activeDoc.Metadata.Title) ? "imagenid" : activeDoc.Metadata.Title;
            foreach (var (name, w, h) in sizes)
            {
                var resized = MagicResizer.CloneAndReflow(activeDoc, w, h, name);
                var outPath = Path.Combine(folder.Path, $"{baseName}_{name}{ext}");
                ProjectExporter.ExportToFile(resized, new ExportOptions { Format = fmt, Width = w, Height = h, Quality = 92 }, outPath);
                count++;
            }
        }
        else
        {
            foreach (var tab in tabs)
            {
                var name = string.IsNullOrWhiteSpace(tab.Document.Metadata.Title) ? $"tab_{count + 1}" : tab.Document.Metadata.Title;
                foreach (var ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
                var outPath = Path.Combine(folder.Path, $"{name}{ext}");
                ProjectExporter.ExportToFile(tab.Document, new ExportOptions { Format = fmt, Width = tab.Document.Width, Height = tab.Document.Height, Quality = 92 }, outPath);
                count++;
            }
        }

        return $"Batch exported {count} file(s) to {folder.Path}";
    }

    public static async Task<AutoSaveEntry?> ShowRecoveryDialogAsync(XamlRoot xamlRoot, IReadOnlyList<AutoSaveEntry> entries)
    {
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 220 };
        foreach (var e in entries)
        {
            list.Items.Add(new ListViewItem
            {
                Tag = e,
                Content = $"{e.Title}  •  saved {e.SavedUtc.ToLocalTime():g}"
            });
        }
        if (list.Items.Count > 0) list.SelectedIndex = 0;

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Recover Unsaved Work?",
            Content = new StackPanel
            {
                Spacing = 8,
                MinWidth = 400,
                Children =
                {
                    new TextBlock { Text = "Imagenid found unsaved auto-save snapshots from your previous session.", TextWrapping = TextWrapping.Wrap },
                    list
                }
            },
            PrimaryButtonText = "Recover Selected",
            CloseButtonText = "Discard All",
            DefaultButton = ContentDialogButton.Primary
        };

        var res = await dlg.ShowAsync();
        if (res == ContentDialogResult.Primary && list.SelectedItem is ListViewItem lvi && lvi.Tag is AutoSaveEntry chosen)
            return chosen;
        return null;
    }

    public static async Task<string?> ShowTextPromptAsync(XamlRoot xamlRoot, string title, string header, string initial = "")
    {
        var box = new TextBox { Header = header, Text = initial };
        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = title,
            Content = box,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary
        };
        return await dlg.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text) ? box.Text.Trim() : null;
    }

    private sealed class WrapPanelFallback { }
}
