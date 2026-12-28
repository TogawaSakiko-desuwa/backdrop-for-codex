using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.Core.Media;

namespace BackdropForCodex.App.Views;

public partial class LocalGalleryView : UserControl
{
    private readonly LocalGalleryViewModel _model;
    private bool _updating;

    internal LocalGalleryView(LocalGalleryViewModel model)
    {
        _model = model;
        InitializeComponent();
        DataContext = model;
        Loaded += View_Loaded;
        Unloaded += View_Unloaded;
        IsVisibleChanged += View_IsVisibleChanged;
        PreviewKeyDown += View_PreviewKeyDown;
    }

    internal event EventHandler? BackRequested;
    internal event EventHandler? BrowseRequested;
    internal event EventHandler? RefreshRequested;
    internal event EventHandler? UseRequested;
    internal event EventHandler? CreateRequested;
    internal event EventHandler? EditPhotoRequested;

    internal bool IsSorting => SortBox.IsDropDownOpen || CollectionSource.IsDropDownOpen;

    internal void FocusGallery()
    {
        if (GalleryList.HasItems && GalleryList.IsEnabled)
        {
            GalleryList.Focus();
        }
        else
        {
            BackButton.Focus();
        }
    }

    private void View_Loaded(object sender, RoutedEventArgs e)
    {
        _model.DisplayChanged += Model_DisplayChanged;
        _model.PropertyChanged += Model_PropertyChanged;
        UpdateItems();
        UpdateCollectionActions();
        RequestSelectedMedia();
    }

    private void View_Unloaded(object sender, RoutedEventArgs e)
    {
        _model.DisplayChanged -= Model_DisplayChanged;
        _model.PropertyChanged -= Model_PropertyChanged;
        StopReadingMedia();
    }

    private void Model_DisplayChanged(object? sender, EventArgs e) => UpdateItems();

    private void UpdateItems()
    {
        _updating = true;
        try
        {
            AllFilter.IsChecked = _model.Filter == MediaKind.None;
            ImageFilter.IsChecked = _model.Filter == MediaKind.Image;
            VideoFilter.IsChecked = _model.Filter == MediaKind.Video;
            SortBox.SelectedIndex = _model.NewestFirst ? 1 : 0;
            GalleryList.ShowItems(
                _model.VisibleEntries, _model.Multiple, _model.Current, _model.VisibleSelection);
        }
        finally
        {
            _updating = false;
        }
    }

    private void GalleryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && IsLoaded)
        {
            _model.UpdateSelection(
                e.AddedItems.OfType<LocalMediaEntry>(),
                e.RemovedItems.OfType<LocalMediaEntry>());
        }
    }

    private void GalleryList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (!_model.Multiple && _model.CanUse && e.ChangedButton == MouseButton.Left &&
            e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(GalleryList, source) is ListBoxItem { IsSelected: true })
        {
            e.Handled = true;
            UseRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void GalleryList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_model.Multiple && _model.CanUse && e.Key == Key.Space)
        {
            e.Handled = true;
            ShowLargePreview();
            return;
        }

        if (!_model.Multiple && _model.CanUse && e.Key == Key.Enter)
        {
            e.Handled = true;
            UseRequested?.Invoke(this, EventArgs.Empty);
        }
        else if (_model.Multiple && e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            _model.SelectVisible();
        }
    }

    private void Tiles_SizeChanged(object sender, SizeChangedEventArgs e) =>
        GalleryListBox.SizeTiles(sender, e);

    private void Filter_Click(object sender, RoutedEventArgs e) =>
        _model.Filter = sender == ImageFilter ? MediaKind.Image :
            sender == VideoFilter ? MediaKind.Video : MediaKind.None;

    private void SortBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && IsLoaded)
        {
            _model.NewestFirst = SortBox.SelectedIndex == 1;
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);

    private void Browse_Click(object sender, RoutedEventArgs e) => BrowseRequested?.Invoke(this, EventArgs.Empty);

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshRequested?.Invoke(this, EventArgs.Empty);

    private void Select_Click(object sender, RoutedEventArgs e) => _model.Multiple = !_model.Multiple;

    private void SelectAll_Click(object sender, RoutedEventArgs e) => _model.SelectVisible();

    private void Clear_Click(object sender, RoutedEventArgs e) => _model.ClearSelection();

    private void Shuffle_Click(object sender, RoutedEventArgs e) => _model.PickAnother();

    private void Create_Click(object sender, RoutedEventArgs e) => CreateRequested?.Invoke(this, EventArgs.Empty);

    private void EditPhoto_Click(object sender, RoutedEventArgs e) => EditPhotoRequested?.Invoke(this, EventArgs.Empty);

    private void GalleryFooter_SizeChanged(object sender, SizeChangedEventArgs e) =>
        PreviewLabel.Visibility = EditPhotoLabel.Visibility =
            e.NewSize.Width >= 740 ? Visibility.Visible : Visibility.Collapsed;

    private void Use_Click(object sender, RoutedEventArgs e)
    {
        if (_model.Multiple)
        {
            CreateRequested?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            UseRequested?.Invoke(this, EventArgs.Empty);
        }
    }
}
