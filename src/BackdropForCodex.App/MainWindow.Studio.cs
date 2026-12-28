using System.IO;
using System.Windows;
using System.Windows.Threading;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Media;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace BackdropForCodex.App;

public partial class MainWindow
{
    private static readonly ArtworkRecipe DefaultStudioArtwork = ArtworkRecipe.For(ArtworkPattern.Lake);
    private WallpaperStudioViewModel? _studio;
    private ArtworkRecipe _lastArtwork = DefaultStudioArtwork;
    private ArtworkSize _lastSize = ArtworkSize.Sizes[1];
    private ArtworkMotion _lastMotion = ArtworkMotion.Still;
    private string? _designInputPath;

    private WallpaperStudioViewModel? _otherStudio;
    private CancellationTokenSource? _openingPhoto;
    private Guid? _studioProfile;
    internal string? StudioFolder { get; set; }

    private async void Library_StudioRequested(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (!CanOpenLocalMedia)
        {
            return;
        }

        try
        {
            if (CurrentLocalMedia is { } path)
            {
                await ImportStudioPhotoAsync(path);
            }
            else
            {
                OpenStudio(null);
            }
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
    }

    private string? CurrentLocalMedia => _viewModel.Editor is
    { SelectedMediaKind: MediaKind.Image or MediaKind.Video, IsMediaMissing: false, SelectedMediaPath: { } path } ? path : null;

    private async void EditWallpaper_Click(object sender, RoutedEventArgs e)
    {
        if (CanOpenLocalMedia && CurrentLocalMedia is { } path)
        {
            await ImportStudioPhotoAsync(path);
        }
    }

    private async void OpenStudio(ArtworkPattern? pattern)
    {
        if (!CanOpenLocalMedia)
        {
            return;
        }

        try
        {
            if (await TryRecoverStudioAsync() || !CanOpenLocalMedia)
            {
                return;
            }

            if (pattern is not null)
            {
                _lastMotion = ArtworkMotion.Still;
            }

            var recipe = pattern is { } requested ? ArtworkRecipe.For(requested) : _lastArtwork;
            ShowStudio(new WallpaperStudioViewModel(_text, recipe, _lastSize, _lastMotion));
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
    }

    private async Task<bool> ConfirmStudioReplacementAsync(WallpaperStudioViewModel next)
    {
        var replaced = _studio?.IsLocal == next.IsLocal ? _studio : _otherStudio;
        if (replaced is not { HasUnsavedEdits: true })
        {
            return true;
        }

        return await StudioChoiceAsync("Project_ReplaceTitle", "Project_Discard",
            message: replaced.IsLocal ? replaced.PhotoName : replaced.Pattern.Name) == ContentDialogResult.Primary;
    }

    private void ShowStudio(WallpaperStudioViewModel next, string? designInputPath = null)
    {
        var previous = _studio;
        var oldView = StudioHost.Content as WallpaperStudioView;
        if (next.IsDesign && next != _otherStudio)
        {
            _designInputPath = designInputPath;
        }

        if (previous is null)
        {
            _studioProfile = _viewModel.SelectedProfileCard?.ProfileId;
            if (GalleryHost.Content is LocalGalleryView)
            {
                GalleryHost.Visibility = Visibility.Collapsed;
            }
            else
            {
                HideWorkbench();
            }
        }
        else
        {
            previous.DocumentChanged -= Studio_DocumentChanged;
            previous.SetPreviewVisibility(false);
            if (previous.IsLocal == next.IsLocal)
            {
                previous.Dispose();
            }
            else
            {
                if (_otherStudio != next)
                {
                    _otherStudio?.Dispose();
                }

                _otherStudio = previous;
            }
        }

        _studio = next;
        next.DocumentChanged += Studio_DocumentChanged;
        var view = new WallpaperStudioView(next);
        var mock = new WallpaperEditorViewModel(_text);
        var draft = _viewModel.ConfigurationState.Draft;
        mock.ApplySettings(draft with { Profiles = draft.Profiles.Select(profile => profile with { MediaId = null }).ToArray() });
        view.SetContext(mock, _viewModel.SelectedProfileCard?.DisplayName,
            oldView?.StudioMock.IsLightPreview ?? PreviewView.IsLightPreview, PreviewView.SelectedViewport,
            oldView?.WorkspaceMode.IsChecked == true);
        view.BackRequested += Studio_BackRequested;
        view.ExportRequested += Studio_ExportRequested;
        view.SaveCopyRequested += Studio_SaveCopyRequested;
        view.LocateRequested += Studio_LocateRequested;
        view.SourceRequested += Studio_SourceRequested;
        view.ImportRequested += Studio_ImportRequested;
        StudioHost.Content = view;
        StudioHost.Visibility = Visibility.Visible;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, view.FocusEditor);
    }

    private bool CloseStudio(bool restoreFocus)
    {
        if (_studio is not { } studio)
        {
            return false;
        }

        _openingPhoto?.Cancel();
        _localRequest++;
        _studioDraftTimer?.Stop();
        _ownsStudioDraft = false;
        _deferredStudioDraft = null;
        _designInputPath = null;
        studio.DocumentChanged -= Studio_DocumentChanged;
        var design = studio.IsLocal ? _otherStudio : studio;
        if (design?.SavedProject is { } saved)
        {
            _lastArtwork = saved.Recipe;
            _lastSize = saved.Size;
            _lastMotion = saved.Motion;
        }

        _studio = null;
        _studioProfile = null;
        StudioHost.Content = null;
        StudioHost.Visibility = Visibility.Collapsed;
        studio.Dispose();
        _otherStudio?.Dispose();
        _otherStudio = null;
        if (GalleryHost.Content is LocalGalleryView)
        {
            GalleryHost.Visibility = Visibility.Visible;
            if (restoreFocus)
            {
                GalleryHost.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First));
            }
        }
        else
        {
            RestoreWorkbench(restoreFocus);
        }

        return true;
    }

    private async void Studio_SourceRequested(object? sender, EventArgs e)
    {
        if (_studio is not { CanEdit: true } studio)
        {
            return;
        }

        if (_otherStudio is { } existing)
        {
            ShowStudio(existing);
        }
        else if (studio.IsLocal)
        {
            ShowStudio(new WallpaperStudioViewModel(_text, _lastArtwork, _lastSize, _lastMotion));
        }
        else if ((_designInputPath ?? CurrentLocalMedia) is { } path)
        {
            await ImportStudioPhotoAsync(path, localOnly: true);
        }
        else
        {
            await ImportStudioFileAsync(studio, localOnly: true);
        }
    }

    private async void Studio_ImportRequested(object? sender, EventArgs e)
    {
        if (_studio is { CanEdit: true } studio)
        {
            await ImportStudioFileAsync(studio);
        }
    }

    private async Task ImportStudioFileAsync(WallpaperStudioViewModel studio, bool localOnly = false)
    {
        try
        {
            var picker = new OpenFileDialog
            {
                Title = _text.GetString("Studio_Import"),
                Filter = _text.GetString("Studio_Images"),
                Multiselect = false,
                CheckFileExists = true,
            };
            if (picker.ShowDialog(this) == true && _studio == studio)
            {
                await ImportStudioPhotoAsync(picker.FileName, localOnly: localOnly);
            }
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
    }

    private Task EditGalleryPhotoAsync(string path) => ImportStudioPhotoAsync(path, fromGallery: true);

    internal async Task ImportStudioPhotoAsync(string path, bool fromGallery = false, bool localOnly = false)
    {
        var active = _studio;
        var gallery = _gallery;
        if (_allowClose || _leavingStudio || !_viewModel.CanEdit || DialogHost.Content is not null ||
            (fromGallery ? gallery is null || active is not null :
                active is null ? !CanOpenLocalMedia : !active.CanEdit))
        {
            return;
        }

        if (active is null && await TryRecoverStudioAsync())
        {
            return;
        }

        var owner = _viewModel.SelectedProfileCard?.ProfileId;
        var request = ++_localRequest;
        _openingPhoto?.Cancel();
        using var load = new CancellationTokenSource();
        _openingPhoto = load;
        if (active is not null)
        {
            active.LoadingPhoto = true;
        }

        bool IsCurrent() => request == _localRequest && !_allowClose && _studio == active &&
            _gallery == gallery && !load.IsCancellationRequested && _viewModel.CanEdit &&
            owner == _viewModel.SelectedProfileCard?.ProfileId && DialogHost.Content is null;
        var isVideo = LocalMediaCatalog.InferKind(path) == MediaKind.Video;
        var failure = isVideo ? "Studio_OpenVideoFailed" : "Studio_OpenFailed";
        VideoArtwork? video = null;
        WallpaperStudioViewModel? next = null;
        try
        {
            var fallback = false;
            StudioProject? project = null;
            try
            {
                project = await StudioProject.ReadAsync(StudioFolder, path, load.Token);
                if (project is not null && (!localOnly || project.SourcePath is not null))
                {
                    next = await WallpaperStudioViewModel.OpenProjectAsync(_text, project, load.Token);
                }
            }
            catch (Exception error) when (WallpaperStudioViewModel.ProjectUnavailable(error))
            {
                // A broken archive or missing original must never block the visible export.
                fallback = true;
            }

            if (project is null && !localOnly && !isVideo && IsCurrent())
            {
                var media = new MediaReference
                {
                    MediaId = Guid.CreateVersion7(),
                    SourceIdentifier = path,
                    LastKnownKind = MediaKind.Image,
                };
                var document = await ArtworkDocument.TryOpenAsync(media, load.Token);
                if (document is { } saved && IsCurrent())
                {
                    next = new WallpaperStudioViewModel(_text, saved.Recipe, saved.Size);
                    fallback = false;
                }
            }

            if (next is null && IsCurrent())
            {
                if (isVideo)
                {
                    video = await VideoArtwork.OpenAsync(path, load.Token);
                    next = new WallpaperStudioViewModel(_text, _lastArtwork, video.OriginalSize, video: video);
                    video = null;
                }
                else
                {
                    var photo = await PhotoArtwork.OpenAsync(path, load.Token);
                    next = new WallpaperStudioViewModel(_text, _lastArtwork, photo.OriginalSize, photo: photo);
                }
            }

            if (next is null || !IsCurrent() || !await ConfirmStudioReplacementAsync(next) || !IsCurrent())
            {
                return;
            }

            if (fallback && project?.SourcePath is not null)
            {
                next.MissingSource = project;
            }

            ShowStudio(next, next.IsDesign ? path : null);
            next = null;
            if (fallback)
            {
                _studio?.ShowError("Project_OpenedRender");
            }

            if (active is not null && (_ownsStudioDraft || _studioDraftWriter is not null))
            {
                _ = await FlushStudioDraftAsync();
            }
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            InvalidDataException or ArgumentException or NotSupportedException or MediaValidationException)
        {
            if (IsCurrent())
            {
                if (active is not null)
                {
                    active.ShowError(failure);
                }
                else if (fromGallery && gallery is not null)
                {
                    gallery.Error = _text.GetString(failure);
                }
                else
                {
                    ShowStudio(new WallpaperStudioViewModel(_text, _lastArtwork, _lastSize, _lastMotion));
                    _studio?.ShowError(failure);
                }
            }
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
        finally
        {
            video?.Dispose();
            next?.Dispose();
            if (_openingPhoto == load)
            {
                _openingPhoto = null;
            }

            if (active is not null)
            {
                active.LoadingPhoto = false;
            }
        }
    }

    private async void Studio_ExportRequested(object? sender, EventArgs e) => await UseStudioArtworkAsync();

    private async void Studio_SaveCopyRequested(object? sender, EventArgs e)
    {
        if (_studio is not { CanEdit: true } studio)
        {
            return;
        }

        try
        {
            var extension = studio.ProducesVideo ? ".mp4" : ".png";
            var save = new SaveFileDialog
            {
                Title = _text.GetString("Studio_SaveAs"),
                DefaultExt = extension,
                FileName = StudioName(studio) + extension,
                Filter = _text.GetString(studio.ProducesVideo ? "Studio_Mp4" : "Studio_Png"),
                OverwritePrompt = true,
                AddExtension = true,
                CheckPathExists = true,
            };
            if (save.ShowDialog(this) == true && _studio == studio)
            {
                await SaveStudioCopyAsync(save.FileName);
            }
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
    }

    internal async Task SaveStudioCopyAsync(string path)
    {
        if (_studio is { CanEdit: true } studio && !_leavingStudio &&
            await studio.ExportAsync(path, overwrite: LocalMediaCatalog.IsLocalPath(path) && File.Exists(path),
                protectedPaths:
                [
                    _viewModel.Editor.SelectedMediaPath,
                    _otherStudio?.SourcePath,
                    _otherStudio?.MissingSource?.SourcePath,
                    _designInputPath,
                    .. DeferredStudioSources(),
                ],
                studioFolder: StudioFolder) &&
            _studio == studio && !_leavingStudio)
        {
            _ = await FlushStudioDraftAsync();
        }
    }

    private string StudioName(WallpaperStudioViewModel studio)
    {
        if (studio.SourcePath is null)
        {
            return $"{studio.Pattern.Name} - {studio.Palette.Name}";
        }

        var name = Path.GetFileNameWithoutExtension(studio.SourcePath);
        if (name.Length > 64)
        {
            name = name[..(char.IsHighSurrogate(name[63]) ? 63 : 64)];
        }

        var suffix = " - " + _text.GetString("Studio_Edited");
        return name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? name : name + suffix;
    }

    private static string NextArtworkPath(string folder, string name, string extension)
    {
        // The exporter still requires a new file if another writer wins this race.
        for (var i = 1; i <= 100; i++)
        {
            var filename = i == 1 ? name : $"{name} ({i})";
            var path = Path.Combine(folder, filename + extension);
            if (!File.Exists(path) && !Directory.Exists(path) && !File.Exists(StudioProject.ArchivePath(path)))
            {
                return path;
            }
        }

        return Path.Combine(folder, $"{name} - {Guid.NewGuid():N}{extension}");
    }

    internal async Task UseStudioArtworkAsync()
    {
        if (_studio is not { CanEdit: true } studio || !_viewModel.CanEdit || _leavingStudio)
        {
            return;
        }

        try
        {
            if (StudioFolder is not { } folder || !LocalMediaCatalog.IsLocalPath(folder) ||
                _studioProfile != _viewModel.SelectedProfileCard?.ProfileId)
            {
                studio.ShowError("Studio_UseFailed");
                return;
            }

            var otherChoice = ContentDialogResult.None;
            if (_otherStudio is { HasUnsavedEdits: true } other)
            {
                otherChoice = await KeepStudioDraftAsync(other.IsLocal ? "Project_KeepLocalTitle" : "Project_KeepDesignTitle");
                if (otherChoice == ContentDialogResult.None || _studio != studio || !studio.CanEdit || _allowClose)
                {
                    return;
                }
            }

            StudioProject.EnsureFolder(folder);
            var extension = studio.ProducesVideo ? ".mp4" : ".png";
            var path = NextArtworkPath(folder, StudioName(studio), extension);
            if (!await studio.ExportProjectAsync(path) || _studio != studio || _leavingStudio)
            {
                return;
            }

            if (_allowClose || !_viewModel.CanEdit || _studioProfile != _viewModel.SelectedProfileCard?.ProfileId)
            {
                studio.ShowError("Studio_UseFailed");
                return;
            }

            _leavingStudio = true;
            StudioHost.IsEnabled = false;
            try
            {
                if (!await FinishStudioDraftAsync(discard: otherChoice == ContentDialogResult.Secondary) ||
                    _studio != studio || _allowClose || _studioProfile != _viewModel.SelectedProfileCard?.ProfileId ||
                    !_viewModel.CanEdit || studio.HasUnsavedEdits)
                {
                    return;
                }
            }
            finally
            {
                StudioHost.IsEnabled = true;
                _leavingStudio = false;
            }

            CloseStudio(restoreFocus: false);
            CloseGallery(restoreFocus: false);
            SetMobilePane(MobileWorkbenchPane.Preview);
            _viewModel.SelectMedia(path);
            ApplyActionButton.Focus();
        }
        catch (Exception exception) when (WallpaperStudioViewModel.ProjectUnavailable(exception))
        {
            studio.ShowError("Studio_UseFailed");
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
    }
}
