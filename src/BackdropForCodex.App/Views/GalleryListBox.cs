using System.Windows;
using System.Windows.Controls;

namespace BackdropForCodex.App.Views;

/// <summary>Restores selections in one WPF transaction when a filtered gallery changes.</summary>
public sealed class GalleryListBox : ListBox
{
    internal void ShowItems<T>(IReadOnlyList<T> items, bool multiple, T? current, IEnumerable<T> marked)
        where T : class
    {
        SelectionMode = multiple ? SelectionMode.Multiple : SelectionMode.Single;
        ItemsSource = items;
        if (multiple)
        {
            var selection = marked.ToArray();
            if (selection.Length == 0)
            {
                UnselectAll();
            }
            else if (selection.Length == items.Count)
            {
                SelectAll();
            }
            else
            {
                _ = SetSelectedItems(selection);
            }
        }
        else
        {
            SelectedItem = current;
            if (current is not null)
            {
                ScrollIntoView(current);
            }
        }
    }

    internal static void SizeTiles(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || sender is not VirtualizingWrapPanel panel || e.NewSize.Width < 1)
        {
            return;
        }

        var columns = Math.Max(1, (int)Math.Round(e.NewSize.Width / 248));
        var width = Math.Floor(e.NewSize.Width / columns);
        panel.ItemWidth = width;
        panel.ItemHeight = Math.Max(72, Math.Round((width - 16) * 9 / 16) + 48);
    }
}
