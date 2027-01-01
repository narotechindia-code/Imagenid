using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Imagenid.App.Dialogs;

public sealed record PaletteCommand(string Title, string Category, string Shortcut, Action Execute);

public static class CommandPaletteDialog
{
    public static async Task ShowAsync(XamlRoot xamlRoot, IReadOnlyList<PaletteCommand> commands)
    {
        PaletteCommand? chosen = null;

        var searchBox = new TextBox
        {
            PlaceholderText = "Type a command, filter, export, or tool...",
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        var list = new ListView
        {
            Height = 320,
            SelectionMode = ListViewSelectionMode.Single
        };

        void Populate(string query)
        {
            list.Items.Clear();
            var q = query.Trim();
            var filtered = string.IsNullOrEmpty(q)
                ? commands
                : commands.Where(c =>
                    c.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    c.Category.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

            foreach (var cmd in filtered)
            {
                var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(4, 3, 4, 3), Tag = cmd };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var left = new StackPanel { Spacing = 1 };
                left.Children.Add(new TextBlock { Text = cmd.Title, FontSize = 13 });
                left.Children.Add(new TextBlock { Text = cmd.Category, FontSize = 10.5, Opacity = 0.6 });
                Grid.SetColumn(left, 0);
                row.Children.Add(left);

                if (!string.IsNullOrEmpty(cmd.Shortcut))
                {
                    var sc = new TextBlock { Text = cmd.Shortcut, FontSize = 11, Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(sc, 1);
                    row.Children.Add(sc);
                }

                list.Items.Add(new ListViewItem { Content = row, Tag = cmd, MinHeight = 38 });
            }
            if (list.Items.Count > 0) list.SelectedIndex = 0;
        }

        Populate("");

        var dlg = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = "Command Palette",
            CloseButtonText = "Close",
            Content = new StackPanel
            {
                Spacing = 8,
                MinWidth = 460,
                Children = { searchBox, list }
            }
        };

        searchBox.TextChanged += (_, _) => Populate(searchBox.Text);
        searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Down && list.Items.Count > 0)
            {
                list.SelectedIndex = Math.Min(list.Items.Count - 1, list.SelectedIndex + 1);
                e.Handled = true;
            }
            else if (e.Key == VirtualKey.Up && list.Items.Count > 0)
            {
                list.SelectedIndex = Math.Max(0, list.SelectedIndex - 1);
                e.Handled = true;
            }
            else if (e.Key == VirtualKey.Enter && list.SelectedItem is ListViewItem lvi && lvi.Tag is PaletteCommand c)
            {
                chosen = c;
                dlg.Hide();
            }
        };
        list.IsItemClickEnabled = true;
        list.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is FrameworkElement fe && fe.Tag is PaletteCommand c)
            {
                chosen = c;
                dlg.Hide();
            }
        };
        searchBox.Loaded += (_, _) => searchBox.Focus(FocusState.Programmatic);

        await dlg.ShowAsync();
        chosen?.Execute();
    }
}
