using System.Globalization;
using System.IO;
using System.Windows;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Media;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace BackdropForCodex.App;

public partial class MainWindow
{
    private void Library_ProfileLibraryRequested(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (!CanOpenLocalMedia || _viewModel.ProfileCards.Count == 0)
        {
            return;
        }

        try
        {
            var model = new ProfileLibraryViewModel(_viewModel, _text);
            var view = new ProfileLibraryView(model, PreviewView.IsLightPreview, ReportUnexpectedError);
            view.BackRequested += Gallery_BackRequested;
            view.ProfileOpened += Library_ProfileOpened;
            view.LocateRequested += Library_LocateRequested;
            HideWorkbench();
            GalleryHost.Content = view;
            GalleryHost.Visibility = Visibility.Visible;
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
    }

    private void Library_ProfileOpened(object? sender, EventArgs e)
    {
        CloseGallery(restoreFocus: false);
        SetMobilePane(MobileWorkbenchPane.Preview);
        ApplyActionButton.Focus();
    }

    private async void Library_LocateRequested(object? sender, EventArgs e)
    {
        if (sender is ProfileLibraryView { DataContext: ProfileLibraryViewModel model })
        {
            await RelinkSelectionAsync(model, ChooseReplacement);
        }
    }

    internal Task RelinkSelectionAsync(
        ProfileLibraryViewModel model, Func<bool, MediaKind, string, string?> choose)
    {
        if (GalleryHost.Content is not ProfileLibraryView view || view.DataContext != model ||
            !model.CanRelink || model.Busy || !_viewModel.CanEditDraft)
        {
            return Task.CompletedTask;
        }

        var folder = model.MatchFolder;
        var selection = model.Selection;
        return RunPickerOperationAsync(model, async token =>
        {
            var location = choose(folder, model.RelinkKind, model.LocateLabel);
            if (location is null)
            {
                return;
            }

            var count = await _viewModel.RelinkProfilesAsync(selection, location, folder,
                (matched, total) => ConfirmMatchesAsync(location, matched, total, token), token);
            if (count == 0)
            {
                model.Error = _text.GetString("ProfileLibrary_NoMatch");
            }
            else if (count > 0)
            {
                model.OnRelinked();
            }
        });
    }

    private string? ChooseReplacement(bool folder, MediaKind kind, string title)
    {
        if (folder)
        {
            var picker = new OpenFolderDialog { Title = title, Multiselect = false };
            return picker.ShowDialog(this) == true ? picker.FolderName : null;
        }

        var file = new OpenFileDialog
        {
            Title = title,
            Filter = kind == MediaKind.Video
                ? _text.GetString("Gallery_Videos") + "|*.mp4;*.webm"
                : _text.GetString("Gallery_Images") + "|*.png;*.jpg;*.jpeg;*.webp",
            CheckFileExists = true,
            Multiselect = false,
        };
        return file.ShowDialog(this) == true ? file.FileName : null;
    }

    private async Task<bool> ConfirmMatchesAsync(
        string folder, int matched, int total, CancellationToken token)
    {
        var label = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        var dialog = new ContentDialog(DialogHost)
        {
            Title = string.Format(CultureInfo.CurrentCulture,
                _text.GetString("ProfileLibrary_RelinkReview"), matched, total),
            Content = string.IsNullOrEmpty(label) ? folder : label,
            PrimaryButtonText = _text.GetString("ProfileLibrary_Relink"),
            CloseButtonText = _text.GetString("Action_Cancel"),
        };
        return await dialog.ShowAsync(token) == ContentDialogResult.Primary;
    }
}
