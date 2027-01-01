using Imagenid.App.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;

namespace Imagenid.App.Dialogs;

public static class SettingsDialog
{
    public static async Task ShowAsync(
        XamlRoot xamlRoot,
        ImagenidMcpServer mcp,
        Action<string> onThemeChanged,
        Action<string>? onQualityChanged = null,
        int initialTab = 0)
    {
        var pivot = new Pivot { Width = 640, Height = 460 };

        // === Tab 0: General ===
        var general = new StackPanel { Spacing = 12, Padding = new Thickness(4, 12, 4, 8) };
        var themeCombo = new ComboBox { Header = "Application Theme", HorizontalAlignment = HorizontalAlignment.Stretch };
        themeCombo.Items.Add("Dark");
        themeCombo.Items.Add("Light");
        themeCombo.SelectedItem = App.Database.GetPreference("theme", "Dark");
        themeCombo.SelectionChanged += (_, _) =>
        {
            if (themeCombo.SelectedItem is string t)
            {
                App.Database.SetPreference("theme", t);
                onThemeChanged(t);
            }
        };

        var qualityCombo = new ComboBox { Header = "Preview Quality & Performance", HorizontalAlignment = HorizontalAlignment.Stretch };
        qualityCombo.Items.Add("Auto (Recommended)");
        qualityCombo.Items.Add("Balanced (Faster)");
        qualityCombo.Items.Add("High Quality");
        var savedQuality = App.Database.GetPreference("render_quality", "Auto");
        qualityCombo.SelectedIndex = savedQuality switch
        {
            "Balanced" => 1,
            "HighQuality" => 2,
            _ => 0
        };
        qualityCombo.SelectionChanged += (_, _) =>
        {
            var mode = qualityCombo.SelectedIndex switch
            {
                1 => "Balanced",
                2 => "HighQuality",
                _ => "Auto"
            };
            App.Database.SetPreference("render_quality", mode);
            onQualityChanged?.Invoke(mode);
        };

        var autoSaveBox = new NumberBox
        {
            Header = "Auto-Save Interval (seconds)",
            Value = int.TryParse(App.Database.GetPreference("autosave_sec", "90"), out var sec) ? sec : 90,
            Minimum = 15, Maximum = 600, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline
        };
        autoSaveBox.ValueChanged += (_, _) =>
        {
            if (!double.IsNaN(autoSaveBox.Value))
                App.Database.SetPreference("autosave_sec", ((int)autoSaveBox.Value).ToString());
        };

        var dataCard = new Border
        {
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(45, 255, 255, 255)),
            Child = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock { Text = AppPaths.IsPortable ? "Edition: Portable" : "Edition: Installed", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                    new TextBlock { Text = $"Data directory: {AppPaths.DataRoot}", FontSize = 11.5, Opacity = 0.75, TextWrapping = TextWrapping.Wrap }
                }
            }
        };

        var updateCard = new Border
        {
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(45, 255, 255, 255)),
            Child = new StackPanel { Spacing = 8 }
        };
        var updateStack = (StackPanel)updateCard.Child;
        var updateStatus = new TextBlock
        {
            Text = $"Installed version: v{UpdateService.CurrentVersion}",
            FontSize = 12,
            Opacity = 0.85,
            TextWrapping = TextWrapping.Wrap
        };
        var updateProgress = new ProgressBar { Minimum = 0, Maximum = 1, Value = 0, Visibility = Visibility.Collapsed };
        var checkUpdateBtn = new Button { Content = "Check for Updates" };
        checkUpdateBtn.Click += async (_, _) =>
        {
            checkUpdateBtn.IsEnabled = false;
            updateStatus.Text = "Checking for updates...";
            var info = await UpdateService.CheckForUpdateAsync();
            if (info == null)
            {
                updateStatus.Text = $"You are up to date (v{UpdateService.CurrentVersion}).";
                checkUpdateBtn.IsEnabled = true;
                return;
            }
            updateStatus.Text = $"New version available: {info.ReleaseTitle} ({info.FileSizeBytes / (1024 * 1024.0):F1} MB). Downloading...";
            updateProgress.Visibility = Visibility.Visible;
            try
            {
                var prog = new Progress<double>(p => updateProgress.Value = p);
                await UpdateService.DownloadAndLaunchInstallerAsync(info, prog);
                updateStatus.Text = "Installer launched. Imagenid will update automatically.";
            }
            catch (Exception ex)
            {
                updateStatus.Text = $"Update failed: {ex.Message}";
                checkUpdateBtn.IsEnabled = true;
            }
        };
        updateStack.Children.Add(new TextBlock { Text = "Updates", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        updateStack.Children.Add(updateStatus);
        updateStack.Children.Add(updateProgress);
        updateStack.Children.Add(checkUpdateBtn);

        general.Children.Add(themeCombo);
        general.Children.Add(qualityCombo);
        general.Children.Add(autoSaveBox);
        general.Children.Add(dataCard);
        general.Children.Add(updateCard);
        pivot.Items.Add(new PivotItem { Header = "General", Content = new ScrollViewer { Content = general } });

        // === Tab 1: MCP Server ===
        var mcpPanel = new StackPanel { Spacing = 10, Padding = new Thickness(4, 12, 4, 8) };

        var statusBadge = new Border
        {
            Padding = new Thickness(10, 6, 10, 6),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(mcp.IsRunning ? Color.FromArgb(65, 16, 185, 129) : Color.FromArgb(55, 148, 163, 184))
        };
        var statusText = new TextBlock
        {
            Text = mcp.IsRunning ? $"● Running on {mcp.EndpointUrl}  ({ImagenidMcpServer.Tools.Count} tools • {mcp.TotalCalls} calls)" : "○ Stopped",
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontSize = 12
        };
        statusBadge.Child = statusText;

        var portBox = new NumberBox
        {
            Header = "MCP HTTP Port (localhost)",
            Value = mcp.Port,
            Minimum = 1024, Maximum = 65535,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            Width = 220
        };
        var toggleBtn = new Button
        {
            Content = mcp.IsRunning ? "Stop MCP Server" : "Start MCP Server",
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            VerticalAlignment = VerticalAlignment.Bottom
        };
        var autoStartCheck = new CheckBox
        {
            Content = "Auto-start MCP server when Imagenid launches",
            IsChecked = App.Database.GetPreference("mcp_autostart", "true") == "true"
        };
        autoStartCheck.Click += (_, _) => App.Database.SetPreference("mcp_autostart", autoStartCheck.IsChecked == true ? "true" : "false");

        var authCheck = new CheckBox
        {
            Content = "Require Bearer Token for AI client requests",
            IsChecked = mcp.RequireAuth
        };
        var tokenBox = new TextBox
        {
            Header = "Access Token",
            Text = mcp.AuthToken,
            IsReadOnly = true,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 11.5
        };
        var regenTokenBtn = new Button { Content = "Regenerate", VerticalAlignment = VerticalAlignment.Bottom };

        var configBox = new TextBox
        {
            Header = "Connect Any AI Client (mcp_config.json / Claude / Antigravity / Cursor)",
            Text = mcp.BuildClientConfigJson(),
            AcceptsReturn = true,
            IsReadOnly = true,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 11,
            MinHeight = 92
        };
        var copyConfigBtn = new Button { Content = "Copy MCP Config JSON" };
        var copyUrlBtn = new Button { Content = "Copy Endpoint URL" };

        var logBox = new TextBox
        {
            Header = "Live MCP Activity Log",
            Text = string.Join("\n", mcp.GetRecentLogs()),
            AcceptsReturn = true,
            IsReadOnly = true,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 11,
            MinHeight = 86
        };

        void RefreshMcpUi()
        {
            statusBadge.Background = new SolidColorBrush(mcp.IsRunning ? Color.FromArgb(65, 16, 185, 129) : Color.FromArgb(55, 148, 163, 184));
            statusText.Text = mcp.IsRunning ? $"● Running on {mcp.EndpointUrl}  ({ImagenidMcpServer.Tools.Count} tools • {mcp.TotalCalls} calls)" : "○ Stopped";
            toggleBtn.Content = mcp.IsRunning ? "Stop MCP Server" : "Start MCP Server";
            configBox.Text = mcp.BuildClientConfigJson();
            tokenBox.Text = mcp.AuthToken;
            logBox.Text = string.Join("\n", mcp.GetRecentLogs());
        }

        toggleBtn.Click += (_, _) =>
        {
            try
            {
                if (mcp.IsRunning)
                {
                    mcp.Stop();
                }
                else
                {
                    int p = (int)Math.Clamp(portBox.Value, 1024, 65535);
                    App.Database.SetPreference("mcp_port", p.ToString());
                    mcp.Start(p);
                }
            }
            catch (Exception ex)
            {
                statusText.Text = $"Error: {ex.Message}";
            }
            RefreshMcpUi();
        };

        authCheck.Click += (_, _) =>
        {
            mcp.RequireAuth = authCheck.IsChecked == true;
            if (mcp.RequireAuth && string.IsNullOrWhiteSpace(mcp.AuthToken))
                mcp.AuthToken = "imgz_" + Guid.NewGuid().ToString("N");
            App.Database.SetPreference("mcp_require_auth", mcp.RequireAuth ? "true" : "false");
            App.Database.SetPreference("mcp_token", mcp.AuthToken);
            RefreshMcpUi();
        };
        regenTokenBtn.Click += (_, _) =>
        {
            mcp.AuthToken = "imgz_" + Guid.NewGuid().ToString("N");
            App.Database.SetPreference("mcp_token", mcp.AuthToken);
            RefreshMcpUi();
        };

        copyConfigBtn.Click += (_, _) =>
        {
            var dp = new DataPackage();
            dp.SetText(mcp.BuildClientConfigJson());
            Clipboard.SetContent(dp);
            copyConfigBtn.Content = "Copied!";
        };
        copyUrlBtn.Click += (_, _) =>
        {
            var dp = new DataPackage();
            dp.SetText(mcp.EndpointUrl);
            Clipboard.SetContent(dp);
            copyUrlBtn.Content = "Copied!";
        };

        var portRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        portRow.Children.Add(portBox);
        portRow.Children.Add(toggleBtn);

        var tokRow = new Grid { ColumnSpacing = 8 };
        tokRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tokRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(tokenBox, 0);
        Grid.SetColumn(regenTokenBtn, 1);
        tokRow.Children.Add(tokenBox);
        tokRow.Children.Add(regenTokenBtn);

        var copyRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        copyRow.Children.Add(copyConfigBtn);
        copyRow.Children.Add(copyUrlBtn);

        mcpPanel.Children.Add(statusBadge);
        mcpPanel.Children.Add(portRow);
        mcpPanel.Children.Add(autoStartCheck);
        mcpPanel.Children.Add(authCheck);
        mcpPanel.Children.Add(tokRow);
        mcpPanel.Children.Add(configBox);
        mcpPanel.Children.Add(copyRow);
        mcpPanel.Children.Add(logBox);
        pivot.Items.Add(new PivotItem { Header = "MCP Server", Content = new ScrollViewer { Content = mcpPanel } });

        // === Tab 2: Image Search ===
        var searchPanel = new StackPanel { Spacing = 12, Padding = new Thickness(4, 12, 4, 8) };
        var keyBox = new PasswordBox
        {
            Header = "Google Custom Search API Key (optional)",
            Password = App.Database.GetPreference("google_cse_key", "") ?? ""
        };
        var cxBox = new TextBox
        {
            Header = "Google Search Engine ID / CX (optional)",
            Text = App.Database.GetPreference("google_cse_cx", "") ?? ""
        };
        var saveSearchBtn = new Button { Content = "Save Search Settings", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        var savedNote = new TextBlock { FontSize = 11.5, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, Text = "When Google API Key & CX are empty, Imagenid automatically uses built-in Wikimedia Commons search (no key required) plus a one-click 'Open Google Images' button." };
        saveSearchBtn.Click += (_, _) =>
        {
            App.Database.SetPreference("google_cse_key", keyBox.Password.Trim());
            App.Database.SetPreference("google_cse_cx", cxBox.Text.Trim());
            savedNote.Text = "Saved! Image search will use your updated settings.";
        };
        searchPanel.Children.Add(keyBox);
        searchPanel.Children.Add(cxBox);
        searchPanel.Children.Add(saveSearchBtn);
        searchPanel.Children.Add(savedNote);
        pivot.Items.Add(new PivotItem { Header = "Image Search", Content = new ScrollViewer { Content = searchPanel } });

        pivot.SelectedIndex = Math.Clamp(initialTab, 0, 2);

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Settings",
            Content = pivot,
            CloseButtonText = "Done"
        };
        await dlg.ShowAsync();
    }
}
