using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BackdropForCodex.App.ViewModels;

namespace BackdropForCodex.App.Views;

public partial class ProfileLibraryView : UserControl
{
    private readonly ProfileLibraryViewModel _model;
    private readonly Action<Exception> _report;
    private readonly bool _light;
    private bool _updating;
    private bool _refreshQueued;

    internal ProfileLibraryView(ProfileLibraryViewModel model, bool light, Action<Exception> report)
    {
        _model = model;
        _report = report;
        _light = light;
        InitializeComponent();
        DataContext = _model;
        Loaded += View_Loaded;
        Unloaded += View_Unloaded;
    }

    internal event EventHandler? BackRequested;
    internal event EventHandler? ProfileOpened;
    internal event EventHandler? LocateRequested;

    private void View_Loaded(object sender, RoutedEventArgs e)
    {
        _model.DisplayChanged += Model_DisplayChanged;
        _model.Workspace.ProfileCards.CollectionChanged += Cards_Changed;
        _model.Workspace.PropertyChanged += Workspace_Changed;
        UpdateItems();
        ProfileList.Focus();
    }

    private void View_Unloaded(object sender, RoutedEventArgs e)
    {
        _model.DisplayChanged -= Model_DisplayChanged;
        _model.Workspace.ProfileCards.CollectionChanged -= Cards_Changed;
        _model.Workspace.PropertyChanged -= Workspace_Changed;
        LookStrip.ItemsSource = null;
    }

    private void Cards_Changed(object? sender, NotifyCollectionChangedEventArgs e) => ScheduleRefresh();

    private void Workspace_Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.ConfigurationState))
        {
            ScheduleRefresh();
        }
    }

    private void ScheduleRefresh()
    {
        if (_refreshQueued)
        {
            return;
        }

        _refreshQueued = true;
        _ = Dispatcher.InvokeAsync(() =>
        {
            _refreshQueued = false;
            if (IsLoaded)
            {
                _model.Refresh();
            }
        }, DispatcherPriority.DataBind);
    }

    private void Model_DisplayChanged(object? sender, EventArgs e) => UpdateItems();

    private void UpdateItems()
    {
        CloseLookStrip();
        _updating = true;
        try
        {
            AllFilter.IsChecked = _model.Filter == ProfileFilter.All;
            ImageFilter.IsChecked = _model.Filter == ProfileFilter.Image;
            VideoFilter.IsChecked = _model.Filter == ProfileFilter.Video;
            DynamicFilter.IsChecked = _model.Filter == ProfileFilter.Dynamic;
            MissingFilter.IsChecked = _model.Filter == ProfileFilter.Missing;
            ProfileList.ShowItems(
                _model.VisibleEntries, _model.Multiple, _model.Current, _model.VisibleSelection);
        }
        finally
        {
            _updating = false;
        }
    }

    private void Tiles_SizeChanged(object sender, SizeChangedEventArgs e) => GalleryListBox.SizeTiles(sender, e);

    private void ProfileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && IsLoaded)
        {
            CloseLookStrip();
            _model.UpdateSelection(
                e.AddedItems.OfType<ProfileLibraryItem>(), e.RemovedItems.OfType<ProfileLibraryItem>());
        }
    }

    private void ProfileList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_model.CanUse && e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(ProfileList, source) is ListBoxItem { IsSelected: true })
        {
            e.Handled = true;
            OpenCurrent();
        }
    }

    private void ProfileList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_model.CanUse && e.Key == Key.Enter)
        {
            e.Handled = true;
            OpenCurrent();
        }
        else if (_model.Multiple && e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            _model.SelectVisible();
        }
    }

    private void Filter_Click(object sender, RoutedEventArgs e) =>
        _model.Filter = sender == ImageFilter ? ProfileFilter.Image :
            sender == VideoFilter ? ProfileFilter.Video :
            sender == DynamicFilter ? ProfileFilter.Dynamic :
            sender == MissingFilter ? ProfileFilter.Missing : ProfileFilter.All;

    private void Back_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);

    private void Select_Click(object sender, RoutedEventArgs e) => _model.Multiple = !_model.Multiple;

    private void SelectAll_Click(object sender, RoutedEventArgs e) => _model.SelectVisible();

    private void Clear_Click(object sender, RoutedEventArgs e) => _model.ClearSelection();

    private void Use_Click(object sender, RoutedEventArgs e) => OpenCurrent();

    private void Locate_Click(object sender, RoutedEventArgs e)
    {
        if (_model.CanEdit && _model.CanRelink)
        {
            CloseLookStrip();
            LocateRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OpenCurrent()
    {
        try
        {
            if (_model.UseCurrent())
            {
                ProfileOpened?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception exception)
        {
            _report(exception);
        }
    }

    private void Front_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_model.Workspace.MoveProfilesToFront(_model.Selection))
            {
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (IsLoaded && ProfileList.Items.Count > 0)
                    {
                        ProfileList.ScrollIntoView(ProfileList.Items[0]);
                    }
                }, DispatcherPriority.Loaded);
            }
        }
        catch (Exception exception)
        {
            _report(exception);
        }
    }

    private async void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (!_model.CanUse || _model.Current is not { } current)
        {
            return;
        }

        try
        {
            CloseLookStrip();
            await _model.Workspace.RenameProfileCommand.ExecuteAsync(current.Card);
            ProfileList.Focus();
        }
        catch (Exception exception)
        {
            _report(exception);
        }
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            CloseLookStrip();
            if (_model.CanRemove && await _model.Workspace.RemoveProfilesAsync(_model.Selection))
            {
                _model.Multiple = false;
                ProfileList.Focus();
            }
        }
        catch (Exception exception)
        {
            _report(exception);
        }
    }

    internal bool CloseLookStrip()
    {
        if (LookStrip.Visibility != Visibility.Visible)
        {
            return false;
        }

        if (LookStrip.IsKeyboardFocusWithin)
        {
            LookButton.Focus();
        }

        LookStrip.Visibility = Visibility.Collapsed;
        LookStrip.ItemsSource = null;
        return true;
    }

    private void Look_Click(object sender, RoutedEventArgs e)
    {
        if (CloseLookStrip() || !_model.HasSelection)
        {
            return;
        }

        try
        {
            var selection = _model.Selection;
            var profiles = _model.Workspace.ConfigurationState.Draft.Profiles
                .Where(item => selection.Contains(item.ProfileId)).ToArray();
            var image = ProfileList.SelectedItems.OfType<ProfileLibraryItem>()
                .Select(item => ProfileList.ItemContainerGenerator.ContainerFromItem(item))
                .OfType<ListBoxItem>().Select(FindThumbnail)
                .FirstOrDefault(thumbnail => thumbnail is { HasImage: true });
            LookStrip.ItemsSource = ReadabilitySample.CreateForProfiles(
                _model.Workspace.GetProfileLooks(), profiles, image, _light);
            LookStrip.Visibility = Visibility.Visible;
            LookStrip.UpdateLayout();
            LookStrip.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }
        catch (Exception exception)
        {
            _report(exception);
        }

        static MediaThumbnail? FindThumbnail(DependencyObject node)
        {
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
            {
                var child = VisualTreeHelper.GetChild(node, index);
                if (child is MediaThumbnail thumbnail)
                {
                    return thumbnail;
                }

                if (FindThumbnail(child) is { } nested)
                {
                    return nested;
                }
            }

            return null;
        }
    }

    private void UseLook_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ReadabilitySample sample } || !CloseLookStrip())
        {
            return;
        }

        try
        {
            _model.Workspace.ApplyProfileLook(_model.Selection, sample.Preset);
        }
        catch (Exception exception)
        {
            _report(exception);
        }
    }
}
