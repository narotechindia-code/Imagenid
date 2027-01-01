using Imagenid.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Imagenid.App.Dialogs;

public sealed record InstalledFontResult(string Family, byte[] Bytes, string Extension);

public static class GoogleFontsDialog
{
    public static async Task<InstalledFontResult?> ShowAsync(XamlRoot xamlRoot, Action onImportLocalRequested)
    {
        InstalledFontResult? applied = null;

        var searchBox = new TextBox
        {
            PlaceholderText = "Search Google Fonts (e.g. Poppins, Anton, Playfair, Pacifico)...",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var catCombo = new ComboBox { Width = 140 };
        foreach (var c in new[] { "All", "Sans Serif", "Serif", "Display", "Handwriting", "Monospace" })
            catCombo.Items.Add(c);
        catCombo.SelectedIndex = 0;

        var topBar = new Grid { ColumnSpacing = 8 };
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(searchBox, 0);
        Grid.SetColumn(catCombo, 1);
        topBar.Children.Add(searchBox);
        topBar.Children.Add(catCombo);

        var statusText = new TextBlock { Text = "Loading Google Fonts catalog...", FontSize = 11.5, Opacity = 0.75 };
        var list = new StackPanel { Spacing = 5 };
        var scroll = new ScrollViewer { Content = list, Height = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Install Fonts (Google Fonts & Local)",
            SecondaryButtonText = "Import Local .TTF/.OTF...",
            CloseButtonText = "Close",
            Content = new StackPanel
            {
                Spacing = 8,
                MinWidth = 540,
                Children = { topBar, statusText, scroll }
            }
        };

        CancellationTokenSource? searchCts = null;

        async Task RefreshListAsync()
        {
            searchCts?.Cancel();
            searchCts = new CancellationTokenSource();
            var ct = searchCts.Token;
            try
            {
                var q = searchBox.Text;
                var cat = catCombo.SelectedItem as string ?? "All";
                var results = await GoogleFontsService.SearchFontsAsync(q, cat);
                if (ct.IsCancellationRequested) return;

                list.Children.Clear();
                statusText.Text = results.Count == 0
                    ? "No fonts match your search."
                    : $"Showing {results.Count} font(s) • Click Install to download or Use to apply immediately";

                foreach (var info in results)
                {
                    var card = new Border
                    {
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(12, 8, 10, 8),
                        BorderThickness = new Thickness(1),
                        BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DividerStrokeColorDefaultBrush"]
                    };

                    var row = new Grid { ColumnSpacing = 10 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var left = new StackPanel { Spacing = 1 };
                    left.Children.Add(new TextBlock { Text = info.Family, FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                    left.Children.Add(new TextBlock { Text = info.IsInstalled ? $"{info.Category} • Installed" : info.Category, FontSize = 11, Opacity = 0.65 });
                    Grid.SetColumn(left, 0);
                    row.Children.Add(left);

                    var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
                    if (info.IsInstalled)
                    {
                        var useBtn = new Button { Content = "Use Font", Style = (Style)Application.Current.Resources["AccentButtonStyle"], Padding = new Thickness(12, 4, 12, 4) };
                        useBtn.Click += (_, _) =>
                        {
                            var b = GoogleFontsService.TryReadInstalledFontBytes(info.Family);
                            if (b != null)
                            {
                                applied = new InstalledFontResult(info.Family, b, ".ttf");
                                dlg.Hide();
                            }
                        };
                        var rmBtn = new Button { Content = "✕", Padding = new Thickness(7, 4, 7, 4) };
                        ToolTipService.SetToolTip(rmBtn, "Uninstall font");
                        rmBtn.Click += async (_, _) =>
                        {
                            GoogleFontsService.DeleteInstalledFont(info.Family);
                            await RefreshListAsync();
                        };
                        btns.Children.Add(useBtn);
                        btns.Children.Add(rmBtn);
                    }
                    else
                    {
                        var installBtn = new Button { Content = "Install & Use", Padding = new Thickness(12, 4, 12, 4) };
                        installBtn.Click += async (_, _) =>
                        {
                            installBtn.IsEnabled = false;
                            installBtn.Content = "Installing...";
                            statusText.Text = $"Downloading {info.Family} from Google Fonts...";
                            try
                            {
                                var res = await GoogleFontsService.DownloadAndInstallAsync(info.Family);
                                applied = new InstalledFontResult(res.Family, res.Bytes, System.IO.Path.GetExtension(res.FilePath));
                                dlg.Hide();
                            }
                            catch (Exception ex)
                            {
                                statusText.Text = $"Failed: {ex.Message}";
                                installBtn.IsEnabled = true;
                                installBtn.Content = "Retry";
                            }
                        };
                        btns.Children.Add(installBtn);
                    }
                    Grid.SetColumn(btns, 1);
                    row.Children.Add(btns);
                    card.Child = row;
                    list.Children.Add(card);
                }
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                    statusText.Text = $"Error loading fonts: {ex.Message}";
            }
        }

        searchBox.TextChanged += async (_, _) =>
        {
            await Task.Delay(180);
            await RefreshListAsync();
        };
        searchBox.KeyDown += async (_, e) =>
        {
            if (e.Key == VirtualKey.Enter) await RefreshListAsync();
        };
        catCombo.SelectionChanged += async (_, _) => await RefreshListAsync();
        dlg.Loaded += async (_, _) =>
        {
            searchBox.Focus(FocusState.Programmatic);
            await RefreshListAsync();
        };

        var res = await dlg.ShowAsync();
        searchCts?.Cancel();
        if (res == ContentDialogResult.Secondary)
            onImportLocalRequested();
        return applied;
    }
}
