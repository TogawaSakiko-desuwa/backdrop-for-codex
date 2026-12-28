using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BackdropForCodex.App.Services.Appearance;
using BackdropForCodex.App.Services.Diagnostics;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Media;
using BackdropForCodex.App.ViewModels;
using BackdropForCodex.App.Views;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Runtime;
using BackdropForCodex.Core.Settings;
using BackdropForCodex.App.Services.Studio;
using Microsoft.Win32;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;

namespace BackdropForCodex.App;

internal sealed class StatusAnnouncementGate
{
    private bool _lastIsStatusOpen;
    private long _lastStatusEventVersion;
    private string? _lastName;
    private string? _lastHelpText;
    private bool _hasAcceptedValue;

    internal bool TryAccept(
        bool isStatusOpen,
        long statusEventVersion,
        string name,
        string helpText)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(helpText);
        if (_hasAcceptedValue &&
            (isStatusOpen
                ? _lastIsStatusOpen && _lastStatusEventVersion == statusEventVersion
                : !_lastIsStatusOpen &&
                  string.Equals(_lastName, name, StringComparison.Ordinal) &&
                  string.Equals(_lastHelpText, helpText, StringComparison.Ordinal)))
        {
            return false;
        }

        _lastIsStatusOpen = isStatusOpen;
        _lastStatusEventVersion = statusEventVersion;
        _lastName = name;
        _lastHelpText = helpText;
        _hasAcceptedValue = true;
        return true;
    }
}

[SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "The WPF Closed lifecycle releases the theme watcher deterministically.")]
public partial class MainWindow : FluentWindow
{
    public static readonly DependencyProperty IsWorkbenchHighContrastProperty =
        DependencyProperty.Register(
            nameof(IsWorkbenchHighContrast),
            typeof(bool),
            typeof(MainWindow),
            new FrameworkPropertyMetadata(false));

    internal const double PaneGutter = 12;
    private const double InspectorWidth = 360;
    private const double MobileBreakpoint = 960;
    private const double ExpandedRailBreakpoint = 1280;
    private const double DesignedMinimumWidth = 640;
    private const double DesignedMinimumHeight = 520;
    private const double DesignedInitialWidth = 1440;
    private const double DesignedInitialHeight = 860;

    private readonly MainWindowViewModel _viewModel;
    private readonly IAppTextProvider _text;
    private readonly IDiagnosticReportService _diagnosticReports;
    private readonly ThemeController _themeController;
    private readonly StatusAnnouncementGate _statusAnnouncementGate = new();
    private bool _allowClose;
    private bool _closeTipInProgress;
    private bool _isLibraryDrawerOpen;
    private bool _isWallpaperEngineLibraryOpen;
    private bool _statusAnnouncementPending;
    private long _workbenchOpenRequests;
    private MobileWorkbenchPane _mobilePane = MobileWorkbenchPane.Preview;
    private Task? _initializationTask;

    public bool IsWorkbenchHighContrast
    {
        get => (bool)GetValue(IsWorkbenchHighContrastProperty);
        set => SetValue(IsWorkbenchHighContrastProperty, value);
    }

    public MainWindow(
        MainWindowViewModel viewModel,
        IAppTextProvider text,
        IDiagnosticReportService diagnosticReports)
    {
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _text = text ?? throw new ArgumentNullException(nameof(text));
        _diagnosticReports =
            diagnosticReports ?? throw new ArgumentNullException(nameof(diagnosticReports));
        InitializeComponent();
        DataContext = _viewModel;
        _viewModel.ResetWorkbenchAsync = ResetWorkbenchAsync;
        ConnectPreviewTools();
        InspectorPane.Preview = PreviewView;
        InspectorPane.AddHandler(
            Thumb.DragStartedEvent,
            new DragStartedEventHandler((_, _) => _viewModel.BeginEditGesture()),
            handledEventsToo: true);
        InspectorPane.AddHandler(
            Thumb.DragCompletedEvent,
            new DragCompletedEventHandler((_, _) => _viewModel.EndEditGesture()),
            handledEventsToo: true);
        PreviewView.FocusInteractionSurface.GotMouseCapture += (_, _) => _viewModel.BeginEditGesture();
        PreviewView.FocusInteractionSurface.LostMouseCapture += (_, _) => _viewModel.EndEditGesture();
        PreviewView.StudioRequested += OpenStudio;
        _viewModel.RenameProfilePromptAsync = ShowRenameProfileDialogAsync;
        _viewModel.DeleteProfilePromptAsync = ShowDeleteProfileDialogAsync;
        _viewModel.WebWallpaperPrivacyPromptAsync = ShowWebWallpaperPrivacyDialogAsync;
        _viewModel.RestoreProfileFocus = () =>
        {
            if (GalleryHost.Content is null)
            {
                LibraryPane.FocusSelectedProfile();
            }
        };
        _themeController = new ThemeController(this);
        IsWorkbenchHighContrast = SystemParameters.HighContrast;
        SystemParameters.StaticPropertyChanged += SystemParameters_StaticPropertyChanged;
        Loaded += MainWindow_Loaded;
        Closed += MainWindow_Closed;
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
    }

    public Task InitializeAsync() =>
        _initializationTask ??= InitializeCoreAsync();

    internal void OpenWorkbench()
    {
        _workbenchOpenRequests++;
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
    }

    public async Task BeginAutoLaunchAsync()
    {
        var openRequests = _workbenchOpenRequests;
        try
        {
            await InitializeAsync();
            if (_viewModel.HasProtectedSettings)
            {
                ShowLaunchProblem();
                return;
            }

            if (!await _viewModel.EnsureWebWallpaperPrivacyAcknowledgedAsync(
                    launchMode: RuntimeLaunchMode.EnhancedShortcut))
            {
                ShowLaunchProblem();
                return;
            }

            if (_viewModel.RequiresShortcutCdpRisk &&
                !await ShowRiskDialogAsync(allowRevoke: false))
            {
                return;
            }

            var outcome = await _viewModel.AutoLaunchAsync();
            if (outcome != AutoLaunchOutcome.Applied)
            {
                ShowLaunchProblem();
            }
            else if (openRequests == _workbenchOpenRequests && !_viewModel.IsDraftDirty)
            {
                Hide();
            }
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
            ShowLaunchProblem();
        }
    }

    private void ShowLaunchProblem()
    {
        if (!_allowClose && !IsVisible)
        {
            Show();
        }
    }

    private async Task EnsurePromptHostAsync()
    {
        if (!IsVisible)
        {
            Show();
            await Dispatcher.Yield(DispatcherPriority.Loaded);
        }
    }

    public Task DisableWallpaperAsync() => _viewModel.DisableAsync();

    internal void ReportUnexpectedError(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        _viewModel.ShowUnexpectedError(exception);
    }

    internal void CloseForShutdown()
    {
        _allowClose = true;
        Close();
    }

    internal async Task RequestShutdownAsync(Func<Task> shutdown)
    {
        ArgumentNullException.ThrowIfNull(shutdown);
        if (_updateDialogClosed is { } closed &&
            DialogHost.Content is ContentDialog { Content: UpdateDialogContent } updates)
        {
            updates.Hide(ContentDialogResult.None);
            await closed;
        }

        if (DialogHost.Content is not null || _leavingStudio || _allowClose)
        {
            return;
        }

        // A pending import must not turn a clean draft dirty during shutdown.
        _localRequest++;
        _galleryAction?.Cancel();
        if (_viewModel.IsDraftDirty)
        {
            Show();
            Activate();
            if (!await ConfirmDiscardDraftAsync(
                    _text.GetStringOrFallback("Exit_DirtyTitle", "Discard draft and exit?"),
                    _text.GetStringOrFallback(
                        "Exit_DirtyMessage",
                        "The current profile draft has unsaved changes. Exit will discard them without applying."),
                    _text.GetStringOrFallback("Exit_DiscardAction", "Discard and exit")))
            {
                return;
            }
        }

        if (await LeaveStudioAsync(shutdown: true))
        {
            await shutdown();
        }
    }

    private async Task InitializeCoreAsync()
    {
        // Size the shell before provider discovery begins. Wallpaper Engine discovery can outlive
        // the first layout pass, and a delayed clamp must never undo a user's responsive resize.
        ClampInitialSizeToWorkArea();
        UpdateResponsiveLayout(ActualWidth);
        await _viewModel.InitializeAsync();
        ApplyTheme();
        UpdateResponsiveLayout(ActualWidth);
        if (Highlights is { IsUpgrade: false } firstInstall)
        {
            firstInstall.TryMarkSeen();
        }
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await InitializeAsync();
            await ShowStartupHighlightsAsync();
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        DetachUpdates();
        _openingPhoto?.Cancel();
        _studioDraftTimer?.Stop();
        _studioDraftWriter?.Cancel();
        PreviewView.StudioRequested -= OpenStudio;
        CloseStudio(restoreFocus: false);
        CloseGallery(restoreFocus: false);
        _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        SystemParameters.StaticPropertyChanged -= SystemParameters_StaticPropertyChanged;
        _viewModel.RestoreProfileFocus = null;
        _viewModel.ResetWorkbenchAsync = null;
        _viewModel.WebWallpaperPrivacyPromptAsync = null;
        _viewModel.Dispose();
        _themeController.Dispose();
        PreviewView.ReleaseMedia();
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        _ = sender;
        if (e.PropertyName is
            nameof(MainWindowViewModel.FooterStatusText) or
            nameof(MainWindowViewModel.StatusTitle) or
            nameof(MainWindowViewModel.StatusMessage) or
            nameof(MainWindowViewModel.IsStatusOpen) or
            nameof(MainWindowViewModel.StatusAnnouncementVersion))
        {
            QueueStatusAnnouncement();
        }
    }

    private void QueueStatusAnnouncement()
    {
        if (_statusAnnouncementPending || Dispatcher.HasShutdownStarted)
        {
            return;
        }

        _statusAnnouncementPending = true;
        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.ContextIdle,
            new Action(
                () =>
                {
                    _statusAnnouncementPending = false;
                    if (!IsVisible)
                    {
                        return;
                    }

                    var name = AutomationProperties.GetName(StatusLiveRegion) ?? string.Empty;
                    var helpText =
                        AutomationProperties.GetHelpText(StatusLiveRegion) ?? string.Empty;
                    if (!_statusAnnouncementGate.TryAccept(
                            _viewModel.IsStatusOpen,
                            _viewModel.StatusAnnouncementVersion,
                            name,
                            helpText))
                    {
                        return;
                    }

                    var peer = UIElementAutomationPeer.FromElement(StatusLiveRegion) ??
                        UIElementAutomationPeer.CreatePeerForElement(StatusLiveRegion);
                    peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                }));
    }

    private void ApplyTheme()
    {
        _themeController.Apply();
        SetCurrentValue(
            IsWorkbenchHighContrastProperty,
            SystemParameters.HighContrast);
    }

    private void SystemParameters_StaticPropertyChanged(
        object? sender,
        PropertyChangedEventArgs eventArgs)
    {
        _ = sender;
        if (eventArgs.PropertyName != nameof(SystemParameters.HighContrast))
        {
            return;
        }

        if (Dispatcher.CheckAccess())
        {
            SetCurrentValue(
                IsWorkbenchHighContrastProperty,
                SystemParameters.HighContrast);
            return;
        }

        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Normal,
            new Action(
                () => SetCurrentValue(
                    IsWorkbenchHighContrastProperty,
                    SystemParameters.HighContrast)));
    }

    private IInputElement? _workbenchOpener;

    private bool CanOpenLocalMedia =>
        _viewModel.CanEdit && !_allowClose && _studio is null && GalleryHost.Content is null &&
        !_isWallpaperEngineLibraryOpen && DialogHost.Content is null;

    private void HideWorkbench()
    {
        _localRequest++;
        CloseExpandedPreview();
        _workbenchOpener = Keyboard.FocusedElement;
        CloseLibraryDrawer();
        WorkbenchSurface.Visibility = Visibility.Collapsed;
        FooterCommandBar.Visibility = Visibility.Collapsed;
        SettingsActions.Visibility = Visibility.Collapsed;
    }

    private void RestoreWorkbench(bool restoreFocus)
    {
        var opener = _workbenchOpener;
        _workbenchOpener = null;
        if (!_allowClose)
        {
            WorkbenchSurface.Visibility = Visibility.Visible;
            FooterCommandBar.Visibility = Visibility.Visible;
            SettingsActions.Visibility = Visibility.Visible;
            if (restoreFocus)
            {
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
                {
                    if (opener is UIElement { IsVisible: true, IsEnabled: true })
                    {
                        Keyboard.Focus(opener);
                    }
                    else if (UsesStackedLayout(ActualWidth))
                    {
                        LibraryDrawerButton.Focus();
                    }
                    else
                    {
                        ApplyActionButton.Focus();
                    }
                });
            }
        }
    }

    private async void ChooseMedia_Click(object sender, RoutedEventArgs e)
    {
        if (!CanOpenLocalMedia)
        {
            return;
        }

        try
        {
            var dialog = CreateWallpaperPicker();
            if (dialog.ShowDialog(this) == true)
            {
                if (dialog.FileNames.Length == 1)
                {
                    _localRequest++;
                    _viewModel.SelectMedia(dialog.FileName);
                }
                else
                {
                    await OpenLocalPathsAsync(dialog.FileNames);
                }
            }
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
    }

    private void ClearMedia_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        try
        {
            _viewModel.ClearSelectedMedia();
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
    }

    private async Task<string?> ShowRenameProfileDialogAsync(
        ProfileRenameRequestedEventArgs request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var showValidation = false;
        while (true)
        {
            var input = new System.Windows.Controls.TextBox
            {
                Text = request.CurrentName,
                MaxLength = WallpaperProfile.MaximumNameLength,
                MinWidth = 360,
                Margin = new Thickness(0, 8, 0, 0),
            };
            input.SelectAll();
            var content = new StackPanel();
            _ = content.Children.Add(
                new TextBlock
                {
                    Text = _text.GetStringOrFallback(
                        "Profile_RenamePrompt",
                        "Enter a profile name (1–128 characters)."),
                    TextWrapping = TextWrapping.Wrap,
                });
            _ = content.Children.Add(input);
            if (showValidation)
            {
                _ = content.Children.Add(
                    new TextBlock
                    {
                        Text = _text.GetStringOrFallback(
                            "Profile_NameRequired",
                            "The profile name cannot be empty."),
                        Margin = new Thickness(0, 8, 0, 0),
                        Foreground = System.Windows.Media.Brushes.IndianRed,
                        TextWrapping = TextWrapping.Wrap,
                    });
            }

            var dialog = new ContentDialog(DialogHost)
            {
                Title = _text.GetStringOrFallback(
                    "Dialog_RenameProfileTitle",
                    "Rename profile"),
                Content = content,
                PrimaryButtonText = _text.GetStringOrFallback("Action_Confirm", "Confirm"),
                CloseButtonText = _text.GetStringOrFallback("Action_Cancel", "Cancel"),
                PrimaryButtonAppearance = ControlAppearance.Primary,
                DialogMaxWidth = 520,
            };
            if (await dialog.ShowAsync(CancellationToken.None) !=
                ContentDialogResult.Primary)
            {
                return null;
            }

            var trimmed = input.Text.Trim();
            if (trimmed.Length > 0)
            {
                return trimmed;
            }

            showValidation = true;
        }
    }

    private async Task<bool> ShowDeleteProfileDialogAsync(
        ProfileDeleteRequestedEventArgs request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var title = request.Count == 1
            ? _text.GetStringOrFallback("Profile_DeleteTitle", "Delete profile?")
            : string.Format(culture, _text.GetString("ProfileLibrary_DeleteMany"), request.Count);
        var lines = new List<string>();
        if (request.Count == 1)
        {
            lines.Add(request.ProfileName);
        }

        if (request.ReassignsRegions)
        {
            lines.Add(string.Format(culture,
                _text.GetString("ProfileLibrary_Replaced"), request.ReplacementProfileName));
        }

        var dialog = new ContentDialog(DialogHost)
        {
            Title = title,
            Content = lines.Count == 0 ? null : new TextBlock
            {
                Text = string.Join(Environment.NewLine, lines),
                MaxWidth = 500,
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = _text.GetStringOrFallback("Action_DeleteProfile", "Delete"),
            CloseButtonText = _text.GetStringOrFallback("Action_Cancel", "Cancel"),
            PrimaryButtonAppearance = ControlAppearance.Danger,
            DialogMaxWidth = 580,
        };
        return await dialog.ShowAsync(CancellationToken.None) ==
            ContentDialogResult.Primary;
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!await _viewModel.EnsureWebWallpaperPrivacyAcknowledgedAsync())
            {
                return;
            }

            if (_viewModel.RequiresCdpRisk &&
                !await ShowRiskDialogAsync(allowRevoke: false))
            {
                return;
            }

            _ = await _viewModel.ApplyAsync();
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
    }

    private async Task<bool> ShowWebWallpaperPrivacyDialogAsync(
        CancellationToken cancellationToken)
    {
        await EnsurePromptHostAsync();
        var content = new StackPanel
        {
            MaxWidth = 540,
        };
        content.Children.Add(
            new TextBlock
            {
                Text = _text.GetStringOrFallback(
                    "WebPrivacy_Message",
                    "Third-party Web wallpapers run inside Wallpaper Engine, may access the network, and may play sound. Backdrop does not enumerate, mute, or change Wallpaper Engine audio sessions. It sends captured pixels, but no audio, into Codex and never exposes Codex content to the wallpaper."),
                TextWrapping = TextWrapping.Wrap,
            });
        content.Children.Add(
            new TextBlock
            {
                Margin = new Thickness(0, 12, 0, 0),
                Text = _text.GetStringOrFallback(
                    "WebPrivacy_TrustNote",
                    "Only continue with wallpapers whose publisher and contents you trust."),
                Foreground = SystemColors.GrayTextBrush,
                TextWrapping = TextWrapping.Wrap,
            });

        var dialog = new ContentDialog(DialogHost)
        {
            Title = _text.GetStringOrFallback(
                "WebPrivacy_Title",
                "Before using a Web wallpaper"),
            Content = content,
            PrimaryButtonText = _text.GetStringOrFallback(
                "WebPrivacy_Acknowledge",
                "I understand and want to continue"),
            CloseButtonText = _text.GetStringOrFallback("Action_Cancel", "Cancel"),
            PrimaryButtonAppearance = ControlAppearance.Primary,
            DialogMaxWidth = 620,
        };
        return await dialog.ShowAsync(cancellationToken) == ContentDialogResult.Primary;
    }

    private void RetryStatusApply_Click(object sender, RoutedEventArgs e) =>
        Apply_Click(sender, e);

    private void DismissStatus_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        _viewModel.IsStatusOpen = false;
    }

    private async void ViewStatusDetails_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        try
        {
            var content = new StackPanel
            {
                MaxWidth = 520,
            };
            content.Children.Add(
                new TextBlock
                {
                    Text = _viewModel.StatusMessage,
                    TextWrapping = TextWrapping.Wrap,
                });
            content.Children.Add(
                new TextBlock
                {
                    Margin = new Thickness(0, 12, 0, 0),
                    Text = _viewModel.FooterStatusText,
                    Foreground = SystemColors.GrayTextBrush,
                    TextWrapping = TextWrapping.Wrap,
                });
            var dialog = new ContentDialog(DialogHost)
            {
                Title = _viewModel.StatusTitle,
                Content = content,
                SecondaryButtonText = _text.GetStringOrFallback(
                    "Diagnostics_Export",
                    "Export diagnostic report"),
                CloseButtonText = _text.GetStringOrFallback("Action_Close", "Close"),
                DialogMaxWidth = 600,
            };
            if (await dialog.ShowAsync(CancellationToken.None) ==
                ContentDialogResult.Secondary)
            {
                await ExportDiagnosticReportAsync();
            }
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
    }

    private async Task<bool> ShowRiskDialogAsync(bool allowRevoke)
    {
        await EnsurePromptHostAsync();
        var content = new StackPanel
        {
            MaxWidth = 520,
        };
        _ = content.Children.Add(
            new TextBlock
            {
                Text = _text.GetStringOrFallback(
                    "Risk_Summary",
                    "Enhanced launch starts Codex with a local Chromium debugging endpoint."),
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
            });
        _ = content.Children.Add(
            new TextBlock
            {
                Text = _text.GetStringOrFallback(
                    "Risk_Detail",
                    "The endpoint is limited to this device and remains available until Codex exits. Backdrop verifies the official package, process, session, endpoint, and target before runtime capability probes decide which visual effects may run."),
                Margin = new Thickness(0, 10, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                Foreground =
                    TryFindResource("TextFillColorSecondaryBrush") as
                        System.Windows.Media.Brush ??
                    SystemColors.GrayTextBrush,
            });

        var dialog = new ContentDialog(DialogHost)
        {
            Title = _text.GetStringOrFallback("Risk_Title", "Allow local Codex debugging?"),
            Content = content,
            PrimaryButtonText = _viewModel.Editor.AcceptedCdpRisk
                ? _text.GetStringOrFallback("Action_Close", "Close")
                : _text.GetStringOrFallback("Risk_Acknowledgement", "I understand and want to continue"),
            CloseButtonText = _viewModel.Editor.AcceptedCdpRisk
                ? string.Empty
                : _text.GetStringOrFallback("Action_Cancel", "Cancel"),
            SecondaryButtonText = allowRevoke
                ? _text.GetStringOrFallback("Action_RevokeRisk", "Revoke acknowledgement")
                : string.Empty,
            PrimaryButtonAppearance = ControlAppearance.Primary,
            DialogMaxWidth = 600,
        };

        var result = await dialog.ShowAsync(CancellationToken.None);
        if (result == ContentDialogResult.Secondary && allowRevoke)
        {
            await _viewModel.RevokeRiskAsync();
            return false;
        }

        if (result != ContentDialogResult.Primary)
        {
            return false;
        }

        if (!_viewModel.Editor.AcceptedCdpRisk)
        {
            await _viewModel.AcceptRiskAsync();
        }

        return _viewModel.Editor.AcceptedCdpRisk;
    }

    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ShowSettingsDialogAsync();
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
    }

    private async Task ShowSettingsDialogAsync()
    {
        var content = new SettingsDialogContent(_viewModel, _text, System.IO.File.Exists(StableImportPath));
        var updatesRequested = false;
        var highlightsRequested = false;
        var resetRequested = false;
        var diagnosticExportRequested = false;
        var restoreBackupRequested = false;
        Func<Task>? profileAction = null;
        ContentDialog? dialog = null;
        content.WhatsNewButton.Click += (_, _) =>
        {
            highlightsRequested = true;
            dialog?.Hide(ContentDialogResult.Secondary);
        };
        if (_updates is not null)
        {
            content.UpdateSettingsButton.Visibility = Visibility.Visible;
            content.UpdateSettingsButton.Click += (_, _) =>
            {
                updatesRequested = true;
                dialog?.Hide(ContentDialogResult.Secondary);
            };
        }

        content.RiskRevokeRequested += async (_, _) =>
        {
            try
            {
                await _viewModel.RevokeRiskAsync();
                content.RefreshRiskState();
            }
            catch (Exception exception)
            {
                ReportUnexpectedError(exception);
            }
        };
        content.ResetRequested += (_, _) =>
        {
            if (!_viewModel.CanReset)
            {
                return;
            }

            resetRequested = true;
            dialog?.Hide(ContentDialogResult.Secondary);
        };
        content.DiagnosticExportRequested += (_, _) =>
        {
            diagnosticExportRequested = true;
            dialog?.Hide(ContentDialogResult.Secondary);
        };
        content.RestoreBackupRequested += (_, _) =>
        {
            restoreBackupRequested = true;
            dialog?.Hide(ContentDialogResult.Secondary);
        };
        content.BackupProfilesRequested += (_, _) =>
        {
            profileAction = SaveProfileBackupAsync;
            dialog?.Hide(ContentDialogResult.Secondary);
        };
        content.RestoreProfilesRequested += (_, _) =>
        {
            profileAction = RestoreProfileBackupAsync;
            dialog?.Hide(ContentDialogResult.Secondary);
        };
        content.ImportProfilesRequested += (_, _) =>
        {
            profileAction = ImportStableProfilesAsync;
            dialog?.Hide(ContentDialogResult.Secondary);
        };

        dialog = new ContentDialog(DialogHost)
        {
            Content = content,
            CloseButtonText = _text.GetStringOrFallback("Action_Close", "Close"),
            DialogWidth = 576,
            DialogMaxWidth = 600,
            DialogMaxHeight = Math.Max(420, ActualHeight - 48),
        };
        AutomationProperties.SetName(dialog, _text.GetStringOrFallback("Action_Settings", "Settings"));
        _ = await dialog.ShowAsync(CancellationToken.None);

        if (updatesRequested)
        {
            await ShowUpdatesAsync();
        }
        else if (highlightsRequested)
        {
            await ShowHighlightsAsync();
        }
        else if (restoreBackupRequested)
        {
            if (!_viewModel.IsDraftDirty ||
                await ConfirmDiscardDraftAsync(
                    _text.GetStringOrFallback("Restore_DirtyTitle", "Discard draft and restore backup?"),
                    _text.GetStringOrFallback(
                        "Restore_DirtyMessage",
                        "Restoring the preserved backup will discard the current unsaved draft without applying it."),
                    _text.GetStringOrFallback("Restore_DiscardAction", "Discard and restore")))
            {
                await _viewModel.RestoreVersion1BackupAsync();
            }
        }
        else if (resetRequested)
        {
            await ShowResetConfirmationAsync();
        }
        else if (diagnosticExportRequested)
        {
            await ExportDiagnosticReportAsync();
        }
        else if (profileAction is not null && _viewModel.CanUseProfileBackup)
        {
            await profileAction();
        }
    }

    private async Task ExportDiagnosticReportAsync()
    {
        var disclosure = new ContentDialog(DialogHost)
        {
            Title = _text.GetStringOrFallback(
                "Dialog_DiagnosticsExportTitle",
                "Export diagnostic report?"),
            Content = new TextBlock
            {
                Text = _text.GetStringOrFallback(
                    "Diagnostics_Disclosure",
                    "The report contains app, Windows, runtime stage, and capability summaries. It does not include media paths, file names, page titles, URLs, DOM or chat text, settings JSON, or stable identifiers."),
                MaxWidth = 520,
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = _text.GetStringOrFallback(
                "Action_ChooseSaveLocation",
                "Choose save location"),
            CloseButtonText = _text.GetStringOrFallback("Action_Cancel", "Cancel"),
            PrimaryButtonAppearance = ControlAppearance.Primary,
            DialogMaxWidth = 600,
        };
        if (await disclosure.ShowAsync(CancellationToken.None) != ContentDialogResult.Primary)
        {
            return;
        }

        var picker = new SaveFileDialog
        {
            AddExtension = true,
            CheckPathExists = true,
            DefaultExt = ".json",
            FileName = "BackdropForCodex-diagnostic.json",
            Filter = _text.GetStringOrFallback(
                "Diagnostics_FileFilter",
                "Diagnostic report (*.json)|*.json"),
            OverwritePrompt = true,
            Title = _text.GetStringOrFallback("Diagnostics_SaveTitle", "Save diagnostic report"),
        };
        if (picker.ShowDialog(this) != true)
        {
            return;
        }

        var runtime = _diagnosticReports.CreateRuntimeSnapshot(
            _viewModel.RuntimePhase,
            _viewModel.IsActive,
            _viewModel.IsPaused,
            _viewModel.RuntimeError);
        var compatibility = _diagnosticReports.CreateCompatibilitySnapshot(
            _viewModel.WallpaperCompatibility);
        var report = _diagnosticReports.CreateReport(runtime, compatibility);
        await _diagnosticReports.WriteAsync(
            picker.FileName,
            report,
            CancellationToken.None);

        var complete = new ContentDialog(DialogHost)
        {
            Title = _text.GetStringOrFallback("Diagnostics_CompleteTitle", "Diagnostic report saved"),
            Content = new TextBlock
            {
                Text = _text.GetStringOrFallback(
                    "Diagnostics_CompleteMessage",
                    "The local report was saved to the location you selected."),
                MaxWidth = 480,
                TextWrapping = TextWrapping.Wrap,
            },
            CloseButtonText = _text.GetStringOrFallback("Action_Close", "Close"),
            DialogMaxWidth = 560,
        };
        _ = await complete.ShowAsync(CancellationToken.None);
    }

    private async Task ShowResetConfirmationAsync()
    {
        var dialog = new ContentDialog(DialogHost)
        {
            Title = _text.GetStringOrFallback("Settings_ResetTitle", "Reset Backdrop for Codex?"),
            Content = new TextBlock
            {
                Text = _text.GetStringOrFallback(
                "Settings_ResetDescription",
                "Restore the official background and permanently delete settings, recent items, the studio draft, migration and rollback backups and the shortcut. Saved studio projects and wallpapers will be kept."),
                MaxWidth = 520,
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = _viewModel.IsDraftDirty
                ? _text.GetStringOrFallback("Reset_DiscardAction", "Discard and reset")
                : _text.GetStringOrFallback("Action_Reset", "Reset"),
            CloseButtonText = _text.GetStringOrFallback("Action_Cancel", "Cancel"),
            PrimaryButtonAppearance = ControlAppearance.Danger,
            DialogMaxWidth = 600,
        };
        if (await dialog.ShowAsync(CancellationToken.None) == ContentDialogResult.Primary)
        {
            await _viewModel.ResetEverythingAsync();
        }
    }

    private async Task ResetWorkbenchAsync()
    {
        _localRequest++;
        _lastGallerySources = [];
        _lastArtwork = DefaultStudioArtwork;
        _lastSize = ArtworkSize.Sizes[1];
        _lastMotion = ArtworkMotion.Still;
        CloseExpandedPreview();
        PreviewTools.Reset();
        AppWallpaperSources.ClearPreviews();
        ApplyTheme();
        await ClearStudioRecoveryAsync();
    }

    private async Task<bool> ConfirmDiscardDraftAsync(
        string title,
        string message,
        string continueAction)
    {
        var dialog = new ContentDialog(DialogHost)
        {
            Title = title,
            Content = new TextBlock
            {
                Text = message,
                MaxWidth = 500,
                TextWrapping = TextWrapping.Wrap,
            },
            PrimaryButtonText = continueAction,
            CloseButtonText = _text.GetStringOrFallback("Action_Cancel", "Cancel"),
            PrimaryButtonAppearance = ControlAppearance.Danger,
            DialogMaxWidth = 580,
        };
        return await dialog.ShowAsync(CancellationToken.None) ==
            ContentDialogResult.Primary;
    }

    private void Library_ChooseLocalMediaRequested(
        object sender,
        RoutedEventArgs e)
    {
        CloseLibraryDrawer();
        ChooseMedia_Click(sender, e);
    }

    private void LibraryPane_ContextMenuOpening(
        object sender,
        ContextMenuEventArgs e)
    {
        _ = sender;
        PrepareLibraryContextMenu(e.OriginalSource as DependencyObject);
    }

    internal void PrepareLibraryContextMenu(DependencyObject? originalSource)
    {
        var recent = FindAncestorDataContext<RecentMediaItem>(
            originalSource,
            LibraryPane);
        var removeItem = LibraryPane.ContextMenu?.Items
            .OfType<System.Windows.Controls.MenuItem>()
            .FirstOrDefault(
                item => AutomationProperties.GetAutomationId(item) ==
                    "RemoveSelectedRecentMenuItem");
        if (removeItem is not null)
        {
            removeItem.CommandParameter = recent;
        }
    }

    private static T? FindAncestorDataContext<T>(
        DependencyObject? source,
        DependencyObject boundary)
        where T : class
    {
        for (var current = source; current is not null;)
        {
            if (current is FrameworkElement { DataContext: T match })
            {
                return match;
            }

            if (ReferenceEquals(current, boundary))
            {
                return null;
            }

            current = current is Visual
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return null;
    }

    private void Library_SelectedProfileChanged(
        object sender,
        RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        CloseLibraryDrawer(restoreFocus: true);
    }

    private void Library_SelectedRecentMediaChanged(
        object sender,
        RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (LibraryPane.SelectedRecentMedia is not { } item)
        {
            return;
        }

        LibraryPane.SelectedRecentMedia = null;
        try
        {
            _viewModel.SelectSource(item.Reference);
            CloseLibraryDrawer(restoreFocus: true);
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
    }

    private void Library_SourceInvoked(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (LibraryPane.SelectedSource is not { } source)
        {
            return;
        }

        LibraryPane.SelectedSource = null;
        try
        {
            _viewModel.SelectSource(source);
            CloseLibraryDrawer(restoreFocus: true);
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
    }

    private async void Library_WallpaperEngineRequested(
        object sender,
        RoutedEventArgs e)
    {
        _ = sender;
        e.Handled = true;
        CloseLibraryDrawer();
        _isWallpaperEngineLibraryOpen = true;
        WallpaperEngineLibraryModalLayer.Visibility = Visibility.Visible;
        UpdateWallpaperEngineLibraryLayout(ActualWidth);
        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Input,
            new Action(WallpaperEngineLibrary.FocusSearch));
        try
        {
            await _viewModel
                .RefreshWallpaperEngineLibraryAsync()
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // A newer library-open request owns the latest discovery snapshot.
        }
        catch (ObjectDisposedException)
        {
            // Window shutdown can supersede an in-flight discovery.
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
    }

    private void WallpaperEngineLibrary_AssignRequested(
        object? sender,
        EventArgs e)
    {
        _ = sender;
        _ = e;
        if (WallpaperEngineLibrary.SelectedSource is not { } source)
        {
            return;
        }

        try
        {
            _viewModel.SelectSource(source);
            CloseWallpaperEngineLibrary(restoreFocus: true);
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
    }

    private void WallpaperEngineLibrary_CloseRequested(
        object? sender,
        EventArgs e)
    {
        _ = sender;
        _ = e;
        CloseWallpaperEngineLibrary(restoreFocus: true);
    }

    private void WallpaperEngineLibraryScrim_MouseLeftButtonDown(
        object sender,
        System.Windows.Input.MouseButtonEventArgs e)
    {
        _ = sender;
        e.Handled = true;
        CloseWallpaperEngineLibrary(restoreFocus: true);
    }

    private void Window_DragEnter(object sender, DragEventArgs e) =>
        UpdateDragState(e);

    private void Window_DragOver(object sender, DragEventArgs e) =>
        UpdateDragState(e);

    private void Window_DragLeave(object sender, DragEventArgs e)
    {
        (StudioHost.Content as WallpaperStudioView)?.ShowDrop(false);
        PreviewView.SetDropTargetVisible(false);
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        (StudioHost.Content as WallpaperStudioView)?.ShowDrop(false);
        PreviewView.SetDropTargetVisible(false);
        e.Handled = true;
        try
        {
            if (TryGetDroppedPaths(e.Data, out var paths) && _studio is { CanEdit: true } &&
                paths is [var photo] && LocalMediaCatalog.InferKind(photo) is MediaKind.Image or MediaKind.Video)
            {
                e.Effects = DragDropEffects.Copy;
                await ImportStudioPhotoAsync(photo);
                return;
            }

            if (!CanOpenLocalMedia || paths.Length == 0)
            {
                e.Effects = DragDropEffects.None;
                return;
            }

            e.Effects = DragDropEffects.Copy;
            await OpenLocalPathsAsync(paths);
        }
        catch (Exception exception)
        {
            e.Effects = DragDropEffects.None;
            ReportUnexpectedError(exception);
        }
    }

    private void UpdateDragState(DragEventArgs e)
    {
        var files = TryGetDroppedPaths(e.Data, out var paths);
        var valid = CanOpenLocalMedia && files;
        var edit = _studio is { CanEdit: true } && paths is [var photo] &&
            LocalMediaCatalog.InferKind(photo) is MediaKind.Image or MediaKind.Video;
        (StudioHost.Content as WallpaperStudioView)?.ShowDrop(edit);
        e.Effects = valid || edit ? DragDropEffects.Copy : DragDropEffects.None;
        PreviewView.SetDropTargetVisible(valid);
        e.Handled = true;
    }

    internal static bool TryGetDroppedPaths(IDataObject data, out string[] paths)
    {
        if (!data.GetDataPresent(DataFormats.FileDrop) ||
            data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files ||
            !Array.TrueForAll(files, LocalMediaCatalog.IsLocalPath))
        {
            paths = [];
            return false;
        }

        paths = files;
        return true;
    }

    private void PreviewView_FocusChangeRequested(
        object? sender,
        WallpaperFocusChangeRequestedEventArgs e)
    {
        _ = sender;
        _viewModel.SetFocus(e.FocusX, e.FocusY);
    }

    private void CenterFocus_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (!_viewModel.Editor.CanAdjustFocus)
        {
            return;
        }

        _viewModel.ResetFocus();
        PreviewView.ShowCurrentFocus();
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
        {
            // Release the native theme watcher while the HWND still exists.
            // Closed is too late for Wpf.Ui.SystemThemeWatcher.UnWatch.
            _themeController.Dispose();
            return;
        }

        e.Cancel = true;
        if (_closeTipInProgress || DialogHost.Content is not null || _leavingStudio)
        {
            return;
        }

        _closeTipInProgress = true;
        try
        {
            if (_viewModel.ShouldShowFirstCloseTip)
            {
                var dialog = new ContentDialog(DialogHost)
                {
                    Title = _text.GetStringOrFallback("Tray_FirstCloseTitle", "Still running"),
                    Content = new TextBlock
                    {
                        Text = _text.GetStringOrFallback(
                            "Tray_FirstCloseMessage",
                            "Backdrop for Codex moved to the notification area so the wallpaper can stay active."),
                        MaxWidth = 440,
                        TextWrapping = TextWrapping.Wrap,
                    },
                    PrimaryButtonText = _text.GetStringOrFallback("Action_GotIt", "Got it"),
                    PrimaryButtonAppearance = ControlAppearance.Primary,
                    DialogMaxWidth = 520,
                };
                _ = await dialog.ShowAsync(CancellationToken.None);
                try
                {
                    await _viewModel.MarkTrayTipShownAsync();
                }
                catch (Exception exception)
                {
                    ReportUnexpectedError(exception);
                }
            }

            Hide();
            if (_studio is not null)
            {
                _ = await FlushStudioDraftAsync();
            }
        }
        catch (Exception exception)
        {
            ReportUnexpectedError(exception);
        }
        finally
        {
            _closeTipInProgress = false;
        }
    }

    private void SettingsActions_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // TitleBar can retain the old slot if a notice appears in the same layout
        // pass as a resize. Keep the settings button clear of the caption buttons.
        if (e.WidthChanged && VisualTreeHelper.GetParent(SettingsActions) is ContentPresenter presenter &&
            Math.Abs(presenter.ActualWidth - e.NewSize.Width) > 1)
        {
            presenter.InvalidateMeasure();
        }
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsiveLayout(e.NewSize.Width);
        if (e.HeightChanged && DialogHost.Content is ContentDialog { Content: ReleaseHighlightsView page } dialog)
        {
            page.FitToWindow(e.NewSize.Height);
            dialog.DialogMaxHeight = Math.Max(420, e.NewSize.Height - 48);
        }
    }

    internal void UpdateResponsiveLayout(double width)
    {
        var isMobile = UsesStackedLayout(width);
        var useCompactRail = UsesCompactRail(width);
        SwitchingLabel.Visibility = isMobile ? Visibility.Collapsed : Visibility.Visible;
        UpdateWallpaperEngineLibraryLayout(width);
        if (PreviewTools.EnlargeButton.IsChecked == true)
        {
            ArrangeExpandedPreview();
            return;
        }

        InspectorHost.BorderThickness = isMobile
            ? new Thickness(0)
            : new Thickness(1);
        InspectorHost.CornerRadius = isMobile
            ? new CornerRadius(0)
            : new CornerRadius(12);
        InspectorHost.Margin = isMobile
            ? new Thickness(0)
            : new Thickness(0, PaneGutter, PaneGutter, PaneGutter);
        LibraryPane.Margin = isMobile
            ? new Thickness(PaneGutter)
            : new Thickness(PaneGutter, PaneGutter, 0, PaneGutter);
        FooterCommandBar.Padding = isMobile
            ? new Thickness(12, 8, 12, 8)
            : new Thickness(16, 10, 16, 10);
        FooterSecondaryRow.Height = isMobile
            ? GridLength.Auto
            : new GridLength(0);
        Grid.SetRow(StatusLiveRegion, 0);
        Grid.SetColumn(StatusLiveRegion, 0);
        Grid.SetColumnSpan(StatusLiveRegion, isMobile ? 2 : 1);
        Grid.SetRow(FooterActions, isMobile ? 1 : 0);
        Grid.SetColumn(FooterActions, isMobile ? 0 : 1);
        Grid.SetColumnSpan(FooterActions, isMobile ? 2 : 1);
        FooterActions.Margin = isMobile
            ? new Thickness(0, 8, 0, 0)
            : new Thickness(0);
        FooterStatusHost.Margin = isMobile
            ? new Thickness(0)
            : new Thickness(0, 0, 16, 0);
        if (isMobile)
        {
            StatusMessageText.Visibility = Visibility.Collapsed;
        }
        else
        {
            StatusMessageText.ClearValue(VisibilityProperty);
        }

        MobileToolbarRow.Height = isMobile
            ? new GridLength(48)
            : new GridLength(0);
        MobileToolbar.Visibility = isMobile
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (!isMobile)
        {
            _isLibraryDrawerOpen = false;
            LibraryScrim.Visibility = Visibility.Collapsed;
            LibraryPane.Visibility = Visibility.Visible;
            LibraryPane.IsCompact = useCompactRail;
            LibraryPane.HorizontalAlignment = HorizontalAlignment.Stretch;
            LibraryColumn.Width = new GridLength(
                (useCompactRail
                    ? WallpaperLibraryView.CompactWidth
                    : WallpaperLibraryView.ExpandedWidth) + PaneGutter);
            PreviewColumn.Width = new GridLength(1, GridUnitType.Star);
            InspectorColumn.Width = new GridLength(InspectorWidth + PaneGutter);
            Grid.SetRow(LibraryPane, 1);
            Grid.SetRowSpan(LibraryPane, 1);
            Grid.SetColumn(LibraryPane, 0);
            Grid.SetColumnSpan(LibraryPane, 1);
            Grid.SetRow(PreviewPane, 1);
            Grid.SetColumn(PreviewPane, 1);
            Grid.SetColumnSpan(PreviewPane, 1);
            Grid.SetRow(InspectorHost, 1);
            Grid.SetColumn(InspectorHost, 2);
            Grid.SetColumnSpan(InspectorHost, 1);
            PreviewPane.Visibility = Visibility.Visible;
            InspectorHost.Visibility = Visibility.Visible;
            PreviewView.SurfaceMinimumHeight = 220;
            UpdateMobileModeButtons();
            return;
        }

        LibraryColumn.Width = new GridLength(0);
        PreviewColumn.Width = new GridLength(1, GridUnitType.Star);
        InspectorColumn.Width = new GridLength(0);
        LibraryPane.IsCompact = false;
        LibraryPane.HorizontalAlignment = HorizontalAlignment.Left;
        LibraryPane.Visibility = _isLibraryDrawerOpen
            ? Visibility.Visible
            : Visibility.Collapsed;
        LibraryScrim.Visibility = _isLibraryDrawerOpen
            ? Visibility.Visible
            : Visibility.Collapsed;
        Grid.SetRow(LibraryPane, 0);
        Grid.SetRowSpan(LibraryPane, 2);
        Grid.SetColumn(LibraryPane, 0);
        Grid.SetColumnSpan(LibraryPane, 3);
        Grid.SetRow(PreviewPane, 1);
        Grid.SetColumn(PreviewPane, 0);
        Grid.SetColumnSpan(PreviewPane, 3);
        Grid.SetRow(InspectorHost, 1);
        Grid.SetColumn(InspectorHost, 0);
        Grid.SetColumnSpan(InspectorHost, 3);
        PreviewPane.Visibility = _mobilePane == MobileWorkbenchPane.Preview
            ? Visibility.Visible
            : Visibility.Collapsed;
        InspectorHost.Visibility = _mobilePane == MobileWorkbenchPane.Adjust
            ? Visibility.Visible
            : Visibility.Collapsed;
        PreviewView.SurfaceMinimumHeight = 120;
        UpdateMobileModeButtons();
    }

    internal static bool UsesStackedLayout(double width) =>
        width < MobileBreakpoint;

    internal static bool UsesCompactRail(double width) =>
        width >= MobileBreakpoint && width < ExpandedRailBreakpoint;

    private void LibraryDrawer_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        _isLibraryDrawerOpen = !_isLibraryDrawerOpen;
        UpdateResponsiveLayout(ActualWidth);
        if (_isLibraryDrawerOpen)
        {
            LibraryPane.FocusSelectedProfile();
        }
    }

    private void LibraryScrim_MouseLeftButtonDown(
        object sender,
        System.Windows.Input.MouseButtonEventArgs e)
    {
        _ = sender;
        e.Handled = true;
        CloseLibraryDrawer(restoreFocus: true);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        _ = sender;
        if (!e.IsRepeat && TryExecuteWorkbenchShortcut(e.Key, Keyboard.Modifiers))
        {
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Escape || DialogHost.Content is not null)
        {
            return;
        }

        if (StudioHost.Content is WallpaperStudioView { IsPickingSize: true } ||
            GalleryHost.Content is LocalGalleryView { IsSorting: true })
        {
            return;
        }

        if ((StudioHost.Content is WallpaperStudioView studio && studio.CloseLargePreview()) ||
            RequestStudioBack() ||
            (GalleryHost.Content is LocalGalleryView gallery && gallery.CloseLargePreview()) ||
            (GalleryHost.Content is ProfileLibraryView profiles && profiles.CloseLookStrip()) ||
            CloseGallery(restoreFocus: true) ||
            CloseWallpaperEngineLibrary(restoreFocus: true) ||
            CloseLibraryDrawer(restoreFocus: true) ||
            CloseExpandedPreview() ||
            InspectorPane.ClosePresetGallery())
        {
            e.Handled = true;
        }
        else if (PreviewView.IsComparing)
        {
            PreviewView.IsComparing = false;
            e.Handled = true;
        }
    }

    internal bool TryExecuteWorkbenchShortcut(Key key, ModifierKeys modifiers)
    {
        if (_studio is not null || GalleryHost.Content is not null || _isWallpaperEngineLibraryOpen ||
            DialogHost.Content is not null ||
            Keyboard.FocusedElement is TextBoxBase or System.Windows.Controls.ComboBox { IsDropDownOpen: true })
        {
            return false;
        }

        ICommand? command = (key, modifiers) switch
        {
            (Key.S, ModifierKeys.Control) => _viewModel.SaveDraftCommand,
            (Key.Z, ModifierKeys.Control) => _viewModel.UndoCommand,
            (Key.Y, ModifierKeys.Control) or
            (Key.Z, ModifierKeys.Control | ModifierKeys.Shift) => _viewModel.RedoCommand,
            _ => null,
        };
        if (command?.CanExecute(null) != true)
        {
            return false;
        }

        command.Execute(null);
        return true;
    }

    private void UpdateWallpaperEngineLibraryLayout(double width)
    {
        var isMobile = UsesStackedLayout(width);
        WallpaperEngineLibrary.Margin = isMobile
            ? new Thickness(0)
            : new Thickness(32);
        WallpaperEngineLibrary.MaxWidth = isMobile
            ? double.PositiveInfinity
            : 1120;
        WallpaperEngineLibrary.MaxHeight = isMobile
            ? double.PositiveInfinity
            : 760;
        WallpaperEngineLibrary.HorizontalAlignment = isMobile
            ? HorizontalAlignment.Stretch
            : HorizontalAlignment.Center;
        WallpaperEngineLibrary.VerticalAlignment = isMobile
            ? VerticalAlignment.Stretch
            : VerticalAlignment.Center;
    }

    private bool CloseWallpaperEngineLibrary(bool restoreFocus = false)
    {
        if (!_isWallpaperEngineLibraryOpen)
        {
            return false;
        }

        _isWallpaperEngineLibraryOpen = false;
        WallpaperEngineLibraryModalLayer.Visibility = Visibility.Collapsed;
        if (restoreFocus)
        {
            _ = Dispatcher.BeginInvoke(
                DispatcherPriority.Input,
                new Action(LibraryPane.FocusWallpaperEngineEntry));
        }

        return true;
    }

    private void ShowPreviewMode_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        SetMobilePane(MobileWorkbenchPane.Preview);
    }

    private void ShowAdjustMode_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        SetMobilePane(MobileWorkbenchPane.Adjust);
    }

    private void SetMobilePane(MobileWorkbenchPane pane)
    {
        _mobilePane = pane;
        CloseLibraryDrawer();
        UpdateResponsiveLayout(ActualWidth);
    }

    private bool CloseLibraryDrawer(bool restoreFocus = false)
    {
        if (!_isLibraryDrawerOpen)
        {
            return false;
        }

        _isLibraryDrawerOpen = false;
        LibraryPane.Visibility = Visibility.Collapsed;
        LibraryScrim.Visibility = Visibility.Collapsed;
        if (restoreFocus)
        {
            _ = Dispatcher.BeginInvoke(
                DispatcherPriority.Input,
                new Action(() => LibraryDrawerButton.Focus()));
        }

        return true;
    }

    private void UpdateMobileModeButtons()
    {
        var isPreviewSelected = _mobilePane == MobileWorkbenchPane.Preview;
        PreviewModeButton.Appearance = ControlAppearance.Transparent;
        AdjustModeButton.Appearance = ControlAppearance.Transparent;
        PreviewModeButton.SetResourceReference(
            System.Windows.Controls.Control.BackgroundProperty,
            isPreviewSelected
                ? "ControlFillColorSecondaryBrush"
                : "WorkbenchTransparentBrush");
        AdjustModeButton.SetResourceReference(
            System.Windows.Controls.Control.BackgroundProperty,
            isPreviewSelected
                ? "WorkbenchTransparentBrush"
                : "ControlFillColorSecondaryBrush");
        PreviewModeIndicator.Visibility = isPreviewSelected
            ? Visibility.Visible
            : Visibility.Collapsed;
        AdjustModeIndicator.Visibility = isPreviewSelected
            ? Visibility.Collapsed
            : Visibility.Visible;
        var selected = _text.GetStringOrFallback("State_Selected", "Selected");
        var notSelected = _text.GetStringOrFallback("State_NotSelected", "Not selected");
        AutomationProperties.SetItemStatus(
            PreviewModeButton,
            isPreviewSelected ? selected : notSelected);
        AutomationProperties.SetItemStatus(
            AdjustModeButton,
            isPreviewSelected ? notSelected : selected);
    }

    internal static Size ResolveMinimumWindowSize(double workAreaWidth, double workAreaHeight) =>
        new(
            Math.Min(DesignedMinimumWidth, Math.Max(1, workAreaWidth)),
            Math.Min(DesignedMinimumHeight, Math.Max(1, workAreaHeight)));

    internal static Size ResolveInitialWindowSize(double workAreaWidth, double workAreaHeight)
    {
        var availableWidth = Math.Max(1, workAreaWidth);
        var availableHeight = Math.Max(1, workAreaHeight);
        var minimum = ResolveMinimumWindowSize(availableWidth, availableHeight);
        return new Size(
            Math.Clamp(DesignedInitialWidth, minimum.Width, availableWidth),
            Math.Clamp(DesignedInitialHeight, minimum.Height, availableHeight));
    }

    private void ClampInitialSizeToWorkArea()
    {
        var workArea = SystemParameters.WorkArea;
        var availableWidth = Math.Max(1, workArea.Width);
        var availableHeight = Math.Max(1, workArea.Height);
        var minimum = ResolveMinimumWindowSize(availableWidth, availableHeight);
        var initial = ResolveInitialWindowSize(availableWidth, availableHeight);
        MinWidth = minimum.Width;
        MinHeight = minimum.Height;
        MaxWidth = availableWidth;
        MaxHeight = availableHeight;
        Width = initial.Width;
        Height = initial.Height;
    }

    private enum MobileWorkbenchPane
    {
        Preview,
        Adjust,
    }
}
