using System.Windows;
using System.Windows.Threading;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.App.ViewModels;
using Wpf.Ui.Controls;

namespace BackdropForCodex.App;

public partial class MainWindow
{
    private DispatcherTimer? _studioDraftTimer;
    private CancellationTokenSource? _studioDraftWriter;
    private Task<bool> _studioDraftWrite = Task.FromResult(true);
    private bool _ownsStudioDraft;
    private StudioDraft? _deferredStudioDraft;
    private bool _leavingStudio;

    private bool HasStudioEdits =>
        _studio is { HasUnsavedEdits: true } || _otherStudio is { HasUnsavedEdits: true };

    private void Studio_DocumentChanged(object? sender, EventArgs e)
    {
        if (_studio is null || StudioFolder is null || _leavingStudio)
        {
            return;
        }

        // Don't restart the timer for each pointer move. Even a long drag
        // should leave a recent checkpoint if the process is interrupted.
        if (_studioDraftTimer is null)
        {
            // Continuous input can starve a Background tick. Capture the edit on
            // the normal UI queue and keep hashing and file I/O on workers.
            _studioDraftTimer = new DispatcherTimer(DispatcherPriority.Normal)
            {
                Interval = TimeSpan.FromMilliseconds(750),
            };
            _studioDraftTimer.Tick += StudioDraftTimer_Tick;
        }

        _studioDraftTimer.Start();
    }

    private async void StudioDraftTimer_Tick(object? sender, EventArgs e)
    {
        _studioDraftTimer?.Stop();
        _ = await FlushStudioDraftAsync();
    }

    internal Task<bool> FlushStudioDraftAsync(bool discard = false)
    {
        _studioDraftTimer?.Stop();
        var active = !discard && _studio is { HasUnsavedEdits: true } ? _studio : null;
        var other = !discard && _otherStudio is { HasUnsavedEdits: true } ? _otherStudio : null;
        if (StudioFolder is not { } folder ||
            active is null && other is null && !_ownsStudioDraft && _studioDraftWriter is null)
        {
            return Task.FromResult(active is null && other is null);
        }

        _studioDraftWriter?.Cancel();
        var request = new CancellationTokenSource();
        _studioDraftWriter = request;
        _studioDraftWrite = WriteStudioDraftAsync(_studioDraftWrite, folder, active, other, request);
        return _studioDraftWrite;
    }

    private async Task<bool> WriteStudioDraftAsync(Task previous, string folder,
        WallpaperStudioViewModel? active, WallpaperStudioViewModel? other, CancellationTokenSource request)
    {
        try
        {
            // Serialize publication and deletion. A delayed autosave cannot
            // bring back a draft that the user has already discarded.
            await previous;
            var token = request.Token;
            token.ThrowIfCancellationRequested();
            var first = active ?? other;
            StudioDraft? draft = null;
            if (first is not null)
            {
                var current = await first.CaptureDraftAsync(token);
                var second = active is not null && other is not null ? await other.CaptureDraftAsync(token) : null;
                draft = new StudioDraft(current, second, _deferredStudioDraft);
            }

            if (draft is not null || _ownsStudioDraft)
            {
                await StudioProject.WriteDraftAsync(folder, draft ?? _deferredStudioDraft, token);
                _ownsStudioDraft = draft is not null;
            }

            return _studioDraftWriter == request;
        }
        catch (OperationCanceledException)
        {
            // A newer edit or an explicit discard superseded this snapshot.
        }
        catch (Exception error) when (WallpaperStudioViewModel.ProjectUnavailable(error))
        {
            if (_studioDraftWriter == request)
            {
                _studio?.ShowError("Project_DraftFailed");
            }
        }
        finally
        {
            if (_studioDraftWriter == request)
            {
                _studioDraftWriter = null;
            }

            request.Dispose();
        }

        return false;
    }

    private async Task<ContentDialogResult> StudioChoiceAsync(
        string title, string primary, string? secondary = null, string? message = null)
    {
        if (DialogHost.Content is not null || _allowClose)
        {
            return ContentDialogResult.None;
        }

        var dialog = new ContentDialog(DialogHost)
        {
            Title = _text.GetString(title),
            Content = message is null ? null : new System.Windows.Controls.TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 440,
            },
            PrimaryButtonText = _text.GetString(primary),
            PrimaryButtonAppearance = primary == "Project_Discard" ? ControlAppearance.Danger : ControlAppearance.Primary,
            SecondaryButtonText = secondary is null ? string.Empty : _text.GetString(secondary),
            CloseButtonText = _text.GetString("Action_Cancel"),
            DialogMaxWidth = 540,
        };
        return await dialog.ShowAsync(CancellationToken.None);
    }

    private async Task<ContentDialogResult> KeepStudioDraftAsync(string title, bool exporting = false)
    {
        var message = exporting ? _text.GetString("Project_StopExport") : null;
        if (StudioFolder is null)
        {
            return await StudioChoiceAsync(title, "Project_Discard", message: message) == ContentDialogResult.Primary
                ? ContentDialogResult.Secondary : ContentDialogResult.None;
        }

        return await StudioChoiceAsync(title, "Project_KeepDraft", "Project_Discard", message);
    }

    private bool RequestStudioBack()
    {
        if (_studio is null)
        {
            return false;
        }

        Studio_BackRequested(null, EventArgs.Empty);
        return true;
    }

    private async void Studio_BackRequested(object? sender, EventArgs e)
    {
        try
        {
            _ = await LeaveStudioAsync(shutdown: false);
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
    }

    private async Task<bool> LeaveStudioAsync(bool shutdown)
    {
        if (_studio is not { } studio)
        {
            return true;
        }

        if (_leavingStudio || DialogHost.Content is not null)
        {
            return false;
        }

        _leavingStudio = true;
        StudioHost.IsEnabled = false;
        try
        {
            _openingPhoto?.Cancel();
            if (shutdown && (HasStudioEdits || studio.IsExporting))
            {
                OpenWorkbench();
            }

            var discard = false;
            if (HasStudioEdits)
            {
                var title = _otherStudio is not { HasUnsavedEdits: true } other ? "Project_KeepTitle" :
                    studio.HasUnsavedEdits ? "Project_KeepBothTitle" :
                    other.IsLocal ? "Project_KeepLocalTitle" : "Project_KeepDesignTitle";
                var choice = await KeepStudioDraftAsync(title, studio.IsExporting);
                if (choice == ContentDialogResult.None)
                {
                    return false;
                }

                discard = choice == ContentDialogResult.Secondary;
            }
            else if (studio.IsExporting && await StudioChoiceAsync("Project_StopExportTitle", "Project_Stop")
                     != ContentDialogResult.Primary)
            {
                return false;
            }

            if (_studio != studio || _allowClose)
            {
                return false;
            }

            studio.CancelExport();
            if (!await FinishStudioDraftAsync(discard) || _studio != studio || _allowClose)
            {
                return false;
            }

            CloseStudio(restoreFocus: !shutdown);
            return true;
        }
        finally
        {
            _leavingStudio = false;
            StudioHost.IsEnabled = true;
        }
    }

    private async Task<bool> FinishStudioDraftAsync(bool discard)
    {
        if (await FlushStudioDraftAsync(discard))
        {
            return true;
        }

        // Never turn a failed Keep into a discard. Conversely, a read-only
        // stale checkpoint should not trap the user in a clean editor.
        return (discard || !HasStudioEdits) && _ownsStudioDraft && await ConfirmStaleDraftAsync();
    }

    private async Task<bool> ConfirmStaleDraftAsync() =>
        await StudioChoiceAsync("Project_DraftRemains", "Project_Continue") == ContentDialogResult.Primary;
}
