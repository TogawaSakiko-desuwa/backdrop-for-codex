using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BackdropForCodex.App.Services.Media;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.Core.Media;
using Wpf.Ui.Controls;
using MediaElement = System.Windows.Controls.MediaElement;

namespace BackdropForCodex.App.Views;

public partial class LocalGalleryView
{
    private CancellationTokenSource? _read;
    private VisibleMediaSubscription? _changes;
    private DirectMediaPreview? _videoSource;
    private MediaElement? _player;
    private bool _paused;
    private bool ShowingLargePreview => LargePreview.Visibility == Visibility.Visible;

    private void Preview_Click(object sender, RoutedEventArgs e) => ShowLargePreview();

    private void ReturnToGrid_Click(object sender, RoutedEventArgs e) => CloseLargePreview();

    private void Previous_Click(object sender, RoutedEventArgs e) => _model.Step(-1);

    private void Next_Click(object sender, RoutedEventArgs e) => _model.Step(1);

    private void PlayButton_Click(object sender, RoutedEventArgs e) => SetPlayback(paused: !_paused);

    private void ShowLargePreview()
    {
        if (!_model.CanUse || _model.Multiple || ShowingLargePreview)
        {
            return;
        }

        GalleryHeader.Visibility = GalleryFilters.Visibility = GalleryResults.Visibility = Visibility.Collapsed;
        PreviewButton.Visibility = Visibility.Collapsed;
        LargePreview.Visibility = Visibility.Visible;
        RequestSelectedMedia();
        ReturnToGrid.Focus();
    }

    internal bool CloseLargePreview()
    {
        if (!ShowingLargePreview)
        {
            return false;
        }

        StopReadingMedia();
        LargePreview.Visibility = Visibility.Collapsed;
        GalleryHeader.Visibility = GalleryFilters.Visibility = GalleryResults.Visibility = Visibility.Visible;
        PreviewButton.Visibility = Visibility.Visible;
        UpdateItems();
        FocusGallery();
        return true;
    }

    private void View_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ShowingLargePreview && e.Key is Key.Left or Key.Right && _model.CanEdit)
        {
            _model.Step(e.Key == Key.Left ? -1 : 1);
            e.Handled = true;
        }
    }

    private void View_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        RequestSelectedMedia();

    private void Model_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LocalGalleryViewModel.Current))
        {
            RequestSelectedMedia();
        }

        if (e.PropertyName is nameof(LocalGalleryViewModel.CanUse) or nameof(LocalGalleryViewModel.Favorites))
        {
            UpdateCollectionActions();
        }
    }

    private void RequestSelectedMedia()
    {
        StopReadingMedia();
        if (!IsLoaded || !IsVisible || _model.Multiple || _model.Current is not { } selected)
        {
            return;
        }

        var large = ShowingLargePreview;
        if (large)
        {
            PreviousButton.Visibility = NextButton.Visibility =
                _model.VisibleEntries.Count > 1 ? Visibility.Visible : Visibility.Hidden;
            PreviewPosition.Text = string.Create(
                CultureInfo.CurrentCulture, $"{_model.CurrentIndex + 1} / {_model.VisibleEntries.Count}");
        }

        if (large || selected.Kind == MediaKind.Image)
        {
            if (selected.Kind == MediaKind.Image)
            {
                _changes = new(Dispatcher, selected.Path, () =>
                {
                    // Keep the last frame visible during a save that generates several events.
                    _read?.Cancel();
                    _ = LoadSelectedMediaAsync(selected, large);
                });
            }

            _ = LoadSelectedMediaAsync(selected, large);
        }
    }

    private async Task LoadSelectedMediaAsync(LocalMediaEntry selected, bool large)
    {
        using var request = new CancellationTokenSource();
        _read = request;
        DirectMediaPreview? source = null;
        try
        {
            // Rapid navigation can skip every intermediate full-size decode.
            await Task.Delay(large ? 45 : 160, request.Token);
            source = await DirectMediaPreview.ReadAsync(AppWallpaperSources.Preview, selected, large, request.Token);
            request.Token.ThrowIfCancellationRequested();
            _model.ShowDimensions(selected, source.Metadata.PixelWidth, source.Metadata.PixelHeight,
                source.Metadata.ContentLength);
            if (source.Video is { } video)
            {
                _videoSource = source;
                source = null;
                StartVideo(video);
            }
            else if (large)
            {
                LargeImage.Source = source.Image;
                UnavailableLabel.Visibility = Visibility.Collapsed;
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            // The selection moved, the grid was restored, or the window was hidden.
        }
        catch (Exception exception) when (exception is
            IOException or UnauthorizedAccessException or ArgumentException or
            MediaReferenceValidationException or WallpaperSourceCapabilityException or
            FormatException or NotSupportedException or InvalidOperationException or ExternalException)
        {
            if (_read == request)
            {
                _model.ClearDetails(selected);
                if (large)
                {
                    LargeImage.Source = null;
                    ShowUnavailable();
                }
            }
        }
        finally
        {
            source?.Dispose();
            if (_read == request)
            {
                _read = null;
            }
        }
    }

    private void StopReadingMedia()
    {
        _changes?.Detach();
        _changes = null;
        var pending = _read;
        _read = null;
        pending?.Cancel();
        StopVideo();
        LargeImage.Source = null;
        UnavailableLabel.Visibility = Visibility.Collapsed;
    }

    private void StartVideo(Uri source)
    {
        var player = new MediaElement
        {
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Close,
            IsMuted = true,
            Volume = 0,
            ScrubbingEnabled = true,
            Stretch = Stretch.Uniform,
        };
        _player = player;
        player.MediaOpened += Video_Opened;
        player.MediaFailed += Video_Failed;
        player.MediaEnded += Video_Ended;
        VideoHost.Children.Add(player);
        player.Source = source;
        PlayButton.Visibility = Visibility.Visible;
        SetPlayback(paused: !SystemParameters.ClientAreaAnimation);
    }

    private void SetPlayback(bool paused)
    {
        if (_player is not { } player)
        {
            return;
        }

        _paused = paused;
        if (paused)
        {
            player.Pause();
        }
        else
        {
            player.Play();
        }

        PlayGlyph.Symbol = paused ? SymbolRegular.Play24 : SymbolRegular.Pause24;
        var action = _model.PlaybackLabel(paused);
        PlayButton.ToolTip = action;
        AutomationProperties.SetName(PlayButton, action);
    }

    private void Video_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is MediaElement player && player == _player && _model.Current is { } selected)
        {
            if (!player.HasVideo)
            {
                ShowUnavailable();
                return;
            }

            _model.ShowDimensions(selected, player.NaturalVideoWidth, player.NaturalVideoHeight,
                _videoSource?.Metadata.ContentLength);
        }
    }

    private void Video_Ended(object sender, RoutedEventArgs e)
    {
        if (sender is MediaElement player && player == _player && !_paused)
        {
            player.Position = TimeSpan.Zero;
            player.Play();
        }
    }

    private void Video_Failed(object? sender, ExceptionRoutedEventArgs e)
    {
        if (sender == _player)
        {
            ShowUnavailable();
        }
    }

    private void ShowUnavailable()
    {
        StopVideo();
        UnavailableLabel.Visibility = Visibility.Visible;
    }

    private void StopVideo()
    {
        if (_player is { } player)
        {
            _player = null;
            player.MediaOpened -= Video_Opened;
            player.MediaFailed -= Video_Failed;
            player.MediaEnded -= Video_Ended;
            player.Close();
            VideoHost.Children.Remove(player);
        }

        _videoSource?.Dispose();
        _videoSource = null;
        PlayButton.Visibility = Visibility.Collapsed;
    }
}
