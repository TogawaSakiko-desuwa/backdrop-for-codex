using System.IO;
using System.Security.Cryptography;
using BackdropForCodex.App.Services.Preferences;
using BackdropForCodex.Core.Settings;

namespace BackdropForCodex.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    public bool CanUseProfileBackup => !_isDisposed && CanEditDraft && !IsBusy;

    internal async Task<bool> SaveProfileBackupAsync(string path, bool overwrite)
    {
        if (!CanUseProfileBackup)
        {
            return false;
        }

        var draft = _wallpaper.Workspace.Draft;
        try
        {
            await ProfileBackupFile.SaveAsync(path, draft, overwrite).ConfigureAwait(true);
        }
        catch (Exception exception) when (IsProfileFileError(exception))
        {
            ShowBackupStatus("ProfileBackup_WriteFailed", UiStatusTone.Error);
            return false;
        }

        ShowBackupStatus("ProfileBackup_Written", UiStatusTone.Success);
        return true;
    }

    internal Task<bool> RestoreProfileBackupAsync(string path, Func<int, Task<bool>> confirm) =>
        LoadProfilesAsync(draft => ProfileBackupFile.ReadAsync(path, draft), confirm, "ProfileBackup_ReadFailed");

    internal Task<bool> ImportStableProfilesAsync(string path, Func<int, Task<bool>> confirm) =>
        LoadProfilesAsync(draft => Task.Run(() => ProfileBackup.ImportStableSettings(draft, path)),
            confirm, "ProfileBackup_ImportFailed");

    private async Task<bool> LoadProfilesAsync(
        Func<SettingsV3, Task<SettingsV3>> read,
        Func<int, Task<bool>> confirm,
        string failure)
    {
        if (!CanUseProfileBackup)
        {
            return false;
        }

        var draft = _wallpaper.Workspace.Draft;
        SettingsV3 target;
        try
        {
            target = await read(draft).ConfigureAwait(true);
        }
        catch (Exception exception) when (IsProfileFileError(exception))
        {
            ShowBackupStatus(failure, UiStatusTone.Error);
            return false;
        }

        // A native picker and the confirmation both yield to the dispatcher. Never
        // restore over newer edits, recent history, or local consent changes.
        if (!IsCurrent() || !await confirm(target.Profiles.Count).ConfigureAwait(true) || !IsCurrent())
        {
            return false;
        }

        if (SettingsV3Comparer.UiDirtyEquals(draft, target))
        {
            ShowBackupStatus("ProfileBackup_NoChange", UiStatusTone.Success);
            return true;
        }

        RestoreDraft(target);
        return true;

        bool IsCurrent() => CanUseProfileBackup &&
            SettingsV3Comparer.DurableEquals(draft, _wallpaper.Workspace.Draft);
    }

    private static bool IsProfileFileError(Exception exception) =>
        exception is IOException or InvalidDataException or CryptographicException or
            UnauthorizedAccessException or ArgumentException or NotSupportedException or
            System.Security.SecurityException or SettingsValidationException;

    private void ShowBackupStatus(string key, UiStatusTone tone)
    {
        if (!_isDisposed && !IsBusy)
        {
            ShowStatus(_text.GetString(key), string.Empty, tone);
        }
    }
}
