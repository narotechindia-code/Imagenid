using System.IO;
using Imagenid.Core.Assets;
using Imagenid.Core.Export;
using Imagenid.Core.Model;
using Imagenid.Core.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Imagenid.App.Dialogs;

public sealed record TemplateChoice(DesignTemplate Template, bool OpenInNewTab);
public sealed record BrandKitApply(ColorRgba? Color, string? FontFamily);

public static class TemplatesBrandDialog
{
    public static async Task<(TemplateChoice? Template, BrandKitApply? Brand)> ShowAsync(XamlRoot xamlRoot)
    {
        TemplateChoice? chosenTemplate = null;
        BrandKitApply? chosenBrand = null;

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Templates & Brand Kit",
            CloseButtonText = "Close"
        };

        var pivot = new Pivot { Width = 620, Height = 440 };

        // === Tab 1: Templates ===
        var catCombo = new ComboBox { Header = "Category", HorizontalAlignment = HorizontalAlignment.Left, Width = 180 };
        catCombo.Items.Add("All");
        foreach (var cat in TemplateCatalog.Templates.Select(t => t.Category).Distinct())
            catCombo.Items.Add(cat);
        catCombo.SelectedIndex = 0;

        var newTabCheck = new CheckBox { Content = "Open in new tab", IsChecked = true, VerticalAlignment = VerticalAlignment.Bottom };
        var topRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Margin = new Thickness(0, 0, 0, 8) };
        topRow.Children.Add(catCombo);
        topRow.Children.Add(newTabCheck);

        var grid = new GridView { SelectionMode = ListViewSelectionMode.None };

        void PopulateTemplates()
        {
            grid.Items.Clear();
            var cat = catCombo.SelectedItem as string ?? "All";
            var list = cat == "All"
                ? TemplateCatalog.Templates
                : TemplateCatalog.Templates.Where(t => t.Category == cat).ToList();

            foreach (var tmpl in list)
            {
                var doc = tmpl.Build();
                var png = ProjectExporter.RenderThumbnailPng(doc, 160);
                var bi = new BitmapImage();
                using (var ms = new MemoryStream(png))
                    bi.SetSource(ms.AsRandomAccessStream());

                var card = new StackPanel { Width = 136, Spacing = 4, Padding = new Thickness(4) };
                card.Children.Add(new Border
                {
                    Height = 96, CornerRadius = new CornerRadius(4),
                    Background = new SolidColorBrush(Windows.UI.Color.FromArgb(40, 0, 0, 0)),
                    Child = new Image { Source = bi, Stretch = Stretch.Uniform }
                });
                card.Children.Add(new TextBlock { Text = tmpl.Name, FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                card.Children.Add(new TextBlock { Text = $"{tmpl.Width}×{tmpl.Height} • {tmpl.Category}", FontSize = 10, Opacity = 0.65 });

                var btn = new Button { Content = card, Margin = new Thickness(4), Padding = new Thickness(4) };
                btn.Click += (_, _) =>
                {
                    chosenTemplate = new TemplateChoice(tmpl, newTabCheck.IsChecked == true);
                    dlg.Hide();
                };
                grid.Items.Add(btn);
            }
        }

        catCombo.SelectionChanged += (_, _) => PopulateTemplates();
        PopulateTemplates();

        var tmplHost = new Grid { RowSpacing = 6 };
        tmplHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        tmplHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(topRow, 0);
        Grid.SetRow(grid, 1);
        tmplHost.Children.Add(topRow);
        tmplHost.Children.Add(new ScrollViewer { Content = grid });
        var sc = (ScrollViewer)tmplHost.Children[1];
        Grid.SetRow(sc, 1);
        pivot.Items.Add(new PivotItem { Header = "Templates", Content = tmplHost });

        // === Tab 2: Brand Kit ===
        var palettesPanel = new StackPanel { Spacing = 8 };
        var fontsPanel = new StackPanel { Spacing = 6 };

        void RebuildBrandKit()
        {
            palettesPanel.Children.Clear();
            var palettes = App.Database.GetBrandPalettes();
            if (palettes.Count == 0)
            {
                palettesPanel.Children.Add(new TextBlock { Text = "No saved brand palettes yet. Add one below!", FontSize = 12, Opacity = 0.65 });
            }
            foreach (var p in palettes)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                row.Children.Add(new TextBlock { Text = p.Name, Width = 140, VerticalAlignment = VerticalAlignment.Center, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                foreach (var hex in p.ColorsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var c = ColorRgba.FromHex(hex);
                    var sw = new Button
                    {
                        Width = 28, Height = 28, Padding = new Thickness(0), CornerRadius = new CornerRadius(6),
                        Background = new SolidColorBrush(EditorDialogs.ToWinUIColor(c))
                    };
                    ToolTipService.SetToolTip(sw, $"Apply {hex}");
                    sw.Click += (_, _) => { chosenBrand = new BrandKitApply(c, null); dlg.Hide(); };
                    row.Children.Add(sw);
                }
                var del = new Button { Content = "✕", Padding = new Thickness(6, 2, 6, 2) };
                del.Click += (_, _) => { App.Database.DeleteBrandPalette(p.Id); RebuildBrandKit(); };
                row.Children.Add(del);
                palettesPanel.Children.Add(row);
            }

            fontsPanel.Children.Clear();
            foreach (var f in App.Database.GetBrandFonts())
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                var useBtn = new Button { Content = f.FamilyName, Width = 220, HorizontalContentAlignment = HorizontalAlignment.Left };
                useBtn.Click += (_, _) => { chosenBrand = new BrandKitApply(null, f.FamilyName); dlg.Hide(); };
                var del = new Button { Content = "✕", Padding = new Thickness(6, 2, 6, 2) };
                del.Click += (_, _) => { App.Database.DeleteBrandFont(f.Id); RebuildBrandKit(); };
                row.Children.Add(useBtn);
                row.Children.Add(del);
                fontsPanel.Children.Add(row);
            }
        }

        var nameBox = new TextBox { PlaceholderText = "Palette name (e.g. Brand Primary)", Width = 210 };
        var hexBox = new TextBox { PlaceholderText = "#0F172A,#3B82F6,#EC4899,#F8FAFC", Width = 260 };
        var addPalBtn = new Button { Content = "Save Palette" };
        addPalBtn.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(nameBox.Text) || string.IsNullOrWhiteSpace(hexBox.Text)) return;
            App.Database.SaveBrandPalette(new BrandPaletteItem(Guid.NewGuid().ToString("N")[..10], nameBox.Text.Trim(), hexBox.Text.Trim(), DateTime.UtcNow));
            nameBox.Text = ""; hexBox.Text = "";
            RebuildBrandKit();
        };
        var addPalRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        addPalRow.Children.Add(nameBox); addPalRow.Children.Add(hexBox); addPalRow.Children.Add(addPalBtn);

        var fontBox = new TextBox { PlaceholderText = "Font family (e.g. Segoe UI Variable)", Width = 280 };
        var addFontBtn = new Button { Content = "Add Brand Font" };
        addFontBtn.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(fontBox.Text)) return;
            App.Database.SaveBrandFont(new BrandFontItem(Guid.NewGuid().ToString("N")[..10], fontBox.Text.Trim(), DateTime.UtcNow));
            fontBox.Text = "";
            RebuildBrandKit();
        };
        var addFontRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        addFontRow.Children.Add(fontBox); addFontRow.Children.Add(addFontBtn);

        RebuildBrandKit();

        var brandStack = new StackPanel { Spacing = 10, Padding = new Thickness(4) };
        brandStack.Children.Add(new TextBlock { Text = "Saved Color Palettes", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        brandStack.Children.Add(palettesPanel);
        brandStack.Children.Add(addPalRow);
        brandStack.Children.Add(new MenuFlyoutSeparator());
        brandStack.Children.Add(new TextBlock { Text = "Brand Fonts", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        brandStack.Children.Add(fontsPanel);
        brandStack.Children.Add(addFontRow);
        pivot.Items.Add(new PivotItem { Header = "Brand Kit", Content = new ScrollViewer { Content = brandStack } });

        dlg.Content = pivot;
        await dlg.ShowAsync();
        return (chosenTemplate, chosenBrand);
    }
}
