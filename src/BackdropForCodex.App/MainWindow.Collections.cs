using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using BackdropForCodex.App.Services.Switching;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;
using Microsoft.Win32;
using Wpf.Ui.Controls;
using TextBox = System.Windows.Controls.TextBox;

namespace BackdropForCodex.App;

public partial class MainWindow
{
    private GalleryCollections? _collections;
    private DispatcherTimer? _galleryPoll;
    private CancellationTokenSource? _polling;
    private LocalMediaScan _recentScan = new([], 0, false);
    private bool NeedsGalleryPolling => _collections is { } library &&
        (library.HasCollections || library.StudioFolder is not null &&
            (_gallery is not null || _switching?.Rules.GalleryAlbumId == GalleryDocument.StudioId));

    internal void AttachGallery(string path)
    {
        _collections = new GalleryCollections(path, StudioFolder);
        _viewModel.ResetGalleryPreferences = ResetGallery;
        if (_switching is SwitchingController switching)
        {
            switching.Gallery = _collections;
        }

        _galleryPoll = new DispatcherTimer(DispatcherPriority.Background);
        _galleryPoll.Tick += PollGallery;
        Closed += GalleryWindowClosed;
        if (NeedsGalleryPolling)
        {
            PollGallery(null, EventArgs.Empty);
        }
    }

    private void GalleryWindowClosed(object? sender, EventArgs e)
    {
        _viewModel.ResetGalleryPreferences = null;
        if (_galleryPoll is { } timer)
        {
            timer.Stop();
            timer.Tick -= PollGallery;
            _galleryPoll = null;
        }
        _polling?.Cancel();
    }

    private void ResetGallery()
    {
        _collections?.Reset();
        _polling?.Cancel();
        _galleryPoll?.Stop();
        _recentScan = new([], 0, false);
    }

    private void ScheduleGalleryScan()
    {
        if (_galleryPoll is not { } timer || !NeedsGalleryPolling)
        {
            return;
        }

        timer.Interval = TimeSpan.FromSeconds(_gallery is not null && IsVisible ? 3 : 30);
        timer.Start();
    }

    // Re-scan through the same local-volume and no-link checks as the file picker.
    // A watcher alone would follow a folder replaced with a junction and miss reconnects.
    private async void PollGallery(object? sender, EventArgs e)
    {
        _galleryPoll?.Stop();
        if (_collections is not { } library || !NeedsGalleryPolling || _allowClose || _polling is not null)
        {
            return;
        }

        using var request = new CancellationTokenSource();
        _polling = request;
        try
        {
            var visible = _gallery is not null && IsVisible;
            if ((visible || _switching?.Rules.GalleryAlbumId is not null || library.Document.Albums.Any(a => a.Folder is not null)) &&
                _gallery is not { Busy: true } && (_gallery is null || _studio is null) && DialogHost.Content is null &&
                GalleryHost.Content is not LocalGalleryView { CollectionSource.IsDropDownOpen: true } &&
                await library.RefreshAsync(request.Token) && _gallery is { Busy: false } && _studio is null &&
                GalleryHost.Content is LocalGalleryView view && DialogHost.Content is null)
            {
                RefreshGallerySelection(view, view.AlbumId, refresh: true);
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            // The user reset the library or closed the window.
        }
        catch (Exception error)
        {
            ReportUnexpectedError(error);
        }
        finally
        {
            _polling = null;
            ScheduleGalleryScan();
        }
    }

    private void RefreshGallerySelection(LocalGalleryView view, Guid? albumId, bool refresh)
    {
        if (_collections is not { } library || _gallery is not { } model)
        {
            return;
        }

        var snapshot = library.Snapshot;
        var scan = albumId is { } id && snapshot.Scans.TryGetValue(id, out var chosen) ? chosen : null;
        if (scan is null)
        {
            albumId = null;
            var folders = library.Document.Albums.Select(a => a.Folder).OfType<string>().ToHashSet(GalleryDocument.Paths);
            var unavailable = snapshot.Missing.Select(item => item.Path).ToHashSet(GalleryDocument.Paths);
            var recent = _recentScan.Entries.Where(entry => !unavailable.Contains(entry.Path) &&
                !GallerySnapshot.IsStudioOutput(entry.Path, library.StudioFolder) &&
                !folders.Contains(Path.GetDirectoryName(entry.Path)!));
            var files = snapshot.Scans.Values.SelectMany(s => s.Entries).Concat(recent)
                .DistinctBy(entry => entry.Path, GalleryDocument.Paths)
                .Take(16385).ToArray();
            scan = new LocalMediaScan(files.Take(16384).ToArray(), _recentScan.UnavailableSources,
                _recentScan.Truncated || files.Length > 16384 || snapshot.Scans.Values.Any(s => s.Truncated));
        }

        view.BindCollections(library, _text, albumId, _viewModel.ProfileCards.Count(card => card.IsMissing));
        model.SetScan(scan, refresh);
        if (library.Protected)
        {
            model.Error = _text.GetString("Albums_Unreadable");
        }
        if (view.CollectionSource.IsDropDownOpen)
        {
            view.CollectionSource.IsDropDownOpen = false;
        }
        var canUpdate = false;
        if (albumId is not null && _switching?.Rules is { Mode: SwitchingMode.Playlist } rules &&
            albumId == rules.GalleryAlbumId)
        {
            var matching = GalleryCollections.MatchProfiles(scan.Entries.Select(e => e.Path),
                _viewModel.SavedDesired, rules.Playlist);
            canUpdate = matching.Length != scan.Entries.Count || !matching.SequenceEqual(rules.Playlist);
        }
        view.RotationLabel.Text = _text.GetString(canUpdate ? "Albums_Update" : "Albums_Play");
        view.RotationButton.ToolTip = view.RotationLabel.Text;
        ScheduleGalleryScan();
    }

    private async void Gallery_CollectionAction(GalleryCommand command, Guid? id)
    {
        if (_collections is not { } library || _gallery is not { Busy: false } model ||
            GalleryHost.Content is not LocalGalleryView view || DialogHost.Content is not null)
        {
            return;
        }

        try
        {
            await RunGalleryActionAsync(async (_, token) =>
            {
                try
                {
                    await ExecuteCollectionAsync(command, id, library, model, view, token);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    if (library.Protected)
                    {
                        RefreshGallerySelection(view, view.AlbumId, refresh: true);
                    }
                    else
                    {
                        model.Error = _text.GetString("Albums_Failed");
                    }
                }
            });
        }
        catch (Exception error)
        {
            ReportUnexpectedError(error);
        }
    }

    private async Task ExecuteCollectionAsync(GalleryCommand command, Guid? id,
        GalleryCollections library, LocalGalleryViewModel model, LocalGalleryView view, CancellationToken token)
    {
        var source = view.AlbumId;
        var document = library.Document;
        var album = document.Albums.FirstOrDefault(a => a.Id == id);
        var files = model.Selection.Select(entry => entry.Path).ToArray();
        GalleryDocument? updated = null;
        switch (command)
        {
            case GalleryCommand.Show:
                RefreshGallerySelection(view, id, refresh: false);
                return;
            case GalleryCommand.Favorite:
                updated = document.ToggleFavorites(files);
                break;
            case GalleryCommand.Sync:
                var picker = new OpenFolderDialog { Title = _text.GetString("Albums_Sync"), Multiselect = false };
                if (_lastGallerySources is [var current] && LocalMediaCatalog.IsLocalPath(current) &&
                    LocalMediaCatalog.InferKind(current) == MediaKind.None)
                {
                    picker.InitialDirectory = current;
                }

                if (picker.ShowDialog(this) != true || token.IsCancellationRequested)
                {
                    return;
                }

                var location = Path.TrimEndingDirectorySeparator(picker.FolderName);
                if (GalleryDocument.Paths.Equals(location, library.StudioFolder))
                {
                    await library.RefreshAsync(token);
                    token.ThrowIfCancellationRequested();
                    RefreshGallerySelection(view, GalleryDocument.StudioId, refresh: false);
                    return;
                }

                if (document.Albums.FirstOrDefault(a => GalleryDocument.Paths.Equals(a.Folder, location)) is { } existing)
                {
                    RefreshGallerySelection(view, existing.Id, refresh: false);
                    return;
                }

                if (!await CheckFolderAsync(location, token))
                {
                    model.Error = _text.GetString("Albums_NoFolder");
                    return;
                }

                updated = document.Watch(location, out var watched);
                source = watched;
                break;
            case GalleryCommand.Create:
            case GalleryCommand.CreateSelection:
                var label = await AskAlbumNameAsync(null, token);
                if (label is null)
                {
                    return;
                }

                updated = document.AddGroup(label, command == GalleryCommand.Create ? [] : files, out var created);
                if (command == GalleryCommand.CreateSelection)
                {
                    source = created;
                }
                break;
            case GalleryCommand.Add when album is { Folder: null }:
            case GalleryCommand.RemoveFromGroup when album is { Folder: null }:
                updated = document.ChangeMembers(album.Id, files, command == GalleryCommand.Add);
                if (command == GalleryCommand.Add)
                {
                    source = album.Id;
                }
                break;
            case GalleryCommand.Rename when album is not null:
                var name = await AskAlbumNameAsync(album, token);
                if (name is not null)
                {
                    updated = document with
                    {
                        Albums = document.Albums.Select(item => item.Id == album.Id ? item with { Name = name } : item).ToArray(),
                    };
                }
                break;
            case GalleryCommand.Forget when album is not null:
                if (await ConfirmAlbumActionAsync(album.Folder is null ? "Albums_Remove" : "Albums_Stop",
                        album.Name, token))
                {
                    updated = document.Remove(album.Id);
                    source = null;
                }
                break;
            case GalleryCommand.Reset:
                if (await ConfirmAlbumActionAsync("Albums_Reset", _text.GetString("Albums_Unreadable"), token))
                {
                    ResetGallery();
                    RefreshGallerySelection(view, null, refresh: false);
                }
                return;
            case GalleryCommand.Missing:
                updated = await ManageMissingAsync(library, token);
                break;
            case GalleryCommand.MissingProfiles:
                CloseGallery(restoreFocus: false);
                Library_ProfileLibraryRequested(this, new RoutedEventArgs());
                if (GalleryHost.Content is ProfileLibraryView { DataContext: ProfileLibraryViewModel profiles })
                {
                    profiles.Filter = ProfileFilter.Missing;
                }
                return;
            case GalleryCommand.Slideshow:
                await StartGallerySlideshowAsync(model, source, token);
                return;
        }

        if (updated is not null)
        {
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(library.Document, document))
            {
                throw new InvalidDataException("The gallery was reset.");
            }

            library.Save(updated);
            await library.RefreshAsync(token);
            token.ThrowIfCancellationRequested();
            RefreshGallerySelection(view, source, refresh: view.AlbumId == source);
        }
    }

    private static Task<bool> CheckFolderAsync(string path, CancellationToken token) =>
        Task.Run(() => LocalMediaCatalog.IsLocalPath(path) &&
            LocalMediaCatalog.Discover([path], token) is { UnavailableSources: 0 } scan &&
            !scan.Entries.Any(e => GalleryDocument.Paths.Equals(path, e.Path)) &&
            Directory.Exists(path), token);

    private async Task<string?> AskAlbumNameAsync(GalleryAlbum? album, CancellationToken token)
    {
        var title = _text.GetString(album is null ? "Albums_New" : "Albums_Rename");
        var input = new TextBox { Text = album?.Name ?? string.Empty, MinWidth = 300, MaxLength = 50 };
        System.Windows.Automation.AutomationProperties.SetName(input, title);
        input.Loaded += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
        };
        var dialog = new ContentDialog(DialogHost)
        {
            Title = title,
            Content = input,
            PrimaryButtonText = _text.GetString("Action_Save"),
            CloseButtonText = _text.GetString("Action_Cancel"),
        };
        dialog.Closing += (_, args) =>
        {
            if (args.Result == ContentDialogResult.Primary &&
                (string.IsNullOrWhiteSpace(input.Text) || _collections!.Document.Albums.Any(item =>
                    item.Id != album?.Id && GalleryDocument.Paths.Equals(item.Name, input.Text.Trim()))))
            {
                args.Cancel = true;
                dialog.Title = _text.GetString("Albums_NameRequired");
                input.Focus();
                input.SelectAll();
            }
        };
        return await dialog.ShowAsync(token) == ContentDialogResult.Primary ? input.Text.Trim() : null;
    }

    private async Task<bool> ConfirmAlbumActionAsync(string key, string name, CancellationToken token)
    {
        var dialog = new ContentDialog(DialogHost)
        {
            Title = name,
            PrimaryButtonText = _text.GetString(key),
            PrimaryButtonAppearance = ControlAppearance.Danger,
            CloseButtonText = _text.GetString("Action_Cancel"),
        };
        return await dialog.ShowAsync(token) == ContentDialogResult.Primary;
    }

    private async Task<GalleryDocument?> ManageMissingAsync(GalleryCollections library, CancellationToken token)
    {
        var missing = library.Snapshot.Missing;
        if (missing.Length == 0)
        {
            return null;
        }

        var title = _text.GetString("Albums_Missing");
        var items = new System.Windows.Controls.ListBox
        {
            ItemsSource = missing,
            DisplayMemberPath = nameof(MissingGalleryItem.Path),
            MaxHeight = 216,
            Width = 424,
            SelectedIndex = 0,
        };
        System.Windows.Automation.AutomationProperties.SetName(items, title);
        var dialog = new ContentDialog(DialogHost)
        {
            Title = title,
            Content = items,
            DialogWidth = 544,
            PrimaryButtonText = _text.GetString("Albums_Relink"),
            SecondaryButtonText = _text.GetString("Albums_RemoveRecord"),
            CloseButtonText = _text.GetString("Action_Cancel"),
        };
        var action = await dialog.ShowAsync(token);
        if (action == ContentDialogResult.None || items.SelectedItem is not MissingGalleryItem selected)
        {
            return null;
        }

        token.ThrowIfCancellationRequested();
        string? replacement = null;
        if (action == ContentDialogResult.Primary)
        {
            replacement = ChooseReplacement(selected.Folder, LocalMediaCatalog.InferKind(selected.Path),
                _text.GetString("Albums_Relink"));
            if (replacement is null)
            {
                return null;
            }

            replacement = Path.TrimEndingDirectorySeparator(Path.GetFullPath(replacement));
            if (selected.Folder)
            {
                if (!await CheckFolderAsync(replacement, token))
                {
                    throw new InvalidDataException("The selected folder is unavailable.");
                }
            }
            else
            {
                var path = replacement;
                if (!await Task.Run(() => LocalMediaCatalog.IsSingleMediaFile(path), token))
                {
                    throw new InvalidDataException("The selected file is unavailable.");
                }
            }
        }

        return library.Document.Replace(selected.Path, replacement);
    }

    private static string[] PathsToImport(IEnumerable<string> paths, SettingsV3 settings)
    {
        var used = SwitchingController.Choices(settings).Select(p => p.MediaId).ToHashSet();
        var existing = settings.MediaCatalog.Where(m => m.SourceKind == MediaSourceKind.LocalFile &&
            used.Contains(m.MediaId)).Select(m => m.SourceIdentifier);
        return paths.Except(existing, GalleryDocument.Paths).ToArray();
    }

    private async Task StartGallerySlideshowAsync(LocalGalleryViewModel model, Guid? source,
        CancellationToken token)
    {
        if (_switching is null || _switching.NeedsReset)
        {
            model.Error = _text.GetString("Albums_SwitchingError");
            return;
        }

        var paths = (model.Multiple ? model.Selection : model.VisibleEntries).Select(e => e.Path).ToArray();
        if (paths.Length < 2)
        {
            return;
        }

        // A partial selection is an ordinary manual playlist, independent of later additions.
        if (model.Multiple || model.Filter != MediaKind.None || !string.IsNullOrWhiteSpace(model.Query))
        {
            source = null;
        }

        var baseline = _viewModel.ConfigurationState.Draft;
        var selected = PathsToImport(paths, baseline);
        var staged = selected.Length == 0 ? baseline
            : await _viewModel.StageSwitchingFilesAsync(baseline, selected, token);
        token.ThrowIfCancellationRequested();
        if (!SettingsV3Comparer.DurableEquals(baseline, _viewModel.ConfigurationState.Draft))
        {
            model.Error = _text.GetString("Gallery_Retry");
            return;
        }

        var order = source is not null && _switching.Rules.GalleryAlbumId == source
            ? _switching.Rules.Playlist : [];
        var ids = GalleryCollections.MatchProfiles(paths, staged, order);
        if (ids.Length != paths.Length)
        {
            model.Error = _text.GetString("Gallery_Retry");
            return;
        }

        await ShowSwitchingAsync(SelectSwitchingFiles, new GalleryPlaylist(staged, ids, source));
    }

    private sealed record GalleryPlaylist(SettingsV3 Staged, Guid[] Ids, Guid? Source);
}
