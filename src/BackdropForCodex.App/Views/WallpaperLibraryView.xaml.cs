using System.Collections;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.Core.Media;

namespace BackdropForCodex.App.Views;

[DefaultProperty(nameof(ProfileItemsSource))]
public partial class WallpaperLibraryView : UserControl
{
    public const double ExpandedWidth = 224;
    public const double CompactWidth = 56;

    public bool AutoHideScrollBars { get; } = ReadScrollBarPreference();

    private static bool ReadScrollBarPreference()
    {
        try
        {
            return new Windows.UI.ViewManagement.UISettings().AutoHideScrollBars;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }

    private static readonly Thickness ExpandedGroupDividerInset = new(8, 16, 8, 16);
    private static readonly Thickness CompactGroupDividerInset = new(8, 10, 8, 10);

    public static readonly DependencyProperty ProfileItemsSourceProperty =
        DependencyProperty.Register(
            nameof(ProfileItemsSource),
            typeof(IEnumerable),
            typeof(WallpaperLibraryView),
            new PropertyMetadata(null));

    public static readonly DependencyProperty SelectedProfileProperty =
        DependencyProperty.Register(
            nameof(SelectedProfile),
            typeof(WallpaperProfileCardItem),
            typeof(WallpaperLibraryView),
            new FrameworkPropertyMetadata(
                null,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnSelectedProfileChanged));

    public static readonly DependencyProperty SourceItemsSourceProperty =
        DependencyProperty.Register(
            nameof(SourceItemsSource),
            typeof(IEnumerable),
            typeof(WallpaperLibraryView),
            new PropertyMetadata(null));

    public static readonly DependencyProperty SelectedSourceProperty =
        DependencyProperty.Register(
            nameof(SelectedSource),
            typeof(WallpaperSourceDescriptor),
            typeof(WallpaperLibraryView),
            new FrameworkPropertyMetadata(
                null,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty HasSourceDiscoveryFailuresProperty =
        DependencyProperty.Register(
            nameof(HasSourceDiscoveryFailures),
            typeof(bool),
            typeof(WallpaperLibraryView),
            new PropertyMetadata(false));

    public static readonly DependencyProperty WallpaperEngineProjectCountProperty =
        DependencyProperty.Register(
            nameof(WallpaperEngineProjectCount),
            typeof(int),
            typeof(WallpaperLibraryView),
            new PropertyMetadata(0));

    public static readonly DependencyProperty WallpaperEngineAvailabilityProperty =
        DependencyProperty.Register(
            nameof(WallpaperEngineAvailability),
            typeof(WallpaperSourceAvailability),
            typeof(WallpaperLibraryView),
            new PropertyMetadata(WallpaperSourceAvailability.NotLoaded));

    public static readonly DependencyProperty IsWallpaperEngineRefreshingProperty =
        DependencyProperty.Register(
            nameof(IsWallpaperEngineRefreshing),
            typeof(bool),
            typeof(WallpaperLibraryView),
            new PropertyMetadata(false));

    public static readonly DependencyProperty RecentItemsSourceProperty =
        DependencyProperty.Register(
            nameof(RecentItemsSource),
            typeof(IEnumerable),
            typeof(WallpaperLibraryView),
            new PropertyMetadata(null));

    public static readonly DependencyProperty SelectedRecentMediaProperty =
        DependencyProperty.Register(
            nameof(SelectedRecentMedia),
            typeof(RecentMediaItem),
            typeof(WallpaperLibraryView),
            new FrameworkPropertyMetadata(
                null,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnSelectedRecentMediaChanged));

    public static readonly DependencyProperty CreateProfileCommandProperty =
        RegisterCommand(nameof(CreateProfileCommand));

    public static readonly DependencyProperty DuplicateProfileCommandProperty =
        RegisterCommand(nameof(DuplicateProfileCommand));

    public static readonly DependencyProperty RenameProfileCommandProperty =
        RegisterCommand(nameof(RenameProfileCommand));

    public static readonly DependencyProperty DeleteProfileCommandProperty =
        RegisterCommand(nameof(DeleteProfileCommand));

    public static readonly DependencyProperty ChooseLocalMediaCommandProperty =
        RegisterCommand(nameof(ChooseLocalMediaCommand));

    public static readonly DependencyProperty RefreshSourcesCommandProperty =
        RegisterCommand(nameof(RefreshSourcesCommand));

    public static readonly DependencyProperty OpenRecentMediaCommandProperty =
        RegisterCommand(nameof(OpenRecentMediaCommand));

    public static readonly DependencyProperty RemoveRecentCommandProperty =
        RegisterCommand(nameof(RemoveRecentCommand));

    public static readonly DependencyProperty ClearRecentsCommandProperty =
        RegisterCommand(nameof(ClearRecentsCommand));

    public static readonly DependencyProperty CanEditProfilesProperty =
        DependencyProperty.Register(
            nameof(CanEditProfiles),
            typeof(bool),
            typeof(WallpaperLibraryView),
            new PropertyMetadata(true));

    public static readonly DependencyProperty CanChooseMediaProperty =
        DependencyProperty.Register(
            nameof(CanChooseMedia),
            typeof(bool),
            typeof(WallpaperLibraryView),
            new PropertyMetadata(true));

    public static readonly DependencyProperty IsCompactProperty =
        DependencyProperty.Register(
            nameof(IsCompact),
            typeof(bool),
            typeof(WallpaperLibraryView),
            new PropertyMetadata(false, OnIsCompactChanged));

    public static readonly RoutedEvent SelectedProfileChangedEvent =
        EventManager.RegisterRoutedEvent(
            nameof(SelectedProfileChanged),
            RoutingStrategy.Bubble,
            typeof(RoutedEventHandler),
            typeof(WallpaperLibraryView));

    public static readonly RoutedEvent SelectedRecentMediaChangedEvent =
        EventManager.RegisterRoutedEvent(
            nameof(SelectedRecentMediaChanged),
            RoutingStrategy.Bubble,
            typeof(RoutedEventHandler),
            typeof(WallpaperLibraryView));

    public static readonly RoutedEvent RecentMediaInvokedEvent =
        EventManager.RegisterRoutedEvent(
            nameof(RecentMediaInvoked),
            RoutingStrategy.Bubble,
            typeof(RoutedEventHandler),
            typeof(WallpaperLibraryView));

    public static readonly RoutedEvent SourceInvokedEvent =
        EventManager.RegisterRoutedEvent(
            nameof(SourceInvoked),
            RoutingStrategy.Bubble,
            typeof(RoutedEventHandler),
            typeof(WallpaperLibraryView));

    public static readonly RoutedEvent ChooseLocalMediaRequestedEvent =
        EventManager.RegisterRoutedEvent(
            nameof(ChooseLocalMediaRequested),
            RoutingStrategy.Bubble,
            typeof(RoutedEventHandler),
            typeof(WallpaperLibraryView));

    public static readonly RoutedEvent WallpaperEngineLibraryRequestedEvent =
        EventManager.RegisterRoutedEvent(
            nameof(WallpaperEngineLibraryRequested),
            RoutingStrategy.Bubble,
            typeof(RoutedEventHandler),
            typeof(WallpaperLibraryView));

    public WallpaperLibraryView()
    {
        InitializeComponent();
        Loaded += WallpaperLibraryView_Loaded;
        SizeChanged += (_, _) => SizeProfileList();
        ProfilesSection.ProfileList.PreviewMouseWheel += ProfileList_PreviewMouseWheel;
        ProfilesSection.ProfileList.AddHandler(
            ScrollViewer.ScrollChangedEvent,
            new ScrollChangedEventHandler((_, e) => _profileScroll = e.OriginalSource as ScrollViewer));
    }

    private ScrollViewer? _profileScroll;

    public event RoutedEventHandler? StudioRequested;

    public event RoutedEventHandler? GalleryRequested;

    public event RoutedEventHandler ProfileLibraryRequested
    {
        add => ProfilesSection.LibraryRequested += value;
        remove => ProfilesSection.LibraryRequested -= value;
    }

    public event RoutedEventHandler SelectedProfileChanged
    {
        add => AddHandler(SelectedProfileChangedEvent, value);
        remove => RemoveHandler(SelectedProfileChangedEvent, value);
    }

    public event RoutedEventHandler SelectedRecentMediaChanged
    {
        add => AddHandler(SelectedRecentMediaChangedEvent, value);
        remove => RemoveHandler(SelectedRecentMediaChangedEvent, value);
    }

    public event RoutedEventHandler RecentMediaInvoked
    {
        add => AddHandler(RecentMediaInvokedEvent, value);
        remove => RemoveHandler(RecentMediaInvokedEvent, value);
    }

    public event RoutedEventHandler SourceInvoked
    {
        add => AddHandler(SourceInvokedEvent, value);
        remove => RemoveHandler(SourceInvokedEvent, value);
    }

    public event RoutedEventHandler ChooseLocalMediaRequested
    {
        add => AddHandler(ChooseLocalMediaRequestedEvent, value);
        remove => RemoveHandler(ChooseLocalMediaRequestedEvent, value);
    }

    public event RoutedEventHandler WallpaperEngineLibraryRequested
    {
        add => AddHandler(WallpaperEngineLibraryRequestedEvent, value);
        remove => RemoveHandler(WallpaperEngineLibraryRequestedEvent, value);
    }

    public IEnumerable? ProfileItemsSource
    {
        get => (IEnumerable?)GetValue(ProfileItemsSourceProperty);
        set => SetValue(ProfileItemsSourceProperty, value);
    }

    public WallpaperProfileCardItem? SelectedProfile
    {
        get => (WallpaperProfileCardItem?)GetValue(SelectedProfileProperty);
        set => SetValue(SelectedProfileProperty, value);
    }

    public IEnumerable? SourceItemsSource
    {
        get => (IEnumerable?)GetValue(SourceItemsSourceProperty);
        set => SetValue(SourceItemsSourceProperty, value);
    }

    public WallpaperSourceDescriptor? SelectedSource
    {
        get => (WallpaperSourceDescriptor?)GetValue(SelectedSourceProperty);
        set => SetValue(SelectedSourceProperty, value);
    }

    public bool HasSourceDiscoveryFailures
    {
        get => (bool)GetValue(HasSourceDiscoveryFailuresProperty);
        set => SetValue(HasSourceDiscoveryFailuresProperty, value);
    }

    public int WallpaperEngineProjectCount
    {
        get => (int)GetValue(WallpaperEngineProjectCountProperty);
        set => SetValue(WallpaperEngineProjectCountProperty, value);
    }

    public WallpaperSourceAvailability WallpaperEngineAvailability
    {
        get => (WallpaperSourceAvailability)GetValue(WallpaperEngineAvailabilityProperty);
        set => SetValue(WallpaperEngineAvailabilityProperty, value);
    }

    public bool IsWallpaperEngineRefreshing
    {
        get => (bool)GetValue(IsWallpaperEngineRefreshingProperty);
        set => SetValue(IsWallpaperEngineRefreshingProperty, value);
    }

    public IEnumerable? RecentItemsSource
    {
        get => (IEnumerable?)GetValue(RecentItemsSourceProperty);
        set => SetValue(RecentItemsSourceProperty, value);
    }

    public RecentMediaItem? SelectedRecentMedia
    {
        get => (RecentMediaItem?)GetValue(SelectedRecentMediaProperty);
        set => SetValue(SelectedRecentMediaProperty, value);
    }

    public ICommand? CreateProfileCommand
    {
        get => GetCommand(CreateProfileCommandProperty);
        set => SetValue(CreateProfileCommandProperty, value);
    }

    public ICommand? DuplicateProfileCommand
    {
        get => GetCommand(DuplicateProfileCommandProperty);
        set => SetValue(DuplicateProfileCommandProperty, value);
    }

    public ICommand? RenameProfileCommand
    {
        get => GetCommand(RenameProfileCommandProperty);
        set => SetValue(RenameProfileCommandProperty, value);
    }

    public ICommand? DeleteProfileCommand
    {
        get => GetCommand(DeleteProfileCommandProperty);
        set => SetValue(DeleteProfileCommandProperty, value);
    }

    public ICommand? ChooseLocalMediaCommand
    {
        get => GetCommand(ChooseLocalMediaCommandProperty);
        set => SetValue(ChooseLocalMediaCommandProperty, value);
    }

    public ICommand? RefreshSourcesCommand
    {
        get => GetCommand(RefreshSourcesCommandProperty);
        set => SetValue(RefreshSourcesCommandProperty, value);
    }

    public ICommand? OpenRecentMediaCommand
    {
        get => GetCommand(OpenRecentMediaCommandProperty);
        set => SetValue(OpenRecentMediaCommandProperty, value);
    }

    public ICommand? RemoveRecentCommand
    {
        get => GetCommand(RemoveRecentCommandProperty);
        set => SetValue(RemoveRecentCommandProperty, value);
    }

    public ICommand? ClearRecentsCommand
    {
        get => GetCommand(ClearRecentsCommandProperty);
        set => SetValue(ClearRecentsCommandProperty, value);
    }

    public bool CanEditProfiles
    {
        get => (bool)GetValue(CanEditProfilesProperty);
        set => SetValue(CanEditProfilesProperty, value);
    }

    public bool CanChooseMedia
    {
        get => (bool)GetValue(CanChooseMediaProperty);
        set => SetValue(CanChooseMediaProperty, value);
    }

    public bool IsCompact
    {
        get => (bool)GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    public void FocusSelectedProfile() =>
        ProfilesSection.FocusSelectedProfile();

    public void FocusWallpaperEngineEntry() =>
        _ = (IsCompact
                ? CompactWallpaperEngineButton
                : ExpandedWallpaperEngineButton)
            .Focus();

    private static DependencyProperty RegisterCommand(string propertyName) =>
        DependencyProperty.Register(
            propertyName,
            typeof(ICommand),
            typeof(WallpaperLibraryView),
            new PropertyMetadata(null));

    private static void OnSelectedProfileChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs eventArgs)
    {
        _ = eventArgs;
        var view = (WallpaperLibraryView)dependencyObject;
        view.RaiseEvent(new RoutedEventArgs(SelectedProfileChangedEvent, view));
    }

    private static void OnSelectedRecentMediaChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs eventArgs)
    {
        _ = eventArgs;
        var view = (WallpaperLibraryView)dependencyObject;
        view.RaiseEvent(new RoutedEventArgs(SelectedRecentMediaChangedEvent, view));
    }

    private static void OnIsCompactChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs eventArgs)
    {
        _ = eventArgs;
        ((WallpaperLibraryView)dependencyObject).UpdateCompactState(useTransitions: true);
    }

    private ICommand? GetCommand(DependencyProperty property) =>
        (ICommand?)GetValue(property);

    private void WallpaperLibraryView_Loaded(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        UpdateCompactState(useTransitions: false);
    }

    private void Studio_Click(object sender, RoutedEventArgs e) => StudioRequested?.Invoke(this, e);

    private void Gallery_Click(object sender, RoutedEventArgs e) => GalleryRequested?.Invoke(this, e);

    private void SizeProfileList()
    {
        // Reserve space for sources and create. Start on whole cards even when the
        // list has hundreds of profiles. Pixel scrolling still works between cards.
        var chrome = IsCompact ? 348 : 310;
        var margin = WallpaperProfilesSection.CardMargin;
        var height = IsCompact ? WallpaperProfilesSection.CompactCardHeight : WallpaperProfilesSection.CardHeight;
        var row = height + margin.Top + margin.Bottom;
        var rows = Math.Floor((ActualHeight - chrome) / row);
        ProfilesSection.ProfileList.MaxHeight = row * (IsCompact
            ? Math.Clamp(rows, 2, 7)
            : Math.Clamp(rows, 1, 4));
    }

    private void ProfileList_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (RailScroll.ScrollableHeight <= 0 ||
            (_profileScroll is { } inner &&
             (e.Delta > 0 ? inner.VerticalOffset > 0 : inner.VerticalOffset < inner.ScrollableHeight)))
        {
            return;
        }

        // At either boundary pass the wheel on to the rest of the rail.
        e.Handled = true;
        RailScroll.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = Mouse.MouseWheelEvent,
            Source = RailScroll,
        });
    }

    private void UpdateCompactState(bool useTransitions)
    {
        if (RailLayout is null)
        {
            return;
        }

        var expanded = IsCompact ? Visibility.Collapsed : Visibility.Visible;
        var compact = IsCompact ? Visibility.Visible : Visibility.Collapsed;
        SetCurrentValue(WidthProperty, IsCompact ? CompactWidth : ExpandedWidth);
        ExpandedChooseMediaButton.Visibility = expanded;
        CompactChooseMediaButton.Visibility = compact;
        CompactGalleryButton.Visibility = compact;
        ExpandedStudioButton.Visibility = expanded;
        CompactStudioButton.Visibility = compact;
        ExpandedWallpaperEngineButton.Visibility = expanded;
        ExpandedWallpaperEngineRefreshButton.Visibility = expanded;
        ExpandedSourcesHeader.Visibility = expanded;
        CompactWallpaperEngineButton.Visibility = compact;
        SizeProfileList();

        // Compact mode uses dividers instead of group captions.
        ProfilesGroupDivider.Margin = IsCompact
            ? CompactGroupDividerInset
            : ExpandedGroupDividerInset;
        SourcesGroupDivider.Margin = ProfilesGroupDivider.Margin;
        _ = VisualStateManager.GoToElementState(
            RailLayout,
            IsCompact ? "Compact" : "Expanded",
            useTransitions);
    }

    private void ChooseLocalMedia_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        var command = ChooseLocalMediaCommand;
        if (command?.CanExecute(parameter: null) == true)
        {
            command.Execute(parameter: null);
        }

        RaiseEvent(new RoutedEventArgs(ChooseLocalMediaRequestedEvent, this));
        e.Handled = true;
    }

    private void WallpaperEngineLibrary_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        RaiseEvent(
            new RoutedEventArgs(
                WallpaperEngineLibraryRequestedEvent,
                this));
        e.Handled = true;
    }

    private void RecentsSection_RecentMediaInvoked(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        SetCurrentValue(
            SelectedRecentMediaProperty,
            RecentsSection.SelectedRecentMedia);
        RaiseEvent(new RoutedEventArgs(RecentMediaInvokedEvent, this));
    }
}
