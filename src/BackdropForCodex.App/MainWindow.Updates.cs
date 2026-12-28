using System.Windows;
using System.Windows.Automation.Peers;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Updates;
using BackdropForCodex.App.Views;
using Wpf.Ui.Controls;

namespace BackdropForCodex.App;

public partial class MainWindow
{
    private IUpdateController? _updates;
    private Task? _updateDialogClosed;

    internal bool SupportsUpdates => _updates is not null;

    internal void AttachUpdates(IUpdateController updates)
    {
        ArgumentNullException.ThrowIfNull(updates);
        DetachUpdates();
        _updates = updates;
        updates.Changed += Updates_Changed;
        RefreshUpdateNotice(updates);
    }

    private void DetachUpdates()
    {
        if (_updates is not null)
        {
            _updates.Changed -= Updates_Changed;
            _updates = null;
        }
    }

    private void Updates_Changed(object? sender, EventArgs e)
    {
        if (_updates is not null)
        {
            RefreshUpdateNotice(_updates);
        }
    }

    private void RefreshUpdateNotice(IUpdateController updates)
    {
        // Keep first-run setup and release notices out of the enhanced launch flow.
        var notice = updates.Status switch
        {
            UpdateStatus.Available => _text.GetStringOrFallback("Updates_Available", "Update available"),
            UpdateStatus.Downloading => _text.GetStringOrFallback("Updates_Downloading", "Downloading and verifying…"),
            _ when updates.IsReady => _text.GetStringOrFallback("Updates_Ready", "Update ready"),
            UpdateStatus.InstallFailed => _text.GetStringOrFallback("Updates_InstallFailed", "Installation failed"),
            UpdateStatus.RolledBack => _text.GetStringOrFallback("Updates_Reverted", "Update rolled back"),
            _ when !updates.HasChosenMode => _text.GetStringOrFallback("Updates_Setup", "Choose update mode"),
            _ => null,
        };
        var changed = !Equals(UpdateNoticeButton.Content, notice);
        UpdateNoticeButton.Content = notice;
        UpdateNoticeButton.Visibility = notice is null ? Visibility.Collapsed : Visibility.Visible;
        if (changed && UpdateNoticeButton.IsVisible && DialogHost.Content is null)
        {
            var peer = UIElementAutomationPeer.FromElement(UpdateNoticeButton) ??
                UIElementAutomationPeer.CreatePeerForElement(UpdateNoticeButton);
            peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private async void UpdateNotice_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ShowUpdatesAsync();
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
    }

    internal async Task ShowUpdatesAsync()
    {
        if (_updates is null || _allowClose || !_viewModel.CanOpenSettings || DialogHost.Content is not null)
        {
            return;
        }

        var dialog = new ContentDialog(DialogHost)
        {
            Title = _text.GetStringOrFallback("Updates_Title", "Software updates"),
            Content = new UpdateDialogContent(_updates, _text),
            CloseButtonText = _text.GetStringOrFallback("Action_Close", "Close"),
            DialogWidth = 576,
            DialogMaxWidth = 600,
            DialogMaxHeight = Math.Max(420, ActualHeight - 48),
        };
        _updateDialogClosed = dialog.ShowAsync(CancellationToken.None);
        try
        {
            await _updateDialogClosed;
        }
        finally
        {
            _updateDialogClosed = null;
        }
    }
}
