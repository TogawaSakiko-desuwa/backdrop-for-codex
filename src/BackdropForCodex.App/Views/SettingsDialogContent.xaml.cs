using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Preferences;
using BackdropForCodex.App.ViewModels;

namespace BackdropForCodex.App.Views;

public partial class SettingsDialogContent : UserControl
{
    private readonly MainWindowViewModel _viewModel;
    private readonly IAppTextProvider _text;
    private bool _isViewModelSubscribed;

    public SettingsDialogContent(
        MainWindowViewModel viewModel,
        IAppTextProvider text,
        bool offerStableImport = false)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _text = text ?? throw new ArgumentNullException(nameof(text));
        InitializeComponent();
        if (viewModel.Transitions is { } preferences)
        {
            TransitionHost.Content = new TransitionPicker(preferences, text);
            TransitionHost.Visibility = Visibility.Visible;
        }

        ProfileBackupBar.DataContext = viewModel;
        ResetButton.DataContext = viewModel;
        ImportProfilesButton.Visibility = offerStableImport ? Visibility.Visible : Visibility.Collapsed;
        RefreshPreferencesProtectionState();
        VersionText.Text = $"v{AppStoragePaths.ProductVersion}";
        RefreshRiskState();
        RecoveryCard.Visibility = _viewModel.HasVersion1Backup
            ? Visibility.Visible
            : Visibility.Collapsed;
        RestoreBackupButton.IsEnabled = _viewModel.CanRestoreVersion1Backup;
        Loaded += SettingsDialogContent_Loaded;
        Unloaded += SettingsDialogContent_Unloaded;
    }

    public event EventHandler? RiskRevokeRequested;

    public event EventHandler? DiagnosticExportRequested;

    public event EventHandler? RestoreBackupRequested;

    internal event EventHandler? BackupProfilesRequested;

    internal event EventHandler? RestoreProfilesRequested;

    internal event EventHandler? ImportProfilesRequested;

    public event EventHandler? ResetRequested;

    private void SettingsDialogContent_Loaded(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (!_isViewModelSubscribed)
        {
            _viewModel.Settings.PropertyChanged += Settings_PropertyChanged;
            _isViewModelSubscribed = true;
        }

        RefreshPreferencesProtectionState();
    }

    private void SettingsDialogContent_Unloaded(object sender, RoutedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        if (_isViewModelSubscribed)
        {
            _viewModel.Settings.PropertyChanged -= Settings_PropertyChanged;
            _isViewModelSubscribed = false;
        }
    }

    private void Settings_PropertyChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        _ = sender;
        if (eventArgs.PropertyName is
            nameof(SettingsManagementViewModel.HasProtectedPreferences) or
            nameof(SettingsManagementViewModel.FuturePreferencesVersionDisplay))
        {
            RefreshPreferencesProtectionState();
        }
    }

    private void RefreshPreferencesProtectionState()
    {
        if (!_viewModel.HasProtectedPreferences)
        {
            ProtectedPreferencesNotice.Visibility = Visibility.Collapsed;
            return;
        }

        ProtectedPreferencesNotice.Text =
            _viewModel.Settings.FuturePreferencesVersionDisplay is { } version
            ? string.Format(
                CultureInfo.CurrentCulture,
                _text.GetStringOrFallback(
                    "Settings_ProtectedPreferencesFuture",
                    "App preferences use newer schema version {0} and are read-only. Use Reset app to replace them."),
                version)
            : _text.GetStringOrFallback(
                "Settings_ProtectedPreferencesUnreadable",
                "App preferences could not be safely read and are protected from replacement. Use Reset app to replace them.");
        ProtectedPreferencesNotice.Visibility = Visibility.Visible;
    }

    public void RefreshRiskState()
    {
        var accepted = _viewModel.Editor.AcceptedCdpRisk;
        RiskStateText.Text = accepted
            ? _text.GetStringOrFallback("Risk_AcknowledgementSaved", "Confirmed")
            : _text.GetStringOrFallback("Risk_NotAcknowledged", "Unconfirmed");
        RevokeRiskButton.Visibility = accepted ? Visibility.Visible : Visibility.Collapsed;
        RevokeRiskButton.IsEnabled = accepted && _viewModel.CanEdit;
    }

    private void RevokeRiskButton_Click(object sender, RoutedEventArgs e)
    {
        RevokeRiskButton.IsEnabled = false;
        RiskRevokeRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ResetButton_Click(object sender, RoutedEventArgs e) =>
        ResetRequested?.Invoke(this, EventArgs.Empty);

    private void RestoreBackupButton_Click(object sender, RoutedEventArgs e) =>
        RestoreBackupRequested?.Invoke(this, EventArgs.Empty);

    private void BackupProfilesButton_Click(object sender, RoutedEventArgs e) =>
        BackupProfilesRequested?.Invoke(this, EventArgs.Empty);

    private void RestoreProfilesButton_Click(object sender, RoutedEventArgs e) =>
        RestoreProfilesRequested?.Invoke(this, EventArgs.Empty);

    private void ImportProfilesButton_Click(object sender, RoutedEventArgs e) =>
        ImportProfilesRequested?.Invoke(this, EventArgs.Empty);

    private void DiagnosticExportButton_Click(object sender, RoutedEventArgs e) =>
        DiagnosticExportRequested?.Invoke(this, EventArgs.Empty);
}
