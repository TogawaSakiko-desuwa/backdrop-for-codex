using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Updates;

namespace BackdropForCodex.App.Views;

public partial class UpdateDialogContent : UserControl
{
    private readonly IUpdateController _updates;
    private readonly IAppTextProvider _text;

    internal UpdateDialogContent(IUpdateController updates, IAppTextProvider text)
    {
        _updates = updates;
        _text = text;
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _updates.Changed += Updates_Changed;
            Refresh();
        };
        Unloaded += (_, _) => _updates.Changed -= Updates_Changed;
        Refresh();
    }

    private void Updates_Changed(object? sender, EventArgs e)
    {
        var previous = UpdateStatusText.Text;
        Refresh();
        if (IsVisible && !string.Equals(previous, UpdateStatusText.Text, StringComparison.Ordinal))
        {
            var peer = UIElementAutomationPeer.FromElement(UpdateStatusText) ??
                UIElementAutomationPeer.CreatePeerForElement(UpdateStatusText);
            peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private void Refresh()
    {
        AutomaticMode.IsChecked = _updates.Mode == UpdateMode.Automatic;
        NotifyMode.IsChecked = _updates.Mode == UpdateMode.Notify;
        ManualMode.IsChecked = _updates.Mode == UpdateMode.Manual;

        VersionSummary.Text = _updates.LatestVersion is { } latest
            ? string.Format(CultureInfo.CurrentCulture,
                _text.GetStringOrFallback("Updates_Versions", "Installed v{0} · Latest v{1}"),
                _updates.CurrentVersion, latest)
            : string.Format(CultureInfo.CurrentCulture,
                _text.GetStringOrFallback("Updates_Installed", "Installed v{0}"), _updates.CurrentVersion);
        var status = _updates.Status;
        LastCheckText.Text = _updates.LastChecked is { } last
            ? string.Format(CultureInfo.CurrentCulture,
                _text.GetStringOrFallback("Updates_LastCheck", "Last checked {0:g}"), last.ToLocalTime())
            : _text.GetStringOrFallback("Updates_Idle", "No checks yet");
        LastCheckText.Visibility = status != UpdateStatus.Idle && _updates.LastChecked.HasValue
            ? Visibility.Visible : Visibility.Collapsed;

        RefreshOfferButton.Visibility = status == UpdateStatus.Available ? Visibility.Visible : Visibility.Collapsed;
        UpdateActionButton.IsEnabled = status is not (UpdateStatus.Checking or UpdateStatus.InstallFailed);
        UpdateActionButton.Content = status switch
        {
            _ when _updates.IsReady => _text.GetStringOrFallback("Updates_Cancel", "Cancel this update"),
            UpdateStatus.Downloading => _text.GetStringOrFallback("Updates_CancelDownload", "Cancel download"),
            UpdateStatus.Available => _text.GetStringOrFallback("Updates_Download", "Download update"),
            _ => _text.GetStringOrFallback("Updates_Check", "Check for updates"),
        };
        UpdateStatusText.Text = status switch
        {
            UpdateStatus.Checking => _text.GetStringOrFallback("Updates_Checking", "Checking GitHub…"),
            UpdateStatus.Current => _text.GetStringOrFallback("Updates_Current", "You’re up to date."),
            UpdateStatus.Available when _updates.LatestVersion is { } offer && offer.Major > _updates.CurrentVersion.Major =>
                _text.GetStringOrFallback("Updates_Approval", "Major upgrades require your approval before downloading."),
            UpdateStatus.Available => _text.GetStringOrFallback("Updates_Available", "Update available"),
            UpdateStatus.Downloading => _text.GetStringOrFallback("Updates_Downloading", "Downloading and verifying…"),
            UpdateStatus.Ready => _text.GetStringOrFallback("Updates_ReadyHint",
                "Update verified. Exit Backdrop from the tray. The update will install on next launch."),
            UpdateStatus.Failed => _text.GetStringOrFallback("Updates_Failed",
                "Update failed. Try again later or visit GitHub Releases."),
            UpdateStatus.InstallFailed => _text.GetStringOrFallback("Updates_InstallFailedHint",
                "The new version is running but could not replace the app file. The previous version will start next time. Download the update manually from GitHub Releases."),
            UpdateStatus.ReadOnly when _updates.IsReady => _text.GetStringOrFallback("Updates_ModeNotSaved",
                "Couldn’t save the update mode. Your downloaded update is still ready to install."),
            UpdateStatus.ReadOnly => _text.GetStringOrFallback("Updates_ReadOnly",
                "Cannot write update files. Use a writable folder or download the release manually."),
            UpdateStatus.RolledBack => _text.GetStringOrFallback("Updates_RollbackHint",
                "The new version failed to start. The previous version has been restored."),
            _ => LastCheckText.Text,
        };
    }

    private void UpdateMode_Click(object sender, RoutedEventArgs e) =>
        _updates.SetMode(sender == AutomaticMode ? UpdateMode.Automatic
            : sender == NotifyMode ? UpdateMode.Notify : UpdateMode.Manual);

    private async void RefreshOffer_Click(object sender, RoutedEventArgs e) => await _updates.CheckAsync();

    private async void UpdateAction_Click(object sender, RoutedEventArgs e)
    {
        if (_updates.IsReady || _updates.Status == UpdateStatus.Downloading)
        {
            _updates.CancelPending();
        }
        else if (_updates.Status == UpdateStatus.Available)
        {
            await _updates.DownloadAsync();
        }
        else
        {
            await _updates.CheckAsync();
        }
    }

    private void ReleaseNotes_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var browser = Process.Start(new ProcessStartInfo
            {
                FileName = "https://github.com/TogawaSakiko-desuwa/backdrop-for-codex/releases",
                UseShellExecute = true,
            });
            BrowserError.Visibility = Visibility.Collapsed;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            BrowserError.Visibility = Visibility.Visible;
        }
    }
}
