using Imagenid.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;
using Windows.UI;

namespace Imagenid.App.Dialogs;

public sealed record ImageImportRequest(byte[] ImageBytes, string Title, string? TargetTabId, bool OpenInNewTab);

public static class ImageSearchDialog
{
    public static async Task<ImageImportRequest?> ShowAsync(
        XamlRoot xamlRoot,
        string initialQuery,
        IReadOnlyList<DocumentTab> openTabs,
        string activeTabId)
    {
        ImageImportRequest? result = null;

        var queryBox = new TextBox
        {
            Text = initialQuery,
            PlaceholderText = "Search photos, icons, backgrounds, textures...",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var searchBtn = new Button { Content = "Search", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        var openGoogleBtn = new Button { Content = "Open Google Images ↗", FontSize = 11.5 };

        var targetTabCombo = new ComboBox { Header = "Import Target Tab", MinWidth = 200 };
        int selectedIdx = 0;
        for (int i = 0; i < openTabs.Count; i++)
        {
            targetTabCombo.Items.Add(openTabs[i].Document.Metadata.Title);
            if (openTabs[i].Id == activeTabId) selectedIdx = i;
        }
        targetTabCombo.Items.Add("+ New Tab");
        targetTabCombo.SelectedIndex = selectedIdx;

        var statusText = new TextBlock { FontSize = 12, Opacity = 0.78, Text = "Enter a query and press Search." };
        var progress = new ProgressRing { IsActive = false, Width = 22, Height = 22, Visibility = Visibility.Collapsed };
        var resultsGrid = new GridView
        {
            SelectionMode = ListViewSelectionMode.None,
            MinHeight = 340,
            MaxHeight = 420
        };

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Image Search",
            CloseButtonText = "Close"
        };

        async Task RunSearchAsync()
        {
            var q = queryBox.Text.Trim();
            if (string.IsNullOrEmpty(q)) return;

            resultsGrid.Items.Clear();
            progress.IsActive = true;
            progress.Visibility = Visibility.Visible;
            statusText.Text = $"Searching \"{q}\"...";
            searchBtn.IsEnabled = false;

            try
            {
                var (items, provider) = await ImageSearchService.SearchAsync(q, 18);
                statusText.Text = items.Count > 0
                    ? $"Showing {items.Count} results via {provider}"
                    : $"No results found for \"{q}\" ({provider}). Try another term or open Google Images.";

                foreach (var item in items)
                {
                    var card = new Border
                    {
                        Width = 186,
                        Height = 204,
                        Margin = new Thickness(4),
                        Padding = new Thickness(6),
                        CornerRadius = new CornerRadius(6),
                        BorderThickness = new Thickness(1),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(45, 255, 255, 255)),
                        Background = new SolidColorBrush(Color.FromArgb(30, 128, 128, 128))
                    };

                    var stack = new StackPanel { Spacing = 5 };
                    var thumb = new Image
                    {
                        Height = 112,
                        Stretch = Stretch.UniformToFill,
                        Source = new BitmapImage(new Uri(item.ThumbnailUrl))
                    };
                    var thumbFrame = new Border
                    {
                        Height = 112,
                        CornerRadius = new CornerRadius(4),
                        Background = new SolidColorBrush(Color.FromArgb(60, 0, 0, 0)),
                        Child = thumb
                    };

                    var title = new TextBlock
                    {
                        Text = item.Title,
                        FontSize = 11,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxLines = 1
                    };
                    var meta = new TextBlock
                    {
                        Text = item.Width > 0 ? $"{item.Width}×{item.Height} • {item.Source}" : item.Source,
                        FontSize = 10,
                        Opacity = 0.65
                    };

                    var btnRow = new Grid { ColumnSpacing = 4 };
                    btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    btnRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var importBtn = new Button
                    {
                        Content = "Import",
                        FontSize = 11,
                        Padding = new Thickness(6, 3, 6, 3),
                        HorizontalAlignment = HorizontalAlignment.Stretch
                    };
                    var newTabBtn = new Button
                    {
                        Content = "+ Tab",
                        FontSize = 11,
                        Padding = new Thickness(6, 3, 6, 3)
                    };

                    async Task ImportItemAsync(bool forceNewTab)
                    {
                        importBtn.IsEnabled = false;
                        newTabBtn.IsEnabled = false;
                        statusText.Text = $"Downloading \"{item.Title}\"...";
                        try
                        {
                            var bytes = await ImageSearchService.DownloadImageBytesAsync(item.ImageUrl);
                            bool isNewTab = forceNewTab || targetTabCombo.SelectedIndex >= openTabs.Count;
                            string? tabId = isNewTab ? null : openTabs[targetTabCombo.SelectedIndex].Id;
                            result = new ImageImportRequest(bytes, item.Title, tabId, isNewTab);
                            dlg.Hide();
                        }
                        catch (Exception ex)
                        {
                            statusText.Text = $"Download failed: {ex.Message}";
                            importBtn.IsEnabled = true;
                            newTabBtn.IsEnabled = true;
                        }
                    }

                    importBtn.Click += async (_, _) => await ImportItemAsync(false);
                    newTabBtn.Click += async (_, _) => await ImportItemAsync(true);

                    Grid.SetColumn(importBtn, 0);
                    Grid.SetColumn(newTabBtn, 1);
                    btnRow.Children.Add(importBtn);
                    btnRow.Children.Add(newTabBtn);

                    stack.Children.Add(thumbFrame);
                    stack.Children.Add(title);
                    stack.Children.Add(meta);
                    stack.Children.Add(btnRow);
                    card.Child = stack;
                    resultsGrid.Items.Add(card);
                }
            }
            catch (Exception ex)
            {
                statusText.Text = $"Search failed: {ex.Message}";
            }
            finally
            {
                progress.IsActive = false;
                progress.Visibility = Visibility.Collapsed;
                searchBtn.IsEnabled = true;
            }
        }

        searchBtn.Click += async (_, _) => await RunSearchAsync();
        queryBox.KeyDown += async (_, e) =>
        {
            if (e.Key == VirtualKey.Enter) await RunSearchAsync();
        };
        openGoogleBtn.Click += async (_, _) =>
        {
            var q = Uri.EscapeDataString(queryBox.Text.Trim());
            await Launcher.LaunchUriAsync(new Uri($"https://www.google.com/search?tbm=isch&q={q}"));
        };

        var searchBar = new Grid { ColumnSpacing = 8 };
        searchBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        searchBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(queryBox, 0);
        Grid.SetColumn(searchBtn, 1);
        Grid.SetColumn(openGoogleBtn, 2);
        searchBar.Children.Add(queryBox);
        searchBar.Children.Add(searchBtn);
        searchBar.Children.Add(openGoogleBtn);

        var metaRow = new Grid { ColumnSpacing = 12 };
        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var leftStatus = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        leftStatus.Children.Add(progress);
        leftStatus.Children.Add(statusText);
        Grid.SetColumn(leftStatus, 0);
        Grid.SetColumn(targetTabCombo, 1);
        metaRow.Children.Add(leftStatus);
        metaRow.Children.Add(targetTabCombo);

        var root = new StackPanel { Spacing = 10, MinWidth = 780, MaxWidth = 920 };
        root.Children.Add(searchBar);
        root.Children.Add(metaRow);
        root.Children.Add(new ScrollViewer { Content = resultsGrid, MaxHeight = 440 });

        dlg.Content = root;
        if (!string.IsNullOrWhiteSpace(initialQuery))
        {
            dlg.Opened += async (_, _) => await RunSearchAsync();
        }

        await dlg.ShowAsync();
        return result;
    }
}
