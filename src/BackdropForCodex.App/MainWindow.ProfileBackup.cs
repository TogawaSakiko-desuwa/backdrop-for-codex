using System.Globalization;
using System.IO;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Settings;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace BackdropForCodex.App;

public partial class MainWindow
{
    internal string? StableImportPath { get; init; }

    private async Task SaveProfileBackupAsync()
    {
        var picker = new SaveFileDialog
        {
            DefaultExt = ProfileBackup.Extension,
            AddExtension = true,
            FileName = string.Create(CultureInfo.InvariantCulture, $"Backdrop-{DateTime.Now:yyyyMMdd-HHmm}.backdrop"),
            Filter = _text.GetString("ProfileBackup_Filter"),
            Title = _text.GetString("ProfileBackup_SaveTitle"),
            CheckPathExists = true,
            OverwritePrompt = true,
        };
        if (picker.ShowDialog(this) == true)
        {
            var path = picker.FileName;
            await _viewModel.SaveProfileBackupAsync(path, LocalMediaCatalog.IsLocalPath(path) && File.Exists(path));
        }
    }

    private async Task RestoreProfileBackupAsync()
    {
        var picker = new OpenFileDialog
        {
            DefaultExt = ProfileBackup.Extension,
            Filter = _text.GetString("ProfileBackup_Filter"),
            Title = _text.GetString("ProfileBackup_RestoreTitle"),
            CheckFileExists = true,
            Multiselect = false,
        };
        if (picker.ShowDialog(this) == true)
        {
            await _viewModel.RestoreProfileBackupAsync(picker.FileName, count =>
                ConfirmProfileRestoreAsync(count, "ProfileBackup_Confirm"));
        }
    }

    private async Task ImportStableProfilesAsync()
    {
        if (StableImportPath is { } path)
        {
            await _viewModel.ImportStableProfilesAsync(path, count =>
                ConfirmProfileRestoreAsync(count, "ProfileBackup_ImportConfirm"));
        }
    }

    private async Task<bool> ConfirmProfileRestoreAsync(int count, string key)
    {
        var dialog = new ContentDialog(DialogHost)
        {
            Title = count == 1
                ? _text.GetString(key + "One")
                : string.Format(CultureInfo.CurrentCulture, _text.GetString(key), count),
            PrimaryButtonText = _text.GetString("ProfileBackup_Load"),
            CloseButtonText = _text.GetStringOrFallback("Action_Cancel", "Cancel"),
            PrimaryButtonAppearance = ControlAppearance.Primary,
            DialogMaxWidth = 560,
        };
        return await dialog.ShowAsync(CancellationToken.None) == ContentDialogResult.Primary;
    }
}
