using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using BackdropForCodex.App.Models;
using BackdropForCodex.App.Services.Media;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;
using Wpf.Ui.Appearance;

namespace BackdropForCodex.App.Views;

/// <summary>
/// Renders media through the safe preview boundary and translates direct manipulation into
/// normalized wallpaper focus requests.
/// </summary>
public sealed partial class WallpaperPreviewView : UserControl
{
    internal const double PreviewDesignWidth = 960;
    internal const double PreviewDesignHeight = 540;

    private static readonly DependencyPropertyKey ViewportRatioPropertyKey =
        DependencyProperty.RegisterReadOnly(nameof(ViewportRatio), typeof(double), typeof(WallpaperPreviewView),
            new PropertyMetadata(PreviewDesignWidth / PreviewDesignHeight));

    public static readonly DependencyProperty ViewportRatioProperty = ViewportRatioPropertyKey.DependencyProperty;
    private Size _selectedViewport = new(PreviewDesignWidth, PreviewDesignHeight);
    private double _minimumHeight = 220;
    internal const double IdleFocusIndicatorOpacity = 0.58;

    public static readonly DependencyProperty MediaReferenceProperty =
        DependencyProperty.Register(
            nameof(MediaReference),
            typeof(MediaReference),
            typeof(WallpaperPreviewView),
            new PropertyMetadata(null, PreviewMediaPropertyChanged));

    public static readonly DependencyProperty MediaRevisionProperty =
        DependencyProperty.Register(
            nameof(MediaRevision),
            typeof(long),
            typeof(WallpaperPreviewView),
            new PropertyMetadata(0L, PreviewMediaPropertyChanged));

    public static readonly DependencyProperty MediaPathProperty =
        DependencyProperty.Register(
            nameof(MediaPath),
            typeof(string),
            typeof(WallpaperPreviewView),
            new PropertyMetadata(null, PreviewMediaPropertyChanged));

    public static readonly DependencyProperty MediaKindProperty =
        DependencyProperty.Register(
            nameof(MediaKind),
            typeof(MediaKind),
            typeof(WallpaperPreviewView),
            new PropertyMetadata(MediaKind.None, PreviewMediaPropertyChanged));

    public static readonly DependencyProperty FitProperty =
        DependencyProperty.Register(
            nameof(Fit),
            typeof(WallpaperFit),
            typeof(WallpaperPreviewView),
            new PropertyMetadata(WallpaperFit.Cover, PreviewLayoutPropertyChanged));

    public static readonly DependencyProperty FocusXProperty =
        DependencyProperty.Register(
            nameof(FocusX),
            typeof(double),
            typeof(WallpaperPreviewView),
            new PropertyMetadata(0.5, PreviewLayoutPropertyChanged));

    public static readonly DependencyProperty FocusYProperty =
        DependencyProperty.Register(
            nameof(FocusY),
            typeof(double),
            typeof(WallpaperPreviewView),
            new PropertyMetadata(0.5, PreviewLayoutPropertyChanged));

    public static readonly DependencyProperty CanAdjustFocusProperty =
        DependencyProperty.Register(
            nameof(CanAdjustFocus),
            typeof(bool),
            typeof(WallpaperPreviewView),
            new PropertyMetadata(false, CanAdjustFocusPropertyChanged));

    public static readonly DependencyProperty IsPlaybackPausedProperty =
        DependencyProperty.Register(
            nameof(IsPlaybackPaused),
            typeof(bool),
            typeof(WallpaperPreviewView),
            new PropertyMetadata(false, PlaybackPropertyChanged));

    public static readonly DependencyProperty DarkOverlayProperty =
        DependencyProperty.Register(
            nameof(DarkOverlay),
            typeof(double),
            typeof(WallpaperPreviewView),
            new PropertyMetadata(0.30, OverlayPropertyChanged));

    public static readonly DependencyProperty LightOverlayProperty =
        DependencyProperty.Register(
            nameof(LightOverlay),
            typeof(double),
            typeof(WallpaperPreviewView),
            new PropertyMetadata(0.18, OverlayPropertyChanged));

    private readonly DispatcherTimer _focusFadeTimer;
    private readonly ISafeMediaPreviewService _previewMedia;
    private readonly IWallpaperThumbnailPreviewService _thumbnailPreview;
    private DirectMediaPreview? _previewLease;
    private CancellationTokenSource? _directRequest;
    private CancellationTokenSource? _thumbnailCancellation;
    private bool _glassClipUpdatePending;
    private bool _isDraggingFocus;
    private bool _isThemeSubscribed;
    private bool _mediaRefreshPending;
    private bool _videoPreviewSelected;
    private bool _previewMediaReady;
    private bool _reducedMotion;
    private double _previewMediaWidth;
    private double _previewMediaHeight;
    private MediaReference? _previewReference;
    private MediaKind _previewKind;

    public WallpaperPreviewView()
        : this(AppWallpaperSources.Preview, AppWallpaperSources.Thumbnails)
    {
    }

    public WallpaperPreviewView(ISafeMediaPreviewService previewMedia)
        : this(previewMedia, AppWallpaperSources.Thumbnails)
    {
    }

    public WallpaperPreviewView(
        ISafeMediaPreviewService previewMedia,
        IWallpaperThumbnailPreviewService thumbnailPreview)
    {
        _previewMedia =
            previewMedia ?? throw new ArgumentNullException(nameof(previewMedia));
        _thumbnailPreview = thumbnailPreview ??
            throw new ArgumentNullException(nameof(thumbnailPreview));
        InitializeComponent();
        PreviewCard.Width = PreviewDesignWidth;
        PreviewCard.Height = PreviewDesignHeight;
        _focusFadeTimer = new DispatcherTimer(
            TimeSpan.FromMilliseconds(850),
            DispatcherPriority.Background,
            FocusFadeTimer_Tick,
            Dispatcher);
        _focusFadeTimer.Stop();
        Loaded += WallpaperPreviewView_Loaded;
    }

    public event EventHandler<WallpaperFocusChangeRequestedEventArgs>? FocusChangeRequested;

    internal event Action<ArtworkPattern?>? StudioRequested;

    public event RoutedEventHandler? OpenFileRequested;

    private async void EmptyPreview_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true || RidgesArt.ImageSource is not null)
        {
            return;
        }

        try
        {
            RidgesArt.ImageSource = await ArtworkThumbnails.GetAsync(ArtworkPattern.Ridges);
            SilkArt.ImageSource = await ArtworkThumbnails.GetAsync(ArtworkPattern.Silk);
            AuroraArt.ImageSource = await ArtworkThumbnails.GetAsync(ArtworkPattern.Aurora);
        }
        catch (Exception)
        {
            // Keep both actions available even on a system unable to create thumbnails.
            RidgesSample.Visibility = SilkSample.Visibility = AuroraSample.Visibility = Visibility.Collapsed;
        }
    }

    private void Sample_Click(object sender, RoutedEventArgs e) =>
        StudioRequested?.Invoke(sender == RidgesSample
            ? ArtworkPattern.Ridges
            : sender == SilkSample ? ArtworkPattern.Silk : ArtworkPattern.Aurora);

    private void OpenStudio_Click(object sender, RoutedEventArgs e) => StudioRequested?.Invoke(null);

    private void OpenFile_Click(object sender, RoutedEventArgs e) => OpenFileRequested?.Invoke(this, e);

    /// <summary>
    /// The sampled wallpaper layer (media plus theme veil) without the Codex mock, for the
    /// stage's ambient field.
    /// </summary>
    public Visual PreviewBackdropVisual => BackdropSource;

    public MediaReference? MediaReference
    {
        get => ((MediaReference?)GetValue(MediaReferenceProperty))?.Snapshot();
        set => SetValue(MediaReferenceProperty, value?.Snapshot());
    }

    public long MediaRevision
    {
        get => (long)GetValue(MediaRevisionProperty);
        set => SetValue(MediaRevisionProperty, value);
    }

    /// <summary>
    /// Compatibility surface for local-file callers. Production bindings use
    /// <see cref="MediaReference"/> so provider identifiers are never interpreted as paths.
    /// </summary>
    public string? MediaPath
    {
        get => (string?)GetValue(MediaPathProperty);
        set => SetValue(MediaPathProperty, value);
    }

    public MediaKind MediaKind
    {
        get => (MediaKind)GetValue(MediaKindProperty);
        set => SetValue(MediaKindProperty, value);
    }

    public WallpaperFit Fit
    {
        get => (WallpaperFit)GetValue(FitProperty);
        set => SetValue(FitProperty, value);
    }

    public double FocusX
    {
        get => (double)GetValue(FocusXProperty);
        set => SetValue(FocusXProperty, value);
    }

    public double FocusY
    {
        get => (double)GetValue(FocusYProperty);
        set => SetValue(FocusYProperty, value);
    }

    public bool CanAdjustFocus
    {
        get => (bool)GetValue(CanAdjustFocusProperty);
        set => SetValue(CanAdjustFocusProperty, value);
    }

    public bool IsPlaybackPaused
    {
        get => (bool)GetValue(IsPlaybackPausedProperty);
        set => SetValue(IsPlaybackPausedProperty, value);
    }

    public double DarkOverlay
    {
        get => (double)GetValue(DarkOverlayProperty);
        set => SetValue(DarkOverlayProperty, value);
    }

    public double LightOverlay
    {
        get => (double)GetValue(LightOverlayProperty);
        set => SetValue(LightOverlayProperty, value);
    }

    public double SurfaceMinimumHeight
    {
        get => _minimumHeight;
        set
        {
            _minimumHeight = Math.Max(0, value);
            UpdateHostMinimum();
        }
    }

    public double ViewportRatio => (double)GetValue(ViewportRatioProperty);

    internal Size SelectedViewport => _selectedViewport;

    internal void SelectViewport(Size size)
    {
        _selectedViewport = size;
        UpdateViewport();
    }

    private void UpdateViewport()
    {
        // The empty artwork picker always keeps its original canvas.
        var size = HasMediaPreview ? _selectedViewport : new Size(PreviewDesignWidth, PreviewDesignHeight);
        if (PreviewCard.Width == size.Width && PreviewCard.Height == size.Height)
        {
            return;
        }

        var portrait = size.Width < size.Height;
        PreviewRail.Visibility = portrait ? Visibility.Collapsed : Visibility.Visible;
        PreviewRailColumn.Width = new GridLength(portrait ? 0 : 200);
        PreviewRailGutter.Width = new GridLength(portrait ? 0 : 8);
        PreviewCard.Width = size.Width;
        PreviewCard.Height = size.Height;
        SetValue(ViewportRatioPropertyKey, size.Width / size.Height);
        UpdateHostMinimum();
    }

    private void UpdateHostMinimum() =>
        PreviewHost.MinHeight = ViewportRatio > PreviewDesignWidth / PreviewDesignHeight ? 0 : _minimumHeight;

    public void SetDropTargetVisible(bool isVisible) =>
        DropOverlay.Visibility = isVisible && StudioFrame is null ? Visibility.Visible : Visibility.Collapsed;

    public void ShowCurrentFocus()
    {
        if (!CanAdjustFocus || StudioFrame is not null)
        {
            return;
        }

        _ = FocusInteractionSurface.Focus();
        ShowFocusIndicator(scheduleFade: true);
    }

    public void ReleaseMedia()
    {
        DisconnectThemeNotifications();
        _focusFadeTimer.Stop();
        StopAndClearPreview();
        _previewReference = null;
        _previewKind = MediaKind.None;
    }

    private static void PreviewMediaPropertyChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs eventArgs)
    {
        var view = (WallpaperPreviewView)dependencyObject;
        if (eventArgs.Property == MediaRevisionProperty)
        {
            view._previewReference = null;
        }

        view.ScheduleMediaRefresh();
    }

    private static void PreviewLayoutPropertyChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs eventArgs)
    {
        _ = eventArgs;
        var preview = (WallpaperPreviewView)dependencyObject;
        preview.ApplyPreviewLayout();
        preview.UpdateFocusIndicatorPosition();
    }

    private static void CanAdjustFocusPropertyChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs eventArgs)
    {
        var preview = (WallpaperPreviewView)dependencyObject;
        if (eventArgs.NewValue is false)
        {
            preview.EndFocusDrag();
            preview.HideFocusIndicator();
            return;
        }

        preview.ShowIdleFocusIndicator();
    }

    private static void PlaybackPropertyChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs eventArgs)
    {
        _ = eventArgs;
        ((WallpaperPreviewView)dependencyObject).SynchronizePreviewPlayback();
    }

    private static void OverlayPropertyChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs eventArgs)
    {
        _ = eventArgs;
        ((WallpaperPreviewView)dependencyObject).UpdatePreviewThemeOverlay();
    }

    private void WallpaperPreviewView_Loaded(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (!_isThemeSubscribed)
        {
            ApplicationThemeManager.Changed += ApplicationThemeManager_Changed;
            _isThemeSubscribed = true;
        }

        RefreshMedia();
        UpdatePreviewThemeOverlay();
        SynchronizePreviewPlayback();
        ScheduleGlassClipUpdate();
    }

    private void WallpaperPreviewView_Unloaded(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        ReleaseMedia();
    }

    private void WallpaperPreviewView_IsVisibleChanged(
        object sender,
        DependencyPropertyChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (_showingStudio)
        {
            RefreshStudioSample();
        }

        SynchronizePreviewPlayback();
    }

    private void ScheduleMediaRefresh()
    {
        if (!IsLoaded || _mediaRefreshPending || StudioFrame is not null)
        {
            return;
        }

        _mediaRefreshPending = true;
        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.DataBind,
            () =>
            {
                _mediaRefreshPending = false;
                if (IsLoaded)
                {
                    RefreshMedia();
                }
            });
    }

    private void RefreshMedia()
    {
        if (StudioFrame is { } frame)
        {
            ShowStudioFrame(frame);
            return;
        }

        MediaReference? reference;
        try
        {
            reference = CreateRequestedReference();
        }
        catch (Exception exception) when (IsControlledPreviewException(exception))
        {
            _previewReference = null;
            _previewKind = MediaKind.None;
            ShowPreviewUnavailable();
            return;
        }

        var kind = reference?.LastKnownKind ?? MediaKind.None;
        if (Equals(_previewReference, reference) &&
            _previewKind == kind)
        {
            return;
        }

        _previewReference = reference;
        _previewKind = kind;
        var direct = kind is MediaKind.Image or MediaKind.Video;
        StopAndClearPreview(replacingMedia: direct);
        if (reference is null)
        {
            return;
        }

        if (direct)
        {
            _ = LoadDirectPreviewAsync(reference);
        }
        else if (reference.LastKnownContentKind is WallpaperContentKind.Scene or WallpaperContentKind.Web)
        {
            BeginStaticThumbnailPreview(reference);
        }
        else
        {
            ShowPreviewUnavailable();
        }
    }

    private async Task LoadDirectPreviewAsync(MediaReference reference)
    {
        using var request = new CancellationTokenSource();
        _directRequest = request;
        DirectMediaPreview? pending = null;
        try
        {
            pending = await DirectMediaPreview.ReadAsync(_previewMedia, reference, 1600, request.Token);
            if (_directRequest != request || !Equals(_previewReference, reference))
            {
                return;
            }

            if (pending.Video is { } video)
            {
                VideoPreview.Source = video;
                VideoPreview.Position = TimeSpan.Zero;
                VideoPreview.Visibility = Visibility.Visible;
                _videoPreviewSelected = true;
                _previewLease = pending;
                pending = null;
                SetPreviewFallbackBounds(VideoPreview);
                SetPreviewAvailable(true);
                UpdatePreviewThemeOverlay();
                SynchronizePreviewPlayback();
                return;
            }

            if (pending.Image is not { } bitmap)
            {
                ShowPreviewUnavailable();
                return;
            }

            ImagePreview.Source = bitmap;
            ImagePreview.Visibility = Visibility.Visible;
            SetPreviewAvailable(true);
            _previewMediaWidth = bitmap.PixelWidth;
            _previewMediaHeight = bitmap.PixelHeight;
            _previewMediaReady = true;
            ApplyPreviewLayout();
            ShowIdleFocusIndicator();
            UpdatePreviewThemeOverlay();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            // Another source was chosen or the view was unloaded.
        }
        catch (Exception exception) when (
            IsUnavailablePreviewException(exception) || IsControlledPreviewException(exception) ||
            exception is InvalidOperationException or WallpaperEngineProjectUnavailableException)
        {
            if (_directRequest == request)
            {
                ShowPreviewUnavailable();
            }
        }
        finally
        {
            DisposePreviewLease(pending);
            if (_directRequest == request)
            {
                _directRequest = null;
            }
        }
    }

    private void PreviewSurface_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        ScheduleGlassClipUpdate();
    }

    private void ScheduleGlassClipUpdate()
    {
        if (_glassClipUpdatePending)
        {
            return;
        }

        _glassClipUpdatePending = true;
        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            () =>
            {
                _glassClipUpdatePending = false;
                UpdateGlassClipGeometry();
            });
    }

    private void UpdateGlassClipGeometry()
    {
        var geometry = new GeometryGroup
        {
            FillRule = FillRule.Nonzero,
        };
        var groups = new Dictionary<double, GeometryGroup>();
        Border[] glassSurfaces =
        [
            LeftGlassSurface,
            TopBarGlassSurface,
            MessageGlassSurface,
            ComposerGlassSurface,
        ];
        foreach (var surface in glassSurfaces)
        {
            // WPF can retain the last layout bounds of a collapsed ancestor.
            if (surface == LeftGlassSurface && PreviewRail.Visibility == Visibility.Collapsed)
            {
                continue;
            }

            if (surface.ActualWidth <= 0 || surface.ActualHeight <= 0)
            {
                continue;
            }

            var bounds = surface
                .TransformToAncestor(PreviewSurface)
                .TransformBounds(new Rect(surface.RenderSize));
            var radius = Math.Min(
                surface.CornerRadius.TopLeft,
                Math.Min(bounds.Width, bounds.Height) / 2);
            var pane = new RectangleGeometry(bounds, radius, radius);
            geometry.Children.Add(pane);
            var blur = (surface == LeftGlassSurface ? Appearance?.Sidebar :
                surface == MessageGlassSurface ? Appearance?.Conversation :
                surface == ComposerGlassSurface ? Appearance?.Composer : null)?.BlurPx ?? SharedBlur;
            if (!groups.TryGetValue(blur, out var group))
            {
                groups.Add(blur, group = new() { FillRule = FillRule.Nonzero });
            }

            group.Children.Add(pane);
        }

        if (geometry.CanFreeze)
        {
            geometry.Freeze();
        }

        _glassGeometry = geometry;
        UpdateBlurLayers(groups);
        UpdateComparisonClips();
    }

    private void MediaViewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (!_previewMediaReady &&
            _videoPreviewSelected &&
            VideoPreview.Source is not null)
        {
            SetPreviewFallbackBounds(VideoPreview);
        }

        ApplyPreviewLayout();
        UpdateFocusIndicatorPosition();
    }

    private bool IsCurrentVideo => _videoPreviewSelected &&
        _previewLease?.Video is { } source && source == VideoPreview.Source;

    private void VideoPreview_MediaOpened(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (!IsCurrentVideo)
        {
            return;
        }

        _previewMediaWidth = VideoPreview.NaturalVideoWidth;
        _previewMediaHeight = VideoPreview.NaturalVideoHeight;
        _previewMediaReady =
            _previewMediaWidth > 0 &&
            _previewMediaHeight > 0;
        if (_previewMediaReady)
        {
            ApplyPreviewLayout();
            ShowIdleFocusIndicator();
            _ = Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
            {
                if (IsCurrentVideo && _previewMediaReady)
                {
                    AnalyzeWallpaper(true);
                }
            });
        }

        if (_reducedMotion)
        {
            try
            {
                VideoPreview.Pause();
            }
            catch (InvalidOperationException)
            {
                // The media graph closed between MediaOpened and the reduced-motion pause.
            }
        }
    }

    private void VideoPreview_MediaEnded(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (!IsCurrentVideo)
        {
            return;
        }

        try
        {
            VideoPreview.Position = TimeSpan.Zero;
            SynchronizePreviewPlayback();
        }
        catch (Exception exception) when (IsControlledPreviewException(exception))
        {
            ShowPreviewFailure();
        }
    }

    private void VideoPreview_MediaFailed(object sender, ExceptionRoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (IsCurrentVideo)
        {
            ShowPreviewUnavailable();
        }
    }

    private void ApplyPreviewLayout()
    {
        if (!_previewMediaReady)
        {
            return;
        }

        var layoutKind = StaticPreviewPill.Visibility == Visibility.Visible
            ? MediaKind.Image
            : _previewKind;
        var plan = MediaPreviewLayout.CalculateForMedia(
            layoutKind,
            MediaViewport.ActualWidth,
            MediaViewport.ActualHeight,
            _previewMediaWidth,
            _previewMediaHeight,
            Fit,
            FocusX,
            FocusY);
        if (plan.IsEmpty)
        {
            return;
        }

        FrameworkElement previewElement = plan.MediaKind == MediaKind.Video
            ? VideoPreview
            : ImagePreview;
        var placement = plan.Placement;
        previewElement.Width = placement.Width;
        previewElement.Height = placement.Height;
        Canvas.SetLeft(previewElement, placement.OffsetX);
        Canvas.SetTop(previewElement, placement.OffsetY);
    }

    private void SetPreviewFallbackBounds(FrameworkElement previewElement)
    {
        previewElement.Width = Math.Max(0, MediaViewport.ActualWidth);
        previewElement.Height = Math.Max(0, MediaViewport.ActualHeight);
        Canvas.SetLeft(previewElement, 0);
        Canvas.SetTop(previewElement, 0);
    }

    private void ApplicationThemeManager_Changed(
        ApplicationTheme currentApplicationTheme,
        Color systemAccent)
    {
        _ = currentApplicationTheme;
        _ = systemAccent;
        if (Dispatcher.CheckAccess())
        {
            UpdatePreviewThemeOverlay();
            return;
        }

        _ = Dispatcher.BeginInvoke(UpdatePreviewThemeOverlay);
    }

    private void SynchronizePreviewPlayback()
    {
        if (!_videoPreviewSelected || VideoPreview.Source is null)
        {
            return;
        }

        _reducedMotion = !SystemParameters.ClientAreaAnimation;
        try
        {
            if (IsVisible && !IsPlaybackPaused && !_reducedMotion)
            {
                VideoPreview.Play();
            }
            else
            {
                VideoPreview.Pause();
            }
        }
        catch (Exception exception) when (IsControlledPreviewException(exception))
        {
            ShowPreviewFailure();
        }
    }

    private void StopAndClearPreview(bool replacingMedia = false)
    {
        _videoPreviewSelected = false;
        var direct = _directRequest;
        _directRequest = null;
        direct?.Cancel();
        var thumbnailCancellation = Interlocked.Exchange(
            ref _thumbnailCancellation,
            null);
        if (thumbnailCancellation is not null)
        {
            thumbnailCancellation.Cancel();
            thumbnailCancellation.Dispose();
        }

        try
        {
            if (VideoPreview.Source is not null)
            {
                VideoPreview.Stop();
                VideoPreview.Source = null;
            }
        }
        catch (Exception exception) when (IsControlledPreviewException(exception))
        {
            // The media graph may already be torn down or may have rejected malformed media.
        }
        finally
        {
            var previewLease = Interlocked.Exchange(ref _previewLease, null);
            DisposePreviewLease(previewLease);
        }

        ImagePreview.Source = null;
        ImagePreview.Visibility = Visibility.Collapsed;
        VideoPreview.Visibility = Visibility.Collapsed;
        // A replacement should not flash the start artwork or close an expanded
        // preview. Only an actual empty or failed selection dismisses the tools.
        if (!replacingMedia)
        {
            SetPreviewAvailable(false);
        }

        if (_showingStudio)
        {
            ClearStudioFrame();
        }

        EmptyPreview.Visibility = replacingMedia ? Visibility.Collapsed : Visibility.Visible;
        UnavailablePreview.Visibility = Visibility.Collapsed;
        StaticPreviewPill.Visibility = Visibility.Collapsed;
        _previewMediaWidth = 0;
        _previewMediaHeight = 0;
        _previewMediaReady = false;
        _isDraggingFocus = false;
        HideFocusIndicator();
    }

    private void ShowPreviewFailure()
    {
        StopAndClearPreview();
        _previewReference = null;
        _previewKind = MediaKind.None;
    }

    private void ShowPreviewUnavailable()
    {
        StopAndClearPreview();
        EmptyPreview.Visibility = Visibility.Collapsed;
        UnavailablePreview.Visibility = Visibility.Visible;
    }

    private void BeginStaticThumbnailPreview(MediaReference reference)
    {
        var cancellation = new CancellationTokenSource();
        _thumbnailCancellation = cancellation;
        EmptyPreview.Visibility = Visibility.Collapsed;
        UnavailablePreview.Visibility = Visibility.Visible;
        _ = LoadStaticThumbnailPreviewAsync(reference, cancellation);
    }

    private async Task LoadStaticThumbnailPreviewAsync(
        MediaReference reference,
        CancellationTokenSource cancellation)
    {
        try
        {
            var bitmap = await _thumbnailPreview
                .LoadAsync(reference, decodePixelWidth: 240, cancellation.Token)
                .ConfigureAwait(true);
            if (bitmap is null ||
                cancellation.IsCancellationRequested ||
                !ReferenceEquals(
                    Volatile.Read(ref _thumbnailCancellation),
                    cancellation) ||
                !Equals(_previewReference, reference))
            {
                return;
            }

            ImagePreview.Source = bitmap;
            ImagePreview.Visibility = Visibility.Visible;
            EmptyPreview.Visibility = Visibility.Collapsed;
            UnavailablePreview.Visibility = Visibility.Collapsed;
            StaticPreviewPill.Visibility = Visibility.Visible;
            SetPreviewAvailable(true);
            _previewMediaWidth = bitmap.PixelWidth;
            _previewMediaHeight = bitmap.PixelHeight;
            _previewMediaReady = true;
            ApplyPreviewLayout();
            UpdatePreviewThemeOverlay();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (
            IsUnavailablePreviewException(exception) ||
            IsControlledPreviewException(exception) ||
            exception is WallpaperEngineProjectUnavailableException)
        {
            if (ReferenceEquals(
                    Volatile.Read(ref _thumbnailCancellation),
                    cancellation))
            {
                ShowPreviewUnavailable();
            }
        }
        finally
        {
            if (ReferenceEquals(
                    Interlocked.CompareExchange(
                        ref _thumbnailCancellation,
                        null,
                        cancellation),
                    cancellation))
            {
                cancellation.Dispose();
            }
        }
    }

    private MediaReference? CreateRequestedReference()
    {
        if (GetValue(MediaReferenceProperty) is MediaReference reference)
        {
            return reference.Snapshot();
        }

        if (MediaPath is not { } path)
        {
            return null;
        }

        return new MediaReference
        {
            MediaId = Guid.CreateVersion7(),
            SourceKind = MediaSourceKind.LocalFile,
            SourceIdentifier = path,
            LastKnownKind = MediaKind,
        }.Snapshot();
    }

    private static void DisposePreviewLease(DirectMediaPreview? lease)
    {
        if (lease is null)
        {
            return;
        }

        try
        {
            lease.Dispose();
        }
        catch (Exception exception) when (IsControlledPreviewException(exception))
        {
            // A failed preview must never retain an app-owned media lease.
        }
    }

    private void FocusInteractionSurface_MouseLeftButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        _ = sender;
        if (!CanAdjustFocus)
        {
            return;
        }

        _isDraggingFocus = true;
        _ = FocusInteractionSurface.Focus();
        _ = FocusInteractionSurface.CaptureMouse();
        RequestFocusFromPointer(e.GetPosition(FocusInteractionSurface));
        ShowFocusIndicator(scheduleFade: false);
        e.Handled = true;
    }

    private void FocusInteractionSurface_MouseMove(object sender, MouseEventArgs e)
    {
        _ = sender;
        if (!_isDraggingFocus)
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndFocusDrag();
            return;
        }

        RequestFocusFromPointer(e.GetPosition(FocusInteractionSurface));
        ShowFocusIndicator(scheduleFade: false);
        e.Handled = true;
    }

    private void FocusInteractionSurface_MouseLeftButtonUp(
        object sender,
        MouseButtonEventArgs e)
    {
        _ = sender;
        if (!_isDraggingFocus)
        {
            return;
        }

        RequestFocusFromPointer(e.GetPosition(FocusInteractionSurface));
        EndFocusDrag();
        e.Handled = true;
    }

    private void FocusInteractionSurface_LostMouseCapture(
        object sender,
        MouseEventArgs e)
    {
        _ = sender;
        _ = e;
        if (!_isDraggingFocus)
        {
            return;
        }

        _isDraggingFocus = false;
        ShowFocusIndicator(scheduleFade: true);
    }

    private void FocusInteractionSurface_KeyDown(object sender, KeyEventArgs e)
    {
        _ = sender;
        if (!CanAdjustFocus ||
            !MediaFocusInput.TryGetKeyboardDelta(
                e.Key,
                Keyboard.Modifiers,
                out var delta))
        {
            return;
        }

        RequestFocus(
            Math.Clamp(FocusX + delta.Horizontal, 0, 1),
            Math.Clamp(FocusY + delta.Vertical, 0, 1));
        ShowFocusIndicator(scheduleFade: true);
        e.Handled = true;
    }

    private void RequestFocusFromPointer(Point point)
    {
        if (MediaFocusInput.TryNormalizePointer(
                point.X,
                point.Y,
                FocusInteractionSurface.ActualWidth,
                FocusInteractionSurface.ActualHeight,
                out var focus))
        {
            RequestFocus(focus.X, focus.Y);
        }
    }

    private void RequestFocus(double focusX, double focusY) =>
        FocusChangeRequested?.Invoke(
            this,
            new WallpaperFocusChangeRequestedEventArgs(focusX, focusY));

    private void EndFocusDrag()
    {
        _isDraggingFocus = false;
        if (FocusInteractionSurface.IsMouseCaptured)
        {
            FocusInteractionSurface.ReleaseMouseCapture();
        }

        ShowFocusIndicator(scheduleFade: true);
    }

    private void ShowFocusIndicator(bool scheduleFade)
    {
        if (!HasAdjustablePreview())
        {
            HideFocusIndicator();
            return;
        }

        _focusFadeTimer.Stop();
        FocusIndicator.BeginAnimation(OpacityProperty, null);
        FocusIndicator.Opacity = 1;
        UpdateFocusIndicatorPosition();
        if (scheduleFade && !_isDraggingFocus)
        {
            _focusFadeTimer.Start();
        }
    }

    private void ShowIdleFocusIndicator()
    {
        if (!HasAdjustablePreview())
        {
            HideFocusIndicator();
            return;
        }

        _focusFadeTimer.Stop();
        FocusIndicator.BeginAnimation(OpacityProperty, null);
        FocusIndicator.Opacity = IdleFocusIndicatorOpacity;
        UpdateFocusIndicatorPosition();
    }

    private void HideFocusIndicator()
    {
        _focusFadeTimer.Stop();
        FocusIndicator.BeginAnimation(OpacityProperty, null);
        FocusIndicator.Opacity = 0;
    }

    private void FocusFadeTimer_Tick(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        _focusFadeTimer.Stop();
        if (!HasAdjustablePreview())
        {
            HideFocusIndicator();
            return;
        }

        if (!SystemParameters.ClientAreaAnimation)
        {
            ShowIdleFocusIndicator();
            return;
        }

        FocusIndicator.BeginAnimation(
            OpacityProperty,
            new DoubleAnimation(
                fromValue: FocusIndicator.Opacity,
                toValue: IdleFocusIndicatorOpacity,
                duration: TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = new QuadraticEase
                {
                    EasingMode = EasingMode.EaseOut,
                },
            });
    }

    private bool HasAdjustablePreview() =>
        CanAdjustFocus &&
        StudioFrame is null &&
        _previewMediaReady &&
        _previewKind is MediaKind.Image or MediaKind.Video;

    private void UpdateFocusIndicatorPosition()
    {
        if (FocusInteractionSurface.ActualWidth <= 0 ||
            FocusInteractionSurface.ActualHeight <= 0)
        {
            return;
        }

        Canvas.SetLeft(
            FocusIndicator,
            (FocusX * FocusInteractionSurface.ActualWidth) -
            (FocusIndicator.Width / 2));
        Canvas.SetTop(
            FocusIndicator,
            (FocusY * FocusInteractionSurface.ActualHeight) -
            (FocusIndicator.Height / 2));
    }

    private void DisconnectThemeNotifications()
    {
        if (!_isThemeSubscribed)
        {
            return;
        }

        ApplicationThemeManager.Changed -= ApplicationThemeManager_Changed;
        _isThemeSubscribed = false;
    }

    private static bool IsControlledPreviewException(Exception exception) => exception is
        IOException or
        UnauthorizedAccessException or
        NotSupportedException or
        FormatException or
        ArgumentException or
        MediaReferenceValidationException or
        COMException or
        SecurityException;

    private static bool IsUnavailablePreviewException(Exception exception) => exception is
        WallpaperRendererUnavailableException or
        WallpaperSourceCapabilityException;
}

public sealed class WallpaperFocusChangeRequestedEventArgs(double focusX, double focusY)
    : EventArgs
{
    public double FocusX { get; } = focusX;

    public double FocusY { get; } = focusY;
}
