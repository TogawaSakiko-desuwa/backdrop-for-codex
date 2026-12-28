using System.IO;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace BackdropForCodex.App;

public partial class MainWindow
{
    private bool _checkingStudioDraft;

    private IEnumerable<string?> DeferredStudioSources()
    {
        for (var draft = _deferredStudioDraft; draft is not null; draft = draft.Deferred)
        {
            yield return draft.Active.Current.SourcePath;
            yield return draft.Active.RenderedFallback?.Project.SourcePath;
            yield return draft.Other?.Current.SourcePath;
            yield return draft.Other?.RenderedFallback?.Project.SourcePath;
        }
    }

    private async Task ClearStudioRecoveryAsync()
    {
        if (StudioFolder is { } folder)
        {
            await StudioProject.WriteDraftAsync(folder, null, CancellationToken.None);
        }
    }

    private async Task<bool> DiscardRecoveryAsync()
    {
        try
        {
            if (StudioFolder is { } folder)
            {
                await StudioProject.WriteDraftAsync(folder, _deferredStudioDraft, CancellationToken.None);
            }

            return true;
        }
        catch (Exception error) when (WallpaperStudioViewModel.ProjectUnavailable(error))
        {
            return await ConfirmStaleDraftAsync();
        }
    }

    private async Task<(ContentDialogResult Choice, StudioDraft Selected, bool SetAside)> ChooseStudioDraftAsync(
        StudioDraft draft)
    {
        var picker = new StudioDraftPicker(draft, _text);
        var dialog = new ContentDialog(DialogHost)
        {
            Title = _text.GetString("Project_RecoverTitle"),
            Content = picker,
            PrimaryButtonText = _text.GetString("Project_Recover"),
            SecondaryButtonText = _text.GetString("Project_Discard"),
            CloseButtonText = _text.GetString("Action_Cancel"),
            DialogMaxWidth = 540,
        };
        var setAside = false;
        picker.SetAside.Click += (_, _) =>
        {
            setAside = true;
            dialog.Hide(ContentDialogResult.None);
        };

        var choice = await dialog.ShowAsync(CancellationToken.None);
        return (choice, picker.Selected, setAside);
    }

    // Offer recovery on entry to the studio. In particular, a tray launch
    // or an update trial must never open, decode or apply a saved source.
    private async Task<bool> TryRecoverStudioAsync()
    {
        if (StudioFolder is not { } folder)
        {
            return false;
        }

        if (_checkingStudioDraft)
        {
            return true;
        }

        _deferredStudioDraft = null;
        try
        {
            if (!StudioProject.DraftExists(folder))
            {
                return false;
            }
        }
        catch (Exception error) when (WallpaperStudioViewModel.ProjectUnavailable(error))
        {
            // A blocked private folder must not prevent ordinary Save as.
            return false;
        }

        _checkingStudioDraft = true;
        var request = ++_localRequest;
        var gallery = _gallery;
        var owner = _viewModel.SelectedProfileCard?.ProfileId;
        _openingPhoto?.Cancel();
        using var load = new CancellationTokenSource();
        _openingPhoto = load;
        bool IsCurrent() => _localRequest == request && !load.IsCancellationRequested && !_allowClose &&
            _studio is null && _gallery == gallery && DialogHost.Content is null &&
            _viewModel.CanEdit && owner == _viewModel.SelectedProfileCard?.ProfileId;
        WallpaperStudioViewModel? first = null;
        WallpaperStudioViewModel? second = null;
        try
        {
            StudioDraft? draft;
            try
            {
                draft = await StudioProject.ReadDraftAsync(folder, load.Token);
            }
            catch (Exception error) when (WallpaperStudioViewModel.ProjectUnavailable(error))
            {
                if (!IsCurrent() || await StudioChoiceAsync("Project_Unreadable", "Project_Discard") != ContentDialogResult.Primary ||
                    !IsCurrent())
                {
                    return true;
                }

                return !await DiscardRecoveryAsync() || !IsCurrent();
            }

            if (draft is null || !IsCurrent())
            {
                return !IsCurrent();
            }

            var (choice, selected, setAside) = await ChooseStudioDraftAsync(draft);
            if (!IsCurrent())
            {
                return true;
            }

            if (setAside)
            {
                // Leave the original checkpoint intact until a new session has edits.
                _deferredStudioDraft = draft;
                return false;
            }

            if (choice == ContentDialogResult.None)
            {
                return true;
            }

            var reordered = !ReferenceEquals(selected, draft);
            draft = selected;
            _deferredStudioDraft = draft.Deferred;
            if (choice == ContentDialogResult.Primary)
            {
                first = await RestoreStudioEditAsync(draft.Active, IsCurrent, load.Token);
                if (draft.Other is { } other && IsCurrent())
                {
                    second = await RestoreStudioEditAsync(other, IsCurrent, load.Token);
                }
            }

            if (!IsCurrent())
            {
                return true;
            }

            if (first is null && second is null)
            {
                return !await DiscardRecoveryAsync() || !IsCurrent();
            }

            _otherStudio = first is not null ? second : null;
            _ownsStudioDraft = true;
            var changed = reordered || first is null || first.SourcePath != draft.Active.Current.SourcePath ||
                draft.Other is not null && (second is null || second.SourcePath != draft.Other.Current.SourcePath);
            ShowStudio((first ?? second)!);
            first = second = null;
            if (changed)
            {
                _ = await FlushStudioDraftAsync();
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            // Nothing is consumed until all requested sources are ready.
            return true;
        }
        catch (Exception error) when (WallpaperStudioViewModel.ProjectUnavailable(error))
        {
            if (IsCurrent())
            {
                ReportUnexpectedError(error);
            }

            return true;
        }
        finally
        {
            first?.Dispose();
            second?.Dispose();
            if (_openingPhoto == load)
            {
                _openingPhoto = null;
            }

            _checkingStudioDraft = false;
        }
    }

    private async Task<WallpaperStudioViewModel?> RestoreStudioEditAsync(
        StudioDraftEdit edit, Func<bool> isCurrent, CancellationToken token)
    {
        var project = edit.Current with { ExpectedSourceHash = edit.SourceHash };
        while (isCurrent())
        {
            try
            {
                var restored = await WallpaperStudioViewModel.OpenProjectAsync(_text, project, token, edit.Saved);
                if (edit.RenderedFallback is { } fallback)
                {
                    restored.MissingSource = fallback.Project with { ExpectedSourceHash = fallback.SourceHash };
                }

                return restored;
            }
            catch (Exception error) when (WallpaperStudioViewModel.ProjectUnavailable(error) && project.SourcePath is not null)
            {
                if (!isCurrent())
                {
                    break;
                }

                var choice = await StudioChoiceAsync("Project_FindTitle", "Project_Locate", "Project_Discard",
                    Path.GetFileName(edit.Current.SourcePath));
                if (!isCurrent() || choice == ContentDialogResult.None)
                {
                    break;
                }

                if (choice == ContentDialogResult.Secondary)
                {
                    return null;
                }

                if (PickStudioSource() is not { } path)
                {
                    break;
                }

                try
                {
                    project = project.WithSource(path);
                }
                catch (InvalidDataException)
                {
                    // Keep the original hash and ask again for a compatible file.
                }
            }
        }

        throw new OperationCanceledException(token);
    }

    private string? PickStudioSource()
    {
        var picker = new OpenFileDialog
        {
            Title = _text.GetString("Project_Locate"),
            Filter = _text.GetString("Studio_Images"),
            Multiselect = false,
            CheckFileExists = true,
        };
        return picker.ShowDialog(this) == true ? picker.FileName : null;
    }

    private async void Studio_LocateRequested(object? sender, EventArgs e)
    {
        try
        {
            if (_studio is { CanEdit: true, CanLocateSource: true } && PickStudioSource() is { } path)
            {
                await RelinkStudioSourceAsync(path);
            }
        }
        catch (Exception error)
        {
            ReportUnexpectedError(error);
        }
    }

    internal async Task RelinkStudioSourceAsync(string path)
    {
        if (_studio is not { CanEdit: true, MissingSource: { } project, SourcePath: { } output } active ||
            _allowClose || _leavingStudio || DialogHost.Content is not null)
        {
            return;
        }

        var request = ++_localRequest;
        using var load = new CancellationTokenSource();
        _openingPhoto = load;
        active.LoadingPhoto = true;
        WallpaperStudioViewModel? next = null;
        bool IsCurrent() => request == _localRequest && !_allowClose && !load.IsCancellationRequested &&
            _studio == active && _viewModel.CanEdit && _studioProfile == _viewModel.SelectedProfileCard?.ProfileId &&
            DialogHost.Content is null;
        try
        {
            next = await WallpaperStudioViewModel.OpenProjectAsync(_text, project.WithSource(path), load.Token);
            if (!IsCurrent() || !await ConfirmStudioReplacementAsync(next) || !IsCurrent())
            {
                return;
            }

            // The decoder has checked the original content fingerprint. Recheck
            // the render and the archive before replacing only the source path.
            await project.RelinkAsync(StudioFolder, output, next.VerifiedSource!, load.Token);
            if (IsCurrent())
            {
                ShowStudio(next);
                next = null;
                _ = await FlushStudioDraftAsync();
            }
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested)
        {
        }
        catch (Exception error) when (WallpaperStudioViewModel.ProjectUnavailable(error))
        {
            if (IsCurrent())
            {
                active.ShowError(next is null ? "Project_SourceMismatch" : "Project_RelinkFailed");
            }
        }
        finally
        {
            next?.Dispose();
            if (_openingPhoto == load)
            {
                _openingPhoto = null;
            }

            active.LoadingPhoto = false;
        }
    }
}
