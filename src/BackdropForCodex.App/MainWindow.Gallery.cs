using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;
using Microsoft.Win32;

namespace BackdropForCodex.App;

public partial class MainWindow
{
    private LocalGalleryViewModel? _gallery;
    private CancellationTokenSource? _galleryAction;
    private string[] _lastGallerySources = [];
    private long _localRequest;

    internal bool HasGallerySources => _lastGallerySources.Length != 0;

    private async void Library_GalleryRequested(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (!CanOpenLocalMedia)
        {
            return;
        }

        try
        {
            var paths = HasGallerySources ? _lastGallerySources : ChooseGalleryFolder();
            if (paths.Length > 0)
            {
                await OpenGalleryAsync(paths);
            }
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
    }

    private string[] ChooseGalleryFolder()
    {
        var picker = new OpenFolderDialog
        {
            Title = _text.GetString("Gallery_Browse"),
            Multiselect = false,
        };
        return picker.ShowDialog(this) == true ? [picker.FolderName] : [];
    }

    internal async Task OpenLocalPathsAsync(string[] paths)
    {
        if (paths.Length == 0 || !CanOpenLocalMedia)
        {
            return;
        }

        var request = ++_localRequest;
        if (paths.Length == 1 && LocalMediaCatalog.InferKind(paths[0]) != MediaKind.None)
        {
            var path = paths[0];
            var selected = _viewModel.SelectedProfileCard;
            var file = await Task.Run(() => LocalMediaCatalog.IsSingleMediaFile(path));
            if (request != _localRequest || !CanOpenLocalMedia ||
                !ReferenceEquals(selected, _viewModel.SelectedProfileCard))
            {
                return;
            }

            if (file)
            {
                _viewModel.SelectMedia(path);
                return;
            }
        }

        await OpenGalleryAsync(paths);
    }

    private Task OpenGalleryAsync(string[] inputs)
    {
        if (!CanOpenLocalMedia)
        {
            return Task.CompletedTask;
        }

        var model = new LocalGalleryViewModel(_text);
        var view = new LocalGalleryView(model);
        view.BackRequested += Gallery_BackRequested;
        view.BrowseRequested += Gallery_BrowseRequested;
        view.RefreshRequested += Gallery_RefreshRequested;
        view.UseRequested += Gallery_UseRequested;
        view.CreateRequested += Gallery_CreateRequested;
        _gallery = model;
        HideWorkbench();
        GalleryHost.Content = view;
        GalleryHost.Visibility = Visibility.Visible;
        view.FocusGallery();
        return ReadGalleryAsync(inputs, refresh: false);
    }

    private Task ReadGalleryAsync(string[] inputs, bool refresh) =>
        RunGalleryActionAsync(async (model, token) =>
        {
            var paths = inputs.ToArray();
            var scan = await Task.Run(() => LocalMediaCatalog.Discover(paths, token), token);
            token.ThrowIfCancellationRequested();
            // Keep the last picker input only for this window. Nothing is added to
            // preferences, recents, or the draft until the user chooses artwork.
            _lastGallerySources = paths;
            model.SetScan(scan, refresh);
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (_gallery == model && GalleryHost.Content is LocalGalleryView view)
                {
                    view.FocusGallery();
                }
            });
        });

    private async void Gallery_BrowseRequested(object? sender, EventArgs e)
    {
        try
        {
            if (_gallery is { Busy: false } && ChooseGalleryFolder() is { Length: > 0 } paths)
            {
                await ReadGalleryAsync(paths, refresh: false);
            }
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
    }

    private async void Gallery_RefreshRequested(object? sender, EventArgs e) =>
        await ReadGalleryAsync(_lastGallerySources, refresh: true);

    private async void Gallery_UseRequested(object? sender, EventArgs e) =>
        await ApplyGalleryAsync(createProfiles: false);

    private async void Gallery_CreateRequested(object? sender, EventArgs e) =>
        await ApplyGalleryAsync(createProfiles: true);

    private void Gallery_BackRequested(object? sender, EventArgs e) => CloseGallery(restoreFocus: true);

    private Task ApplyGalleryAsync(bool createProfiles) =>
        RunGalleryActionAsync(async (model, token) =>
        {
            if (await _viewModel.UseGalleryAsync(model.Selection, createProfiles, token))
            {
                CloseGallery(restoreFocus: false);
                SetMobilePane(MobileWorkbenchPane.Preview);
                ApplyActionButton.Focus();
            }
            else
            {
                model.Error = _text.GetString("Gallery_Retry");
            }
        });

    private Task RunGalleryActionAsync(Func<LocalGalleryViewModel, CancellationToken, Task> action)
    {
        return _gallery is { Busy: false } model
            ? RunPickerOperationAsync(model, token => action(model, token))
            : Task.CompletedTask;
    }

    private async Task RunPickerOperationAsync(IGalleryOperation model, Func<CancellationToken, Task> action)
    {
        using var request = new CancellationTokenSource();
        _galleryAction = request;
        model.Busy = true;
        model.Error = null;
        try
        {
            await action(request.Token);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            // The picker was closed or the window is shutting down.
        }
        catch (GalleryFileException exception)
        {
            model.Error = string.Format(
                CultureInfo.CurrentCulture, _text.GetString("Gallery_ReadError"), exception.FileName);
        }
        catch (SettingsRepositoryException)
        {
            model.Error = _text.GetString("Gallery_SaveLimit");
        }
        catch (Exception exception)
        {
            if (_galleryAction == request)
            {
                ReportUnexpectedError(exception);
            }
        }
        finally
        {
            if (_galleryAction == request)
            {
                _galleryAction = null;
                model.Busy = false;
            }
        }
    }

    private bool CloseGallery(bool restoreFocus)
    {
        if (GalleryHost.Content is null)
        {
            return false;
        }

        _gallery = null;
        var pending = _galleryAction;
        _galleryAction = null;
        pending?.Cancel();
        if (GalleryHost.Content is LocalGalleryView view)
        {
            view.BackRequested -= Gallery_BackRequested;
            view.BrowseRequested -= Gallery_BrowseRequested;
            view.RefreshRequested -= Gallery_RefreshRequested;
            view.UseRequested -= Gallery_UseRequested;
            view.CreateRequested -= Gallery_CreateRequested;
        }
        else if (GalleryHost.Content is ProfileLibraryView profiles)
        {
            profiles.BackRequested -= Gallery_BackRequested;
            profiles.ProfileOpened -= Library_ProfileOpened;
            profiles.LocateRequested -= Library_LocateRequested;
        }

        GalleryHost.Content = null;
        GalleryHost.Visibility = Visibility.Collapsed;
        RestoreWorkbench(restoreFocus);
        return true;
    }
}
