using System.ComponentModel;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.Core.Media;

namespace BackdropForCodex.App.Views;

public sealed partial class WallpaperPreviewView
{
    /// <summary>In-memory artwork from the studio. It takes precedence over any file source.</summary>
    public static readonly DependencyProperty StudioFrameProperty =
        DependencyProperty.Register(nameof(StudioFrame), typeof(BitmapSource), typeof(WallpaperPreviewView),
            new PropertyMetadata(null, StudioFrameChanged));

    public BitmapSource? StudioFrame
    {
        get => (BitmapSource?)GetValue(StudioFrameProperty);
        set => SetValue(StudioFrameProperty, value);
    }

    private bool _showingStudio;
    private WallpaperEditorViewModel? _studioEditor;
    private DispatcherTimer? _studioSample;

    // The fullscreen copy shares the editor and its bindings. Only the original
    // preview samples frames and clears the recommendation when it detaches.
    internal bool IsStudioMirror { get; init; }

    private static void StudioFrameChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var view = (WallpaperPreviewView)sender;
        if (!view.IsLoaded)
        {
            // Avoid flashing the start actions before Loaded. A frame changed while
            // detached is consumed only if the view is attached again.
            view.EmptyPreview.Visibility = args.NewValue is null ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        if (args.NewValue is BitmapSource frame)
        {
            view.ShowStudioFrame(frame);
        }
        else
        {
            // Clearing a studio binding is a release, never a request to reopen
            // a file that may have been selected before the studio was attached.
            view.StopAndClearPreview();
        }
    }

    private void ShowStudioFrame(BitmapSource frame)
    {
        var first = !_showingStudio;
        if (first)
        {
            StopAndClearPreview(replacingMedia: true);
            _showingStudio = true;
            _previewReference = null;
            _previewKind = MediaKind.Image;
            DropOverlay.Visibility = Visibility.Collapsed;
            FocusGuideOverlay.Opacity = 0;
            FocusInteractionSurface.Visibility = Visibility.Collapsed;
            ImagePreview.Visibility = Visibility.Visible;
        }

        // Animated frames share the same canvas, crop and glass brushes. Recompute
        // placement only when the artwork changes size or a layout property changes.
        ImagePreview.Source = frame;
        if (first || _previewMediaWidth != frame.PixelWidth || _previewMediaHeight != frame.PixelHeight)
        {
            _previewMediaWidth = frame.PixelWidth;
            _previewMediaHeight = frame.PixelHeight;
            _previewMediaReady = true;
            ApplyPreviewLayout();
        }

        if (first)
        {
            SetPreviewAvailable(true);
            if (!IsStudioMirror)
            {
                DataContextChanged += StudioEditorChanged;
                AttachStudioEditor(DataContext as WallpaperEditorViewModel);
            }

            UpdatePreviewThemeOverlay();
        }
        else if (IsVisible && _studioEditor?.AutomaticReadability == true)
        {
            // Sample the latest frame at most twice per second, including the
            // trailing frame after a slider change or when playback is paused.
            _studioSample ??= new DispatcherTimer(TimeSpan.FromMilliseconds(500),
                DispatcherPriority.Background, StudioSample_Tick, Dispatcher);
            _studioSample.Start();
        }
    }

    private void StudioSample_Tick(object? sender, EventArgs args)
        => RefreshStudioSample();

    private void RefreshStudioSample()
    {
        _studioSample?.Stop();
        if (_showingStudio && IsVisible && _studioEditor?.AutomaticReadability == true)
        {
            AnalyzeWallpaper(true);
        }
    }

    private void StudioEditorChanged(object sender, DependencyPropertyChangedEventArgs args) =>
        AttachStudioEditor(args.NewValue as WallpaperEditorViewModel);

    private void AttachStudioEditor(WallpaperEditorViewModel? editor)
    {
        _studioSample?.Stop();
        if (_studioEditor is { } previous)
        {
            previous.PropertyChanged -= StudioEditor_PropertyChanged;
            previous.SetRecommendation(null);
        }

        _studioEditor = editor;
        if (editor is not null)
        {
            editor.PropertyChanged += StudioEditor_PropertyChanged;
            RefreshStudioSample();
        }
    }

    private void StudioEditor_PropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(WallpaperEditorViewModel.AutomaticReadability))
        {
            RefreshStudioSample();
        }
    }

    private void ClearStudioFrame()
    {
        DataContextChanged -= StudioEditorChanged;
        AttachStudioEditor(null);
        _studioSample = null;
        _showingStudio = false;
        _previewKind = MediaKind.None;
        FocusGuideOverlay.ClearValue(OpacityProperty);
        FocusInteractionSurface.Visibility = IsComparing ? Visibility.Collapsed : Visibility.Visible;
    }
}
