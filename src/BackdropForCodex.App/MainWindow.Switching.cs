using System.Globalization;
using System.Windows;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Switching;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Settings;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace BackdropForCodex.App;

public partial class MainWindow
{
    private ISwitchingController? _switching;

    internal void AttachSwitching(ISwitchingController controller)
    {
        ArgumentNullException.ThrowIfNull(controller);
        _switching = controller;
        SwitchingButton.Visibility = Visibility.Visible;
    }

    private async void Switching_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ShowSwitchingAsync();
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
    }

    internal Task ShowSwitchingAsync() => ShowSwitchingAsync(SelectSwitchingFiles);

    private string[] SelectSwitchingFiles()
    {
        var picker = CreateWallpaperPicker();
        return picker.ShowDialog(this) == true ? picker.FileNames : [];
    }

    internal Task ShowSwitchingAsync(Func<string[]> selectFiles) => ShowSwitchingAsync(selectFiles, null);

    private async Task ShowSwitchingAsync(Func<string[]> selectFiles, GalleryPlaylist? selection)
    {
        ArgumentNullException.ThrowIfNull(selectFiles);
        if (_switching is null || _allowClose)
        {
            return;
        }

        await InitializeAsync();
        if (selection is null && _switching.Rules.GalleryAlbumId is not null && _collections is { } library &&
            !_allowClose && DialogHost.Content is null)
        {
            await library.RefreshAsync(CancellationToken.None);
        }

        if (_allowClose || !_viewModel.CanOpenSettings || DialogHost.Content is not null)
        {
            return;
        }

        var controller = _switching;
        var baseline = _viewModel.ConfigurationState.Draft;
        var staged = selection?.Staged ?? baseline;
        var includeDraft = selection is not null && !SettingsV3Comparer.UiDirtyEquals(staged, _viewModel.SavedDesired) ||
            _viewModel.IsDraftDirty &&
            !SwitchingController.Choices(baseline).SequenceEqual(SwitchingController.Choices(_viewModel.SavedDesired));
        var editor = new SwitchingDialogContent(controller, staged, _text, includeDraft || selection is not null);
        string? AlbumName(Guid? id) => id == GalleryDocument.FavoritesId ? _text.GetString("Albums_Favorites") :
            id == GalleryDocument.StudioId ? _text.GetString("Albums_Studio") :
            _collections?.Document.Albums.FirstOrDefault(a => a.Id == id)?.Name;
        if (!controller.NeedsReset)
        {
            var source = selection is null ? controller.Rules.GalleryAlbumId : selection.Source;
            var name = AlbumName(source);
            if (selection is not null)
            {
                editor.LoadPlaylist(selection.Ids, selection.Source, name);
            }
            else if (source is { } albumId && controller.Rules.Mode is SwitchingMode.Playlist or SwitchingMode.Off)
            {
                var paths = _collections?.Snapshot.Scans.GetValueOrDefault(albumId)?.Entries.Select(item => item.Path) ?? [];
                editor.LoadPlaylist(GalleryCollections.MatchProfiles(paths, staged, controller.Rules.Playlist),
                    name is null ? null : albumId, name);
            }
        }
        string[] PendingFiles() => editor.AlbumId is { } id &&
            _collections?.Snapshot.Scans.GetValueOrDefault(id) is { } album
                ? PathsToImport(album.Entries.Select(item => item.Path), staged) : [];
        var busy = false;
        var importing = false;
        var saved = false;
        var syncFirst = false;
        using var lifetime = new CancellationTokenSource();
        var dialog = new ContentDialog(DialogHost)
        {
            Title = _text.GetString("SmartEditor_Title"),
            Content = editor,
            PrimaryButtonAppearance = ControlAppearance.Primary,
            CloseButtonText = _text.GetString("Action_Cancel"),
            DialogWidth = 576,
            DialogMaxWidth = 600,
        };
        if (controller.Rules.Mode != SwitchingMode.Off && !controller.NeedsReset)
        {
            dialog.SecondaryButtonText = _text.GetString("SmartEditor_Off");
        }

        // An empty Global is usable only when a page override starts an observer.
        // Scene and Web projects cannot hand their renderer to a playlist.
        bool NeedsGlobal()
        {
            var global = staged.ResolveProfile(SemanticRegion.Global);
            return !controller.NeedsReset &&
                (!RegionWallpaperPlan.CanBind(staged, global) ||
                 global.MediaId is null && !RegionWallpaperPlan.IsActive(staged)) &&
                staged.Profiles.Any(p => p.MediaId.HasValue && RegionWallpaperPlan.CanBind(staged, p));
        }

        void Refresh()
        {
            editor.SizeToWindow(ActualHeight);
            dialog.DialogMaxHeight = Math.Max(420, ActualHeight - 24);
            editor.IsEnabled = !busy;
            editor.AddFiles.Visibility = editor.NeedsFiles || !_viewModel.CanEditDraft
                ? Visibility.Collapsed : Visibility.Visible;
            var pending = PendingFiles().Length;
            syncFirst = pending != 0 && (editor.NeedsSelection || editor.NeedsFiles) && _viewModel.CanEditDraft;
            editor.SyncAlbum.Visibility = pending != 0 && !syncFirst && _viewModel.CanEditDraft
                ? Visibility.Visible : Visibility.Collapsed;
            var syncLabel = string.Format(CultureInfo.CurrentCulture, _text.GetString("Albums_Import"), pending);
            editor.SyncAlbum.Content = syncLabel;
            dialog.IsEnabled = !busy || importing;
            dialog.PrimaryButtonText = busy ? _text.GetString("SmartEditor_Working")
                : syncFirst ? syncLabel
                : editor.NeedsSelection || editor.NeedsFiles || controller.NeedsReset ? editor.ActionLabel
                : NeedsGlobal() ? _text.GetString(_viewModel.IsDraftDirty ? "SmartEditor_SaveGlobalDraft" : "SmartEditor_SaveGlobal")
                : includeDraft ? _text.GetString(_viewModel.IsDraftDirty ? "SmartEditor_SaveDraft" : "SmartEditor_SaveFiles")
                : editor.ActionLabel;
        }

        void Resize(object sender, SizeChangedEventArgs args) => Refresh();

        void ChooseFiles() => AddFiles(fromAlbum: false);

        async void AddFiles(bool fromAlbum)
        {
            if (busy)
            {
                return;
            }

            if (!_viewModel.CanEditDraft)
            {
                editor.ShowError(_text.GetString("SmartEditor_SaveFailed"));
                return;
            }

            try
            {
                var source = fromAlbum ? editor.AlbumId : null;
                var paths = fromAlbum ? PendingFiles() : selectFiles();
                if (paths.Length == 0)
                {
                    return;
                }

                busy = importing = true;
                Refresh();
                var next = await _viewModel.StageSwitchingFilesAsync(staged, paths, lifetime.Token);
                if (lifetime.IsCancellationRequested)
                {
                    return;
                }

                var count = staged.Profiles.Count;
                var order = editor.PlaylistOrder;
                staged = next;
                includeDraft = true;
                editor.AppendProfiles(staged, count);
                if (source is { } albumId && _collections?.Snapshot.Scans.GetValueOrDefault(albumId) is { } scan)
                {
                    var all = scan.Entries.Select(e => e.Path);
                    editor.LoadPlaylist(GalleryCollections.MatchProfiles(all, staged, order),
                        source, AlbumName(source));
                }
            }
            catch (OperationCanceledException)
            {
                // Closing the editor cancels an outstanding import.
            }
            catch (Exception)
            {
                editor.ShowError(_text.GetString("SmartEditor_ImportFailed"));
            }
            finally
            {
                busy = importing = false;
                if (!lifetime.IsCancellationRequested)
                {
                    Refresh();
                }
            }
        }

        async Task SaveProfilesAsync()
        {
            if (editor.BuildRules() is not { } rules)
            {
                return;
            }

            busy = true;
            Refresh();
            try
            {
                var candidate = staged;
                if (NeedsGlobal())
                {
                    var start = controller.StartingProfile(rules);
                    candidate = (staged with
                    {
                        RegionBindings = new Dictionary<SemanticRegion, Guid>(staged.RegionBindings)
                        {
                            [SemanticRegion.Global] = start,
                        },
                    }).CreateSnapshot();
                }

                if (!await _viewModel.SaveSwitchingDraftAsync(baseline, candidate))
                {
                    if (SettingsV3Comparer.DurableEquals(candidate, _viewModel.ConfigurationState.Draft))
                    {
                        baseline = staged = candidate;
                        includeDraft = true;
                    }

                    editor.ShowError(_text.GetString("SmartEditor_SaveFailed"));
                    return;
                }

                includeDraft = false;
                baseline = staged = _viewModel.ConfigurationState.Draft;
                saved = editor.TrySave();
            }
            catch (Exception)
            {
                editor.ShowError(_text.GetString("SmartEditor_SaveFailed"));
            }
            finally
            {
                busy = false;
                Refresh();
            }

            if (saved && !_allowClose && DialogHost.Content == dialog)
            {
                // Complete the original close request after the profile write finishes.
                await Dispatcher.InvokeAsync(() => dialog.Hide(ContentDialogResult.Primary));
            }
        }

        editor.Changed += Refresh;
        editor.FilesRequested += ChooseFiles;
        editor.SyncAlbum.Click += (_, _) => AddFiles(fromAlbum: true);
        dialog.Closing += (sender, args) =>
        {
            if (busy)
            {
                args.Cancel = !_allowClose && !(importing && args.Result == ContentDialogResult.None);
            }
            else if (args.Result == ContentDialogResult.Secondary)
            {
                args.Cancel = !editor.TrySave(disable: true);
            }
            else if (args.Result == ContentDialogResult.Primary && !saved)
            {
                if (syncFirst)
                {
                    args.Cancel = true;
                    AddFiles(fromAlbum: true);
                }
                else if (editor.NeedsFiles)
                {
                    args.Cancel = true;
                    ChooseFiles();
                }
                else if (editor.NeedsSelection)
                {
                    args.Cancel = true;
                    editor.Queue.SelectAll();
                }
                else if ((includeDraft || NeedsGlobal()) && !controller.NeedsReset)
                {
                    args.Cancel = true;
                    _ = SaveProfilesAsync();
                }
                else
                {
                    args.Cancel = !editor.TrySave();
                }
            }
        };
        Refresh();
        SizeChanged += Resize;
        ContentDialogResult result;
        try
        {
            result = await dialog.ShowAsync(CancellationToken.None);
        }
        finally
        {
            SizeChanged -= Resize;
            lifetime.Cancel();
        }

        if (result is ContentDialogResult.Primary or ContentDialogResult.Secondary && !_allowClose)
        {
            if (selection is not null && result == ContentDialogResult.Primary)
            {
                CloseGallery(restoreFocus: false);
                SetMobilePane(MobileWorkbenchPane.Preview);
            }

            var needsApply = controller is SwitchingController playback ? playback.NeedsApply :
                controller.Rules.Mode != SwitchingMode.Off && (!_viewModel.IsActive || _viewModel.IsSavedButInactive);
            _viewModel.ConfirmSwitching(controller.Rules.Mode, needsApply);
            if (needsApply)
            {
                ApplyActionButton.Focus();
            }
        }
    }

    private OpenFileDialog CreateWallpaperPicker() => new()
    {
        Title = _text.GetStringOrFallback("Dialog_SelectWallpaperMediaTitle", "Choose wallpaper media"),
        Filter = _text.GetStringOrFallback("Dialog_WallpaperMediaFilter",
            "Supported media|*.png;*.jpg;*.jpeg;*.webp;*.mp4;*.webm|Images|*.png;*.jpg;*.jpeg;*.webp|Videos|*.mp4;*.webm"),
        CheckFileExists = true,
        Multiselect = true,
    };
}
