using System.Windows;
using System.Windows.Threading;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Preferences;
using BackdropForCodex.App.Services.Studio;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using Wpf.Ui.Controls;

namespace BackdropForCodex.App;

public partial class MainWindow
{
    internal ReleaseHighlights? Highlights { get; init; }
    internal bool SkipStartupHighlights { get; init; }

    private bool CanIntroduceRelease => IsVisible && WindowState != WindowState.Minimized &&
        CanOpenLocalMedia && !_viewModel.HasProtectedPreferences && !_viewModel.IsBusy &&
        !_viewModel.IsDraftDirty && !_closeTipInProgress && !_isLibraryDrawerOpen &&
        PreviewTools.EnlargeButton.IsChecked != true &&
        !(_viewModel.IsStatusOpen && _viewModel.StatusTone is UiStatusTone.Error or UiStatusTone.Warning);

    private async Task ShowStartupHighlightsAsync()
    {
        if (!SkipStartupHighlights && Highlights is { IsUpgrade: true, HasSeen: false } && CanIntroduceRelease)
        {
            await ShowHighlightsAsync(automatic: true);
        }
    }

    internal async Task ShowHighlightsAsync(bool automatic = false)
    {
        if (_allowClose || DialogHost.Content is not null || !IsVisible)
        {
            return;
        }

        var content = new ReleaseHighlightsView();
        await content.PrepareArtworkAsync();
        if (_allowClose || DialogHost.Content is not null || !IsVisible ||
            (automatic && (!CanIntroduceRelease || Highlights?.TryMarkSeen() != true)))
        {
            return;
        }

        if (!automatic)
        {
            Highlights?.TryMarkSeen();
        }

        var dialog = new ContentDialog(DialogHost)
        {
            Title = _text.GetStringOrFallback("Highlights_Title", "What’s new in 1.7"),
            Content = content,
            CloseButtonText = _text.GetStringOrFallback("Action_Close", "Close"),
            DialogWidth = 568,
            DialogMaxWidth = 580,
            DialogMaxHeight = Math.Max(420, ActualHeight - 48),
        };

        content.FitToWindow(ActualHeight);
        object? selection = null;
        void Select(object sender, RoutedEventArgs e)
        {
            selection = sender;
            dialog.Hide(ContentDialogResult.Secondary);
        }

        content.StudioButton.IsEnabled = content.ReadabilityButton.IsEnabled = CanOpenLocalMedia;
        content.SwitchingButton.IsEnabled = _switching is not null && _viewModel.CanOpenSettings;
        content.StudioButton.Click += Select;
        content.SwitchingButton.Click += Select;
        content.ReadabilityButton.Click += Select;
        if (await dialog.ShowAsync(CancellationToken.None) != ContentDialogResult.Secondary || _allowClose)
        {
            return;
        }

        if (selection == content.SwitchingButton)
        {
            await ShowSwitchingAsync();
        }
        else if (selection == content.StudioButton)
        {
            OpenStudio(ArtworkPattern.Lake);
        }
        else if (selection == content.ReadabilityButton && CanOpenLocalMedia)
        {
            CloseExpandedPreview();
            SetMobilePane(MobileWorkbenchPane.Adjust);
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            if (CanOpenLocalMedia)
            {
                InspectorPane.FocusReadability();
            }
        }
    }
}
