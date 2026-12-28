using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Switching;
using BackdropForCodex.Core.Media;
using Wpf.Ui.Controls;
using MenuItem = System.Windows.Controls.MenuItem;
using ContextMenu = System.Windows.Controls.ContextMenu;

namespace BackdropForCodex.App.Views;

public sealed class GalleryFavoriteConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture) =>
        values is [string path, IReadOnlySet<string> favorites] && favorites.Contains(path);

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

internal enum GalleryCommand
{
    Show,
    Favorite,
    Sync,
    Create,
    CreateSelection,
    Add,
    RemoveFromGroup,
    Rename,
    Forget,
    Missing,
    MissingProfiles,
    Slideshow,
    Reset,
}

internal sealed record GallerySource(Guid? Id, string Label, SymbolRegular Symbol);

public partial class LocalGalleryView
{
    private bool _settingSource;
    private GalleryCollections? _collections;
    private IAppTextProvider? _collectionText;
    private int _missingProfileCount;

    internal event Action<GalleryCommand, Guid?>? CollectionAction;
    internal Guid? AlbumId => (CollectionSource.SelectedItem as GallerySource)?.Id;

    internal void BindCollections(GalleryCollections library, IAppTextProvider text, Guid? source,
        int missingProfileCount)
    {
        _collections = library;
        _collectionText = text;
        _missingProfileCount = missingProfileCount;
        _settingSource = true;
        try
        {
            var albums = library.Document.Albums;
            var options = new List<GallerySource>
            {
                new(null, text.GetString("Albums_All"), SymbolRegular.ImageMultiple24),
                new(GalleryDocument.FavoritesId, text.GetString("Albums_Favorites"), SymbolRegular.Heart24),
            };
            if (library.HasStudioArtwork || source == GalleryDocument.StudioId)
            {
                options.Add(new(GalleryDocument.StudioId, text.GetString("Albums_Studio"), SymbolRegular.PaintBrush24));
            }

            options.AddRange(albums.Select(a => new GallerySource(a.Id, a.Name,
                a.Folder is null ? SymbolRegular.Library24 : SymbolRegular.FolderOpen24)));
            CollectionSource.ItemsSource = options;
            CollectionSource.SelectedItem = options.Find(option => option.Id == source) ?? options[0];
            _model.UpdateFavorites(library.Document.Favorites);
            var count = library.Snapshot.Missing.Length;
            MissingButton.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            MissingLabel.Text = text.GetString("Albums_Missing") + " · " + count.ToString(CultureInfo.CurrentCulture);
            CollectionBar.Visibility = Visibility.Visible;
            UpdateCollectionActions();
        }
        finally
        {
            _settingSource = false;
        }
    }

    private void UpdateCollectionActions()
    {
        EditPhotoButton.Visibility = !_model.Multiple && _model.Current?.Kind is MediaKind.Image or MediaKind.Video
            ? Visibility.Visible : Visibility.Collapsed;
        if (_collections is not { } library || _collectionText is not { } text)
        {
            return;
        }

        var selected = _model.Selection;
        var starred = selected.Count != 0 && selected.All(e => _model.Favorites.Contains(e.Path));
        FavoriteIcon.Filled = starred;
        FavoriteLabel.Text = text.GetString(starred ? "Albums_Unfavorite" : "Albums_Favorite");
        FavoriteButton.ToolTip = FavoriteLabel.Text;
        FavoriteButton.IsEnabled = GroupButton.IsEnabled = _model.CanUse && !library.Protected;
        SyncButton.IsEnabled = !library.Protected;
        RotationButton.IsEnabled = (_model.Multiple ? selected.Count : _model.VisibleEntries.Count) >= 2;
    }

    private void CollectionBar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        FavoriteLabel.Visibility = GroupLabel.Visibility = SyncLabel.Visibility =
            width >= 908 ? Visibility.Visible : Visibility.Collapsed;
        MissingLabel.Visibility = width >= 755 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Source_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_settingSource && IsLoaded)
        {
            CollectionAction?.Invoke(GalleryCommand.Show, AlbumId);
        }
    }

    private void Collection_Click(object sender, RoutedEventArgs e)
    {
        if (_collections is not { } library || _collectionText is not { } text || !_model.CanEdit)
        {
            return;
        }

        if (sender == FavoriteButton || sender == SyncButton || sender == MissingButton || sender == RotationButton)
        {
            var action = sender == FavoriteButton ? GalleryCommand.Favorite
                : sender == SyncButton ? GalleryCommand.Sync
                : sender == MissingButton ? GalleryCommand.Missing
                : GalleryCommand.Slideshow;
            CollectionAction?.Invoke(action, AlbumId);
            return;
        }

        var menu = new ContextMenu
        {
            PlacementTarget = (UIElement)sender,
            Placement = PlacementMode.Bottom,
        };
        void Item(string label, GalleryCommand action, Guid? id = null)
        {
            var item = new MenuItem
            {
                Header = new System.Windows.Controls.TextBlock { Text = label, MaxWidth = 255, TextTrimming = TextTrimming.CharacterEllipsis },
                ToolTip = label,
            };
            item.Click += (_, _) => CollectionAction?.Invoke(action, id);
            _ = menu.Items.Add(item);
        }

        var album = library.Document.Albums.FirstOrDefault(a => a.Id == AlbumId);
        if (sender == GroupButton)
        {
            Item(text.GetString("Albums_CreateWithSelection"), GalleryCommand.CreateSelection);
            foreach (var group in library.Document.Albums.Where(a => a.Folder is null))
            {
                Item(group.Name, GalleryCommand.Add, group.Id);
            }

            if (album is { Folder: null })
            {
                _ = menu.Items.Add(new System.Windows.Controls.Separator());
                Item(text.GetString("Albums_RemoveFromGroup"), GalleryCommand.RemoveFromGroup, album.Id);
            }
        }
        else if (library.Protected)
        {
            Item(text.GetString("Albums_Reset"), GalleryCommand.Reset);
        }
        else
        {
            Item(text.GetString("Albums_New"), GalleryCommand.Create);
            if (album is not null)
            {
                Item(text.GetString("Albums_Rename"), GalleryCommand.Rename, album.Id);
                Item(text.GetString(album.Folder is null ? "Albums_Remove" : "Albums_Stop"), GalleryCommand.Forget, album.Id);
            }

            Item(text.GetString("Albums_MissingProfiles") + " · " + _missingProfileCount.ToString(CultureInfo.CurrentCulture),
                GalleryCommand.MissingProfiles);
        }

        menu.IsOpen = true;
    }
}
