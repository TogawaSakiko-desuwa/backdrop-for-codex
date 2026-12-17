using System.IO;
using System.Windows;
using System.Windows.Threading;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Media;
using Microsoft.Win32;

namespace BackdropForCodex.App;

public partial class MainWindow
{
    private WallpaperStudioViewModel? _studio;
    private ArtworkRecipe _lastArtwork = ArtworkRecipe.For(ArtworkPattern.Ridges);
    private ArtworkSize _lastSize = ArtworkSize.Sizes[1];
    private ArtworkDocument? _lastDocument;

    private async void Library_StudioRequested(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (!CanOpenLocalMedia)
        {
            return;
        }

        try
        {
            var request = ++_localRequest;
            var media = _viewModel.Editor.SelectedMediaReference;
            var document = await ArtworkDocument.TryOpenAsync(media);
            if (request != _localRequest || !CanOpenLocalMedia || media != _viewModel.Editor.SelectedMediaReference)
            {
                return;
            }

            // Reopening the same artwork within this window resumes unsaved
            // adjustments. Another exported PNG brings its own starting values.
            if (document is { } saved && saved != _lastDocument)
            {
                _lastArtwork = saved.Recipe;
                _lastSize = saved.Size;
            }

            _lastDocument = document;
            OpenStudio(null);
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
    }

    private void OpenStudio(ArtworkPattern? pattern)
    {
        if (!CanOpenLocalMedia)
        {
            return;
        }

        if (pattern is not null)
        {
            _lastDocument = null;
        }

        var recipe = pattern is { } requested ? ArtworkRecipe.For(requested) : _lastArtwork;
        var studio = new WallpaperStudioViewModel(_text, recipe, _lastSize);
        _studio = studio;
        var view = new WallpaperStudioView(studio);
        view.BackRequested += Studio_BackRequested;
        view.ExportRequested += Studio_ExportRequested;
        HideWorkbench();
        StudioHost.Content = view;
        StudioHost.Visibility = Visibility.Visible;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, view.FocusEditor);
    }

    private void Studio_BackRequested(object? sender, EventArgs e) => CloseStudio(restoreFocus: true);

    private bool CloseStudio(bool restoreFocus)
    {
        if (_studio is not { } studio)
        {
            return false;
        }

        _lastArtwork = studio.Recipe;
        _lastSize = studio.Size;
        _studio = null;
        if (StudioHost.Content is WallpaperStudioView view)
        {
            view.BackRequested -= Studio_BackRequested;
            view.ExportRequested -= Studio_ExportRequested;
        }

        StudioHost.Content = null;
        StudioHost.Visibility = Visibility.Collapsed;
        studio.Dispose();
        RestoreWorkbench(restoreFocus);

        return true;
    }

    private async void Studio_ExportRequested(object? sender, EventArgs e)
    {
        if (_studio is not { CanEdit: true } studio || !_viewModel.CanEdit)
        {
            return;
        }

        try
        {
            var save = new SaveFileDialog
            {
                Title = _text.GetString("Studio_Render"),
                DefaultExt = ".png",
                FileName = $"Backdrop - {studio.Pattern.Name} - {studio.Palette.Name}.png",
                Filter = _text.GetString("Studio_Png"),
                OverwritePrompt = true,
                AddExtension = true,
                CheckPathExists = true,
            };
            if (save.ShowDialog(this) != true || _studio != studio)
            {
                return;
            }

            var path = save.FileName;
            var overwrite = LocalMediaCatalog.IsLocalPath(path) && File.Exists(path);
            if (await studio.ExportAsync(path, overwrite) && _studio == studio)
            {
                _lastDocument = new ArtworkDocument(studio.Recipe, studio.Size);
                CloseStudio(restoreFocus: false);
                SetMobilePane(MobileWorkbenchPane.Preview);
                _viewModel.SelectMedia(path);
                ApplyActionButton.Focus();
            }
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
    }
}
