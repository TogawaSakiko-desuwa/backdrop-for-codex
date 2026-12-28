using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using BackdropForCodex.App.Models;
using BackdropForCodex.App.Services.Errors;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Media;
using BackdropForCodex.App.Services.Preferences;
using BackdropForCodex.App.Services.Wallpaper;
using BackdropForCodex.Core.Codex;
using BackdropForCodex.Core.Dynamic;
using BackdropForCodex.Core.Injection;
using BackdropForCodex.Core.Media;
using BackdropForCodex.Core.Runtime;
using BackdropForCodex.Core.Settings;
using BackdropForCodex.Core.Shortcuts;

namespace BackdropForCodex.App.ViewModels;

/// <summary>
/// Owns editable, persisted, and active wallpaper state independently so a failed launch can still
/// be represented as "saved, but not active".
/// </summary>
public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private const int MaximumPendingProfileMediaInvalidations = 256;

    private readonly record struct WebWallpaperPrivacyAuthorization(
        bool IsAuthorized,
        WallpaperSourceResolution? ExpectedSourceResolution)
    {
        internal static WebWallpaperPrivacyAuthorization Rejected =>
            new(IsAuthorized: false, ExpectedSourceResolution: null);

        internal static WebWallpaperPrivacyAuthorization Authorized(
            WallpaperSourceResolution? expectedSourceResolution = null) =>
            new(
                IsAuthorized: true,
                ExpectedSourceResolution: expectedSourceResolution);
    }

    private readonly record struct WebWallpaperPrivacyPreflight(
        bool IsAvailable,
        bool RequiresAcknowledgement,
        WallpaperSourceResolution? ExpectedSourceResolution)
    {
        internal static WebWallpaperPrivacyPreflight Unavailable =>
            new(
                IsAvailable: false,
                RequiresAcknowledgement: false,
                ExpectedSourceResolution: null);

        internal static WebWallpaperPrivacyPreflight Available(
            bool requiresAcknowledgement = false,
            WallpaperSourceResolution? expectedSourceResolution = null) =>
            new(
                IsAvailable: true,
                RequiresAcknowledgement: requiresAcknowledgement,
                ExpectedSourceResolution: expectedSourceResolution);
    }

    private readonly IWallpaperApplicationService _wallpaper;
    private readonly WallpaperDraftHistory _history = new();
    private readonly IWallpaperApplicationCapabilitySource? _capabilitySource;
    private readonly IUserFacingErrorMapper _errorMapper;
    private readonly IAppTextProvider _text;
    private readonly ISafeMediaPreviewService _previewMedia;
    private readonly WallpaperProfileCardProjection _profileProjection;
    private readonly IWallpaperSourceProviderRegistry _sourceRegistry;
    private readonly SynchronizationContext? _uiContext;
    private readonly object _initializationLock = new();
    private readonly object _webPrivacyPromptLock = new();
    private readonly object _profileMediaInvalidationLock = new();
    private readonly HashSet<string> _pendingProfileMediaInvalidations =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MediaReference> _missingProfileMedia =
        new(StringComparer.OrdinalIgnoreCase);
    private Timer? _profileMediaInvalidationTimer;
    private Timer? _missingProfileMediaProbeTimer;
    private bool _missingProfileMediaProbeScheduled;
    private bool _missingProfileMediaProbeRunning;
    private bool _refreshAllProfileCardsForMediaInvalidation;
    private int _missingProfileMediaProbeFailureCount;
    private Task? _initializationTask;
    private Task<bool>? _webPrivacyPromptTask;
    private readonly Lock _operationGate = new();
    private CancellationTokenSource? _operationCancellation;
    private WallpaperOperationProgress _operationProgress =
        WallpaperOperationProgress.Idle;
    private bool _isPaused;
    private bool _shortcutNeedsRetry;
    private string _operationStage = string.Empty;
    private string _statusTitle = string.Empty;
    private string _statusMessage = string.Empty;
    private UiStatusTone _statusTone;
    private bool _isStatusOpen;
    private bool _canRetryStatusApply;
    private bool _hasStatusDetails;
    private bool _isDisposed;
    private bool _loadingInitialProfiles;
    private WallpaperRuntimePhase _runtimePhase = WallpaperRuntimePhase.Idle;
    private WallpaperProfileCardItem? _selectedProfileCard;
    private bool _isSynchronizingProfileSelection;
    private Guid? _profileCardsGlobalProfileId;
    private IReadOnlyList<MediaReference> _profileCardsCatalog = [];
    private string _profileCardsTextSignature = string.Empty;
    private bool _sourceDiscoveryStatusActive;
    private bool _showingRegionStatus;
    private WallpaperRuntimeSurface? _lastRegionSurface;
    private long _statusAnnouncementVersion;
    private long? _liveProfileRevision;

    public MainWindowViewModel(
        IWallpaperApplicationService wallpaper,
        IAppPreferencesStore preferencesStore,
        IUserFacingErrorMapper errorMapper,
        IAppTextProvider text,
        ISafeMediaPreviewService? previewMedia = null,
        IWallpaperSourceProviderRegistry? sourceRegistry = null,
        IWallpaperEngineInstallationPreferenceManager?
            wallpaperEngineInstallationPreferenceManager = null)
    {
        _wallpaper = wallpaper ?? throw new ArgumentNullException(nameof(wallpaper));
        _capabilitySource = wallpaper as IWallpaperApplicationCapabilitySource;
        _errorMapper = errorMapper ?? throw new ArgumentNullException(nameof(errorMapper));
        _text = text ?? throw new ArgumentNullException(nameof(text));
        var mediaPreview = previewMedia ?? AppWallpaperSources.Preview;
        _previewMedia = mediaPreview;
        _sourceRegistry = sourceRegistry ??
            (mediaPreview as SafeMediaPreviewService)?.SourceRegistry ??
            AppWallpaperSources.Registry;
        _profileProjection = new WallpaperProfileCardProjection(_text, mediaPreview);
        Editor = new WallpaperEditorViewModel(_text, mediaPreview);
        Regions = new RegionBindingsViewModel(wallpaper, _text, () => CanEditDraft);
        Settings = new SettingsManagementViewModel(
            wallpaper,
            preferencesStore,
            Editor,
            mediaPreview,
            _sourceRegistry,
            wallpaperEngineInstallationPreferenceManager);
        Settings.PropertyChanged += Settings_PropertyChanged;
        Settings.Recents.CollectionChanged += Recents_CollectionChanged;
        SourceLibrary = new WallpaperSourceLibraryViewModel(
            _sourceRegistry,
            dynamicCapabilitySource: wallpaper as IDynamicWallpaperCapabilitySource,
            installationSelectionService:
                wallpaperEngineInstallationPreferenceManager is null
                    ? null
                    : Settings);
        SourceLibrary.PropertyChanged += SourceLibrary_PropertyChanged;
        _uiContext = SynchronizationContext.Current;
        _wallpaper.StatusChanged += Wallpaper_StatusChanged;
        MediaThumbnailInvalidationHub.SourceInvalidated += MediaThumbnail_SourceInvalidated;
        if (_capabilitySource is not null)
        {
            _capabilitySource.CapabilitiesChanged += Wallpaper_CapabilitiesChanged;
        }

        UndoCommand = new RelayCommand(() => NavigateHistory(redo: false), () => CanEditDraft && _history.CanUndo);
        RedoCommand = new RelayCommand(() => NavigateHistory(redo: true), () => CanEditDraft && _history.CanRedo);
        SaveDraftCommand = new AsyncRelayCommand(SaveDraftAsync, CanSaveDraft);
        TogglePauseCommand = new AsyncRelayCommand(TogglePauseAsync, CanTogglePause);
        DisableCommand = new AsyncRelayCommand(DisableAsync, CanDisable);
        CancelCommand =
            new RelayCommand(
                CancelCurrentOperation,
                () => OperationProgress.CanCancel);
        RetryShortcutCommand = new AsyncRelayCommand(RetryShortcutAsync, CanRetryShortcut);
        ClearRecentsCommand =
            new AsyncRelayCommand(
                ClearRecentsAsync,
                () => CanEdit && Recents.Count > 0);
        RemoveRecentCommand =
            new AsyncRelayCommand<RecentMediaItem>(
                item => item is null
                    ? Task.CompletedTask
                    : RemoveRecentAsync(item.MediaId),
                item => CanEdit && item is not null);
        CreateProfileCommand =
            new RelayCommand(CreateProfile, () => CanEditDraft);
        DuplicateProfileCommand =
            new RelayCommand<WallpaperProfileCardItem>(
                DuplicateProfile,
                _ => CanEditDraft);
        RenameProfileCommand =
            new AsyncRelayCommand<WallpaperProfileCardItem>(
                RenameProfileAsync,
                _ => CanEditDraft);
        DeleteProfileCommand =
            new AsyncRelayCommand<WallpaperProfileCardItem>(
                DeleteProfileAsync,
                item => CanEditDraft && item is not null && ProfileCards.Count > 1);
    }

    public ObservableCollection<RecentMediaItem> Recents => Settings.Recents;

    public WallpaperEditorViewModel Editor { get; }

    public RegionBindingsViewModel Regions { get; }

    public WallpaperSourceLibraryViewModel SourceLibrary { get; }

    public SettingsManagementViewModel Settings { get; }

    public IRelayCommand UndoCommand { get; }

    public IRelayCommand RedoCommand { get; }

    public IAsyncRelayCommand SaveDraftCommand { get; }

    public IAsyncRelayCommand TogglePauseCommand { get; }

    public IAsyncRelayCommand DisableCommand { get; }

    public IRelayCommand CancelCommand { get; }

    public IAsyncRelayCommand RetryShortcutCommand { get; }

    public IAsyncRelayCommand ClearRecentsCommand { get; }

    public IAsyncRelayCommand<RecentMediaItem> RemoveRecentCommand { get; }

    public IRelayCommand CreateProfileCommand { get; }

    public IRelayCommand<WallpaperProfileCardItem> DuplicateProfileCommand { get; }

    public IAsyncRelayCommand<WallpaperProfileCardItem> RenameProfileCommand { get; }

    public IAsyncRelayCommand<WallpaperProfileCardItem> DeleteProfileCommand { get; }

    private readonly ProfileCardCollection _profileCards = [];

    public ObservableCollection<WallpaperProfileCardItem> ProfileCards => _profileCards;

    public WallpaperProfileCardItem? SelectedProfileCard
    {
        get => _selectedProfileCard;
        set
        {
            if (!SetProperty(ref _selectedProfileCard, value) ||
                value is null ||
                _isSynchronizingProfileSelection)
            {
                return;
            }

            _wallpaper.SelectProfile(value.ProfileId);
            Editor.ApplyWorkspace(_wallpaper.Workspace);
            QueueReferenceAvailabilityRefresh(Editor.SelectedMediaReference);
        }
    }

    public WallpaperConfigurationState ConfigurationState => Settings.ConfigurationState;

    public SettingsV3 SavedDesired => Settings.SavedDesired;

    public SettingsV3? ActiveSnapshot => Settings.ActiveSnapshot;

    public WallpaperOperationProgress OperationProgress
    {
        get => _operationProgress;
        private set
        {
            if (SetProperty(ref _operationProgress, value))
            {
                OnPropertyChanged(nameof(IsBusy));
                OnPropertyChanged(nameof(FooterStatusText));
                OnPropertyChanged(nameof(CanEdit));
                OnPropertyChanged(nameof(CanEditDraft));
                OnPropertyChanged(nameof(CanSubmitApply));
                OnPropertyChanged(nameof(CanClearSelectedMedia));
                OnPropertyChanged(nameof(CanOpenSettings));
                OnPropertyChanged(nameof(CanReset));
                OnPropertyChanged(nameof(CanRestoreVersion1Backup));
                Editor.SetEditingEnabled(CanEdit);
                NotifyCommandStateChanged();
            }
        }
    }

    public AppPreferencesV1 Preferences => Settings.Preferences;

    public ThemeMode ThemeMode => Settings.ThemeMode;

    public bool HasShownTrayTip => Settings.HasShownTrayTip;

    public bool ShouldShowFirstCloseTip => Settings.ShouldShowFirstCloseTip;

    public int? FuturePreferencesVersion => Settings.FuturePreferencesVersion;

    public bool HasProtectedPreferences => Settings.HasProtectedPreferences;

    public bool IsBusy => OperationProgress.IsBusy;

    public bool CanEditDraft =>
        !HasProtectedSettings &&
        OperationProgress.Stage != WallpaperOperationStage.Resetting;

    private bool UsesRegionSwitching => RegionWallpaperPlan.IsActive(_wallpaper.Workspace.Draft);

    public bool RequiresCdpRisk =>
        (Editor.HasSelectedMedia || UsesRegionSwitching) && !Editor.AcceptedCdpRisk;

    internal bool RequiresShortcutCdpRisk =>
        !SavedDesired.AcceptedCdpRisk &&
        (SavedDesired.ResolveProfile(SemanticRegion.Global).MediaId.HasValue || RegionWallpaperPlan.IsActive(SavedDesired));

    private MediaReference? LaunchMedia(RuntimeLaunchMode launchMode)
    {
        if (launchMode == RuntimeLaunchMode.ManualApply)
        {
            return Editor.SelectedMediaReference;
        }

        var saved = _wallpaper.Workspace.SavedDesired;
        return saved.ResolveProfile(SemanticRegion.Global).MediaId is { } id ? saved.FindMedia(id) : null;
    }

    public bool CanSubmitApply =>
        !HasProtectedSettings &&
        (UsesRegionSwitching ||
         Editor.SelectedMediaReference is not { } selectedMedia ||
         SourceLibrary.CanActivate(selectedMedia)) &&
        OperationProgress.Stage is not
            WallpaperOperationStage.Resetting and not
            WallpaperOperationStage.Saving and not
            WallpaperOperationStage.Restoring;

    public bool CanClearSelectedMedia => CanEditDraft && Editor.HasSelectedMedia;

    public bool CanEdit => CanEditDraft;

    public bool CanOpenSettings =>
        OperationProgress.Stage != WallpaperOperationStage.Resetting;

    public bool CanReset => !IsBusy;

    public bool HasProtectedSettings => Settings.HasProtectedSettings;

    public bool HasVersion1Backup => Settings.HasVersion1Backup;

    public bool CanRestoreVersion1Backup =>
        !IsBusy &&
        HasProtectedSettings &&
        HasVersion1Backup &&
        Settings.SupportsVersion1BackupRestore;

    public bool IsActive => Settings.IsActive;

    public WallpaperRuntimePhase RuntimePhase
    {
        get => _runtimePhase;
        private set => SetProperty(ref _runtimePhase, value);
    }

    internal WallpaperRuntimeError? RuntimeError =>
        _wallpaper.Workspace.RuntimeSurface.Error;

    internal CompatibilityCapabilities? CompatibilityCapabilities =>
        (_wallpaper as IWallpaperApplicationCapabilitySource)?.Capabilities;

    private bool OnlyGlobalAvailable =>
        CompatibilityCapabilities is { Global.IsAvailable: true, Regions.IsAvailable: false };

    private string RegionUnavailableTitle =>
        _text.GetStringOrFallback("Region_UnavailableTitle", "Page recognition unavailable");

    internal WallpaperCompatibilitySnapshot WallpaperCompatibility =>
        _capabilitySource?.Compatibility ?? WallpaperCompatibilitySnapshot.NotEvaluated;

    public bool IsPaused
    {
        get => _isPaused;
        private set
        {
            if (SetProperty(ref _isPaused, value))
            {
                OnPropertyChanged(nameof(PauseButtonText));
                NotifyCommandStateChanged();
            }
        }
    }

    public bool IsSavedButInactive => Settings.IsSavedButInactive;

    public bool ShortcutNeedsRetry
    {
        get => _shortcutNeedsRetry;
        private set
        {
            if (SetProperty(ref _shortcutNeedsRetry, value))
            {
                NotifyCommandStateChanged();
            }
        }
    }

    public string OperationStage
    {
        get => _operationStage;
        private set
        {
            if (SetProperty(ref _operationStage, value))
            {
                OnPropertyChanged(nameof(FooterStatusText));
            }
        }
    }

    public string StatusTitle
    {
        get => _statusTitle;
        private set => SetProperty(ref _statusTitle, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public UiStatusTone StatusTone
    {
        get => _statusTone;
        private set => SetProperty(ref _statusTone, value);
    }

    public long StatusAnnouncementVersion => _statusAnnouncementVersion;

    public bool IsStatusOpen
    {
        get => _isStatusOpen;
        set
        {
            if (!SetProperty(ref _isStatusOpen, value) || value)
            {
                return;
            }

            _showingRegionStatus = false;
            CanRetryStatusApply = false;
            HasStatusDetails = false;
        }
    }

    public bool CanRetryStatusApply
    {
        get => _canRetryStatusApply;
        private set => SetProperty(ref _canRetryStatusApply, value);
    }

    public bool HasStatusDetails
    {
        get => _hasStatusDetails;
        private set => SetProperty(ref _hasStatusDetails, value);
    }

    public bool IsDraftDirty => Settings.IsDraftDirty;

    public string WorkspaceStatusText
    {
        get
        {
            var workspace = _wallpaper.Workspace;
            if (workspace.RuntimeSurface.Kind == WallpaperRuntimeSurfaceKind.Faulted)
            {
                return _text.GetStringOrFallback("Workspace_ActivationFailed", "Activation failed");
            }

            if (workspace.Error is not null)
            {
                return workspace.Error.Stage ==
                        WallpaperWorkspaceErrorStage.Runtime &&
                    IsSavedButInactive
                    ? _text.GetStringOrFallback(
                        "Workspace_SavedNotActive",
                        "Saved, not activated")
                    : _text.GetStringOrFallback("Workspace_ActivationFailed", "Activation failed");
            }

            if (workspace.RuntimeSurface.Region is { MediaUnavailable: true })
            {
                var fallback = DescribeRegionFallback(workspace.RuntimeSurface);
                return IsDraftDirty
                    ? $"{fallback} · {_text.GetStringOrFallback("Workspace_DraftUnsaved", "Unsaved changes")}"
                    : fallback;
            }

            if (IsDraftDirty)
            {
                return _text.GetStringOrFallback("Workspace_DraftUnsaved", "Unsaved changes");
            }

            if (_liveProfileRevision == workspace.LatestRevision &&
                workspace.ActiveSnapshot is { } live && workspace.RuntimeSurface.MediaId.HasValue &&
                workspace.RuntimeSurface.Region is not { Applied: not SemanticRegion.Global })
            {
                var name = live.ResolveProfile(SemanticRegion.Global).Name;
                return $"{_text.GetStringOrFallback("SmartTray_Playing", "Playing")} · {name}";
            }

            if (IsSavedButInactive && !(_liveProfileRevision == workspace.LatestRevision &&
                    workspace.RuntimeSurface.Region is not null))
            {
                if (workspace.ActiveSnapshot is null &&
                    workspace.SavedDesired.ResolveProfile(SemanticRegion.Global).MediaId is null &&
                    !RegionWallpaperPlan.IsActive(workspace.SavedDesired))
                {
                    return _text.GetStringOrFallback("Workspace_Official", "Official background");
                }

                return _text.GetStringOrFallback("Workspace_SavedPending", "Saved · Pending");
            }

            if (workspace.RuntimeSurface.Region is { } region &&
                workspace.ActiveSnapshot is { } active)
            {
                if (OnlyGlobalAvailable)
                {
                    return RegionUnavailableTitle;
                }

                var page = region.Applied switch
                {
                    SemanticRegion.Home => _text.GetStringOrFallback("Region_Home", "Home"),
                    SemanticRegion.Conversation => _text.GetStringOrFallback("Region_Conversation", "Conversation"),
                    _ => _text.GetStringOrFallback("Region_Global", "Global"),
                };
                var name = workspace.RuntimeSurface.MediaId is null
                    ? _text.GetStringOrFallback("Workspace_Official", "Official background")
                    : active.ResolveProfile(region.Applied).Name switch
                    {
                        "Global" => _text.GetStringOrFallback("Profile_DefaultName", "Default"),
                        var profileName => profileName,
                    };
                return $"{page} · {name}";
            }

            if (workspace.RuntimeSurface.Kind ==
                WallpaperRuntimeSurfaceKind.MediaActive)
            {
                return _text.GetStringOrFallback("Workspace_MediaActive", "Media running");
            }

            if (workspace.RuntimeSurface.Kind == WallpaperRuntimeSurfaceKind.Official &&
                workspace.ActiveSnapshot is not null)
            {
                return _text.GetStringOrFallback("Workspace_Official", "Official background");
            }

            return workspace.RuntimeSurface.Kind ==
                WallpaperRuntimeSurfaceKind.Disconnected
                ? _text.GetStringOrFallback("Workspace_Disconnected", "Codex disconnected")
                : _text.GetStringOrFallback("Workspace_Official", "Official background");
        }
    }

    public string FooterStatusText =>
        IsBusy && !string.IsNullOrWhiteSpace(OperationStage)
            ? OperationStage
            : WorkspaceStatusText;

    public string ApplyButtonText => IsActive
        ? _text.GetStringOrFallback("Action_ApplyChanges", "Apply changes")
        : _text.GetStringOrFallback("Action_ApplyAndLaunch", "Apply & launch Codex");

    public string PauseButtonText => IsPaused
        ? _text.GetStringOrFallback("Action_ResumeVideo", "Resume wallpaper")
        : _text.GetStringOrFallback("Action_PauseVideo", "Pause wallpaper");

    internal Func<ProfileRenameRequestedEventArgs, Task<string?>>?
        RenameProfilePromptAsync
    { get; set; }

    internal Func<ProfileDeleteRequestedEventArgs, Task<bool>>?
        DeleteProfilePromptAsync
    { get; set; }

    internal Func<CancellationToken, Task<bool>>?
        WebWallpaperPrivacyPromptAsync
    { get; set; }

    internal Action? RestoreProfileFocus { get; set; }

    public void SetFocus(double focusX, double focusY) =>
        Editor.SetFocus(focusX, focusY);

    internal void BeginEditGesture() => _history.BeginGesture(_wallpaper.Workspace);

    internal void EndEditGesture()
    {
        _history.EndGesture(_wallpaper.Workspace);
        NotifyHistoryChanged();
    }

    private void NavigateHistory(bool redo)
    {
        if (!CanEditDraft)
        {
            return;
        }

        _history.Navigate(redo, _wallpaper.Workspace, RestoreDraft);
        NotifyHistoryChanged();
    }

    private void RestoreDraft(SettingsV3 target)
    {
        var previousMedia = Editor.SelectedMediaReference;
        _wallpaper.ReplaceDraft(target);
        Editor.ApplyWorkspace(_wallpaper.Workspace);
        Settings.RefreshWorkspace();
        if (previousMedia != Editor.SelectedMediaReference)
        {
            QueueReferenceAvailabilityRefresh(Editor.SelectedMediaReference);
        }
    }

    private void NotifyHistoryChanged()
    {
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

    public void ResetFocus() => Editor.ResetFocus();

    public void NudgeFocus(double horizontalDelta, double verticalDelta) =>
        Editor.NudgeFocus(horizontalDelta, verticalDelta);

    public void ClearSelectedMedia()
    {
        if (!CanEditDraft || SelectedProfileCard is null)
        {
            return;
        }

        _wallpaper.ClearMedia(SelectedProfileCard.ProfileId);
        Editor.ApplyWorkspace(_wallpaper.Workspace);
        QueueReferenceAvailabilityRefresh(reference: null);
    }

    private void CreateProfile()
    {
        if (!CanEditDraft)
        {
            return;
        }

        _wallpaper.CreateProfile(
            _text.GetStringOrFallback("Action_NewProfile", "New profile"));
        Editor.ApplyWorkspace(_wallpaper.Workspace);
        SynchronizeProfileCards();
        RestoreProfileFocus?.Invoke();
    }

    private void DuplicateProfile(WallpaperProfileCardItem? item)
    {
        if (!CanEditDraft || item is null)
        {
            return;
        }

        _wallpaper.DuplicateProfile(
            item.ProfileId,
            _text.GetStringOrFallback("Profile_CopySuffix", "Copy"));
        Editor.ApplyWorkspace(_wallpaper.Workspace);
        SynchronizeProfileCards();
        RestoreProfileFocus?.Invoke();
    }

    private async Task RenameProfileAsync(WallpaperProfileCardItem? item)
    {
        if (!CanEditDraft || item is null)
        {
            return;
        }

        var request = new ProfileRenameRequestedEventArgs(
            item.ProfileId,
            item.Name);
        var newName = RenameProfilePromptAsync is null
            ? null
            : await RenameProfilePromptAsync(request).ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(newName))
        {
            return;
        }

        _wallpaper.RenameProfile(item.ProfileId, newName);
        SynchronizeProfileCards();
        RestoreProfileFocus?.Invoke();
    }

    private async Task DeleteProfileAsync(WallpaperProfileCardItem? item)
    {
        if (item is not null && await RemoveProfilesAsync(new HashSet<Guid> { item.ProfileId }))
        {
            RestoreProfileFocus?.Invoke();
        }
    }

    public Task InitializeAsync()
    {
        lock (_initializationLock)
        {
            return _initializationTask ??= InitializeCoreAsync();
        }
    }

    public async Task RefreshWallpaperEngineLibraryAsync(
        CancellationToken cancellationToken = default)
    {
        await InitializeAsync().WaitAsync(cancellationToken).ConfigureAwait(true);
        await SourceLibrary.RefreshAsync(cancellationToken).ConfigureAwait(true);
    }

    public void SelectMedia(string mediaPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaPath);
        if (!CanEdit)
        {
            return;
        }

        Editor.SelectMedia(mediaPath);
        QueueReferenceAvailabilityRefresh(reference: null);
        ShowMissingMediaStatusIfNeeded();
    }

    private void ShowMissingMediaStatusIfNeeded()
    {
        if (Editor.IsMediaMissing)
        {
            ShowStatus(
                _text.GetStringOrFallback("Status_MissingTitle", "Media unavailable"),
                _text.GetStringOrFallback(
                    "Status_MissingMessage",
                    "The saved file no longer exists. Choose another file or remove it from recent media."),
                UiStatusTone.Warning);
        }
    }

    public void SelectSource(WallpaperSourceDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        _ = _sourceRegistry.GetRequired(descriptor.SourceKind);
        if (!CanEdit)
        {
            return;
        }

        if (descriptor.DeliveryKind is not (
                WallpaperDeliveryKind.DirectMedia or
                WallpaperDeliveryKind.WallpaperEngineWindow))
        {
            throw new WallpaperContentNotSupportedException(descriptor);
        }

        Editor.SelectSource(descriptor);
        SourceLibrary.UseResolvedDescriptor(descriptor);
        ShowMissingMediaStatusIfNeeded();
    }

    public void SelectSource(MediaReference reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var snapshot = reference.Snapshot();
        _ = _sourceRegistry.GetRequired(snapshot.SourceKind);
        if (!IsSelectableReference(snapshot))
        {
            throw new ArgumentException(
                "The saved reference does not identify supported direct or dynamic wallpaper content.",
                nameof(reference));
        }

        if (!CanEdit)
        {
            return;
        }

        Editor.SelectMediaReference(snapshot);
        QueueReferenceAvailabilityRefresh(snapshot);
        ShowMissingMediaStatusIfNeeded();
    }

    public async Task AcceptRiskAsync(CancellationToken cancellationToken = default)
    {
        await InitializeAsync().ConfigureAwait(true);
        if (Editor.AcceptedCdpRisk || HasProtectedSettings)
        {
            return;
        }

        var operation = IsBusy
            ? null
            : BeginOperation(
                _text.GetStringOrFallback("Stage_Saving", "Saving settings…"),
                cancellationToken,
                WallpaperOperationStage.Saving);
        try
        {
            var saved = await Settings
                .SaveRiskAcceptanceAsync(
                    SavedDesired,
                    accepted: true,
                    operation?.Token ?? cancellationToken)
                .ConfigureAwait(true);
            Settings.SetPersistedSettings(saved, synchronizeEditor: false);
            Editor.SetRiskAccepted(accepted: true);
            ShowStatus(
                _text.GetStringOrFallback("Status_RiskAcceptedTitle", "Enhanced launch enabled"),
                _text.GetStringOrFallback(
                    "Status_RiskAcceptedMessage",
                    "The local debugging-port acknowledgement was saved."),
                UiStatusTone.Success);
        }
        finally
        {
            if (operation is not null)
            {
                EndOperation(operation);
            }
        }
    }

    public async Task RevokeRiskAsync(CancellationToken cancellationToken = default)
    {
        await InitializeAsync().ConfigureAwait(true);
        if (IsBusy || HasProtectedSettings)
        {
            return;
        }

        var operation = BeginOperation(
            _text.GetStringOrFallback("Stage_Saving", "Saving settings…"),
            cancellationToken,
            WallpaperOperationStage.Saving);
        try
        {
            var saved = await Settings
                .SaveRiskAcceptanceAsync(
                    SavedDesired,
                    accepted: false,
                    operation.Token)
                .ConfigureAwait(true);
            Settings.SetPersistedSettings(saved, synchronizeEditor: false);
            Editor.SetRiskAccepted(accepted: false);
            ShowStatus(
                _text.GetStringOrFallback("Status_RiskRevokedTitle", "Enhanced launch disabled"),
                _text.GetStringOrFallback(
                    "Status_RiskRevokedMessage",
                    "Future launches will require acknowledgement again."),
                UiStatusTone.Informational);
        }
        finally
        {
            EndOperation(operation);
        }
    }

    private bool CanSaveDraft() => CanEditDraft && IsDraftDirty && !IsBusy;

    private async Task SaveDraftAsync()
    {
        if (!CanSaveDraft())
        {
            return;
        }

        var operation = BeginOperation(
            _text.GetStringOrFallback("Stage_Saving", "Saving settings…"),
            CancellationToken.None,
            WallpaperOperationStage.Saving);
        var cancellation = operation.Token;
        try
        {
            await _wallpaper.SaveDraftAsync(cancellation).ConfigureAwait(true);
            // The workspace publishes the saved snapshot and any still-newer edits together.
            // Do not reload the editor or replace it with the submitted snapshot.
            Settings.RefreshWorkspace();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            ShowError(_errorMapper.Map(exception, UserFacingOperation.SaveWallpaperSettings));
        }
        finally
        {
            EndOperation(operation);
        }
    }

    public async Task<bool> ApplyAsync(CancellationToken cancellationToken = default)
    {
        await InitializeAsync().ConfigureAwait(true);
        if (!CanSubmitApply)
        {
            return false;
        }

        if (Editor.HasSelectedMedia && Editor.IsMediaMissing && !UsesRegionSwitching)
        {
            ShowStatus(
                _text.GetStringOrFallback("Status_MissingTitle", "Media unavailable"),
                _text.GetStringOrFallback(
                    "Status_ProfileMediaMissingMessage",
                    "The saved file no longer exists. Choose another file or clear this profile's media."),
                UiStatusTone.Warning);
            return false;
        }

        var privacyAuthorization =
            await PrepareWebWallpaperPrivacyAuthorizationAsync(RuntimeLaunchMode.ManualApply, cancellationToken)
                .ConfigureAwait(true);
        if (!privacyAuthorization.IsAuthorized)
        {
            return false;
        }

        if (RequiresCdpRisk)
        {
            ShowStatus(
                _text.GetStringOrFallback("Status_RiskRequiredTitle", "Review enhanced launch"),
                _text.GetStringOrFallback(
                    "Status_RiskRequiredMessage",
                    "Review the local Chromium debugging-port notice before applying."),
                UiStatusTone.Warning);
            return false;
        }

        return await RunApplyAsync(
                RuntimeLaunchMode.ManualApply,
                privacyAuthorization.ExpectedSourceResolution,
                cancellationToken)
            .ConfigureAwait(true);
    }

    public async Task<AutoLaunchOutcome> AutoLaunchAsync(
        CancellationToken cancellationToken = default)
    {
        await InitializeAsync().ConfigureAwait(true);
        if (HasProtectedSettings)
        {
            return AutoLaunchOutcome.Failed;
        }

        if (!RegionWallpaperPlan.IsActive(SavedDesired) &&
            LaunchMedia(RuntimeLaunchMode.EnhancedShortcut) is { SourceKind: MediaSourceKind.LocalFile } local &&
            !IsProfileMediaAvailable(local))
        {
            ShowStatus(
                _text.GetStringOrFallback("Status_AutoLaunchNeedsMediaTitle", "Wallpaper needs attention"),
                _text.GetStringOrFallback(
                    "Status_AutoLaunchNeedsMediaMessage",
                    "Choose an available wallpaper before using the enhanced shortcut."),
                UiStatusTone.Warning);
            return AutoLaunchOutcome.NeedsMedia;
        }

        var privacyAuthorization =
            await PrepareWebWallpaperPrivacyAuthorizationAsync(RuntimeLaunchMode.EnhancedShortcut, cancellationToken)
                .ConfigureAwait(true);
        if (!privacyAuthorization.IsAuthorized)
        {
            return AutoLaunchOutcome.NeedsPrivacyAcknowledgement;
        }

        if (RequiresShortcutCdpRisk)
        {
            ShowStatus(
                _text.GetStringOrFallback("Status_RiskRequiredTitle", "Review enhanced launch"),
                _text.GetStringOrFallback(
                    "Status_RiskRequiredMessage",
                    "Review the local Chromium debugging-port notice before applying."),
                UiStatusTone.Warning);
            return AutoLaunchOutcome.NeedsRiskAcknowledgement;
        }

        return await RunApplyAsync(
                RuntimeLaunchMode.EnhancedShortcut,
                privacyAuthorization.ExpectedSourceResolution,
                cancellationToken)
            .ConfigureAwait(true)
            ? AutoLaunchOutcome.Applied
            : AutoLaunchOutcome.Failed;
    }

    internal async Task<bool> EnsureWebWallpaperPrivacyAcknowledgedAsync(
        RuntimeLaunchMode launchMode = RuntimeLaunchMode.ManualApply,
        CancellationToken cancellationToken = default) =>
        (await PrepareWebWallpaperPrivacyAuthorizationAsync(launchMode, cancellationToken)
            .ConfigureAwait(true)).IsAuthorized;

    private async Task<WebWallpaperPrivacyAuthorization>
        PrepareWebWallpaperPrivacyAuthorizationAsync(
            RuntimeLaunchMode launchMode,
            CancellationToken cancellationToken)
    {
        // Automatic switching exclusively resolves direct media. The coordinator rejects
        // projects that change delivery kind and handles missing files per page.
        var selected = LaunchMedia(launchMode);
        var switching = launchMode == RuntimeLaunchMode.EnhancedShortcut
            ? RegionWallpaperPlan.IsActive(SavedDesired)
            : UsesRegionSwitching;
        if (selected is null || switching)
        {
            return WebWallpaperPrivacyAuthorization.Authorized();
        }

        // Share the privacy notice, never the result of resolving a specific project.
        // The saved shortcut and the current editor can point at different projects.
        var preflight = await ResolveWebWallpaperPrivacyRequirementAsync(selected, cancellationToken)
            .ConfigureAwait(true);
        if (!preflight.IsAvailable || !IsCurrent())
        {
            ShowStatus(
                _text.GetStringOrFallback("Status_MissingTitle", "Media unavailable"),
                _text.GetStringOrFallback(
                    "Status_ProfileMediaMissingMessage",
                    "The saved file no longer exists. Choose another file or clear this profile's media."),
                UiStatusTone.Warning);
            return WebWallpaperPrivacyAuthorization.Rejected;
        }

        if (preflight.RequiresAcknowledgement)
        {
            Task<bool> notice;
            lock (_webPrivacyPromptLock)
            {
                notice = _webPrivacyPromptTask ??= ConfirmWebWallpaperPrivacyAsync(cancellationToken);
            }

            if (!await notice.WaitAsync(cancellationToken).ConfigureAwait(true) || !IsCurrent())
            {
                return WebWallpaperPrivacyAuthorization.Rejected;
            }
        }

        return WebWallpaperPrivacyAuthorization.Authorized(preflight.ExpectedSourceResolution);

        bool IsCurrent() => LaunchMedia(launchMode) is { } current && IdentifiesSameSource(selected, current);
    }

    private async Task<bool> ConfirmWebWallpaperPrivacyAsync(CancellationToken cancellationToken)
    {
        // Publish the shared task before a synchronous prompt completes.
        await Task.Yield();
        try
        {
            var prompt = WebWallpaperPrivacyPromptAsync;
            if (prompt is null || !await prompt(cancellationToken).ConfigureAwait(true))
            {
                ShowStatus(
                    _text.GetStringOrFallback(
                        "Status_WebPrivacyRequiredTitle",
                        "Web wallpaper confirmation required"),
                    _text.GetStringOrFallback(
                        "Status_WebPrivacyRequiredMessage",
                        "Confirm the Web wallpaper privacy notice before applying."),
                    UiStatusTone.Warning);
                return false;
            }

            await Settings
                .AcknowledgeWebWallpaperPrivacyNoticeAsync(cancellationToken)
                .ConfigureAwait(true);
            return true;
        }
        finally
        {
            lock (_webPrivacyPromptLock)
            {
                _webPrivacyPromptTask = null;
            }
        }
    }

    private async Task<WebWallpaperPrivacyPreflight>
        ResolveWebWallpaperPrivacyRequirementAsync(
        MediaReference selected,
        CancellationToken cancellationToken)
    {
        if (selected.SourceKind is not (
                MediaSourceKind.WallpaperEngineLocalProject or
                MediaSourceKind.WallpaperEngineWorkshopProject))
        {
            return WebWallpaperPrivacyPreflight.Available(
                requiresAcknowledgement:
                    !Preferences.HasAcknowledgedWebWallpaperPrivacyNotice &&
                    selected.LastKnownContentKind == WallpaperContentKind.Web);
        }

        try
        {
            var resolution = await _sourceRegistry
                .ResolveRequiredAsync(selected, cancellationToken)
                .ConfigureAwait(true);
            return WebWallpaperPrivacyPreflight.Available(
                requiresAcknowledgement:
                    !Preferences.HasAcknowledgedWebWallpaperPrivacyNotice &&
                    resolution.Descriptor.ContentKind == WallpaperContentKind.Web,
                resolution);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is
            WallpaperEngineUnavailableException or
            WallpaperEngineProjectUnavailableException or
            WallpaperSourceCapabilityException or
            KeyNotFoundException)
        {
            return WebWallpaperPrivacyPreflight.Unavailable;
        }
    }

    private static bool IdentifiesSameSource(MediaReference left, MediaReference right) =>
        left.SourceKind == right.SourceKind &&
        string.Equals(
            left.SourceIdentifier,
            right.SourceIdentifier,
            left.SourceKind == MediaSourceKind.WallpaperEngineLocalProject
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal);

    public async Task RemoveRecentAsync(
        string mediaPath,
        CancellationToken cancellationToken = default)
    {
        await InitializeAsync().ConfigureAwait(true);
        if (IsBusy || HasProtectedSettings)
        {
            return;
        }

        var operation = BeginOperation(
            _text.GetStringOrFallback("Stage_Saving", "Saving settings…"),
            cancellationToken,
            WallpaperOperationStage.Saving);
        try
        {
            var saved = await Settings
                .RemoveRecentAsync(
                    SavedDesired,
                    mediaPath,
                    operation.Token)
                .ConfigureAwait(true);
            Settings.SetPersistedSettings(saved, synchronizeEditor: false);
        }
        finally
        {
            EndOperation(operation);
        }
    }

    public async Task RemoveRecentAsync(
        Guid mediaId,
        CancellationToken cancellationToken = default)
    {
        await InitializeAsync().ConfigureAwait(true);
        if (IsBusy || HasProtectedSettings)
        {
            return;
        }

        var operation = BeginOperation(
            _text.GetStringOrFallback("Stage_Saving", "Saving settings…"),
            cancellationToken,
            WallpaperOperationStage.Saving);
        try
        {
            var saved = await Settings
                .RemoveRecentAsync(
                    SavedDesired,
                    mediaId,
                    operation.Token)
                .ConfigureAwait(true);
            Settings.SetPersistedSettings(saved, synchronizeEditor: false);
        }
        finally
        {
            EndOperation(operation);
        }
    }

    public async Task ClearRecentsAsync()
    {
        if (IsBusy || HasProtectedSettings)
        {
            return;
        }

        CancellationTokenSource? operation = null;
        try
        {
            await InitializeAsync().ConfigureAwait(true);
            if (IsBusy || HasProtectedSettings)
            {
                return;
            }

            operation = BeginOperation(
                _text.GetStringOrFallback("Stage_Saving", "Saving settings…"),
                CancellationToken.None,
                WallpaperOperationStage.Saving);
            var saved = await Settings
                .ClearRecentsAsync(
                    SavedDesired,
                    operation.Token)
                .ConfigureAwait(true);
            Settings.SetPersistedSettings(saved, synchronizeEditor: false);
            ShowStatus(
                _text.GetStringOrFallback("Status_RecentsClearedTitle", "Recent media cleared"),
                _text.GetStringOrFallback(
                    "Status_RecentsClearedMessage",
                    "No wallpaper files were deleted from disk."),
                UiStatusTone.Success);
        }
        catch (Exception exception)
        {
            ShowError(_errorMapper.Map(exception, UserFacingOperation.SaveWallpaperSettings));
        }
        finally
        {
            if (operation is not null)
            {
                EndOperation(operation);
            }
        }
    }

    public async Task SetThemeModeAsync(
        ThemeMode themeMode,
        CancellationToken cancellationToken = default)
    {
        await InitializeAsync().ConfigureAwait(true);
        await Settings
            .SetThemeModeAsync(themeMode, cancellationToken)
            .ConfigureAwait(true);
    }

    public async Task MarkTrayTipShownAsync(CancellationToken cancellationToken = default)
    {
        await InitializeAsync().ConfigureAwait(true);
        await Settings
            .MarkTrayTipShownAsync(cancellationToken)
            .ConfigureAwait(true);
    }

    internal Action? ResetUpdatePreferences { get; set; }
    internal Action? ResetSwitchingPreferences { get; set; }

    internal Action? ResetGalleryPreferences { get; set; }

    internal Func<Task>? ResetWorkbenchAsync { get; set; }

    internal void HandleProfileSwitch(long revision, bool succeeded)
    {
        if (_isDisposed || revision != _wallpaper.Workspace.LatestRevision)
        {
            return;
        }

        if (succeeded)
        {
            _liveProfileRevision = revision;
            if (IsStatusOpen && string.Equals(StatusTitle,
                _text.GetStringOrFallback("SmartTray_Failed", "Could not switch wallpaper"), StringComparison.Ordinal))
            {
                IsStatusOpen = false;
            }

            OnPropertyChanged(nameof(WorkspaceStatusText));
            OnPropertyChanged(nameof(FooterStatusText));
        }
        else if (!IsBusy && (!IsStatusOpen || StatusTone != UiStatusTone.Error))
        {
            ShowStatus(
                _text.GetStringOrFallback("SmartTray_Failed", "Could not switch wallpaper"),
                _text.GetStringOrFallback("SmartTray_Check", "Check the media files and apply your profiles again."),
                UiStatusTone.Warning);
        }
    }

    public async Task ResetEverythingAsync(CancellationToken cancellationToken = default)
    {
        if (!CanReset)
        {
            return;
        }

        var operation = BeginOperation(
            _text.GetStringOrFallback("Stage_Resetting", "Resetting Backdrop for Codex…"),
            cancellationToken,
            WallpaperOperationStage.Resetting);
        var failures = new List<Exception>();
        OperationCanceledException? cancellationException = null;
        try
        {
            await TryStepAsync(
                async () =>
                {
                    _ = await _wallpaper
                        .RestoreOfficialAsync(operation.Token)
                        .ConfigureAwait(true);
                },
                failures).ConfigureAwait(true);
            await TryStepAsync(
                async () =>
                {
                    _ = await Settings
                        .ResetWallpaperSettingsAsync(operation.Token)
                        .ConfigureAwait(true);
                    _history.Reset(_wallpaper.Workspace);
                },
                failures).ConfigureAwait(true);
            await TryStepAsync(
                () => Settings.ResetPreferencesAsync(operation.Token),
                failures).ConfigureAwait(true);
            await TryStepAsync(
                () =>
                {
                    ResetSwitchingPreferences?.Invoke();
                    return Task.CompletedTask;
                },
                failures).ConfigureAwait(true);
            await TryStepAsync(
                () =>
                {
                    ResetGalleryPreferences?.Invoke();
                    return Task.CompletedTask;
                },
                failures).ConfigureAwait(true);
            await TryStepAsync(
                () =>
                {
                    Transitions?.Reset();
                    return Task.CompletedTask;
                },
                failures).ConfigureAwait(true);
            await TryStepAsync(
                () =>
                {
                    ResetUpdatePreferences?.Invoke();
                    return Task.CompletedTask;
                },
                failures).ConfigureAwait(true);

            operation.Token.ThrowIfCancellationRequested();
            if (ResetWorkbenchAsync is { } resetWorkbench)
            {
                await TryStepAsync(resetWorkbench, failures).ConfigureAwait(true);
            }

            try
            {
                _ = _wallpaper.DeleteOwnedShortcut();
            }
            catch (Exception exception)
            {
                failures.Add(exception);
            }

        }
        catch (OperationCanceledException exception)
        {
            cancellationException = exception;
        }
        finally
        {
            await ReconcileAfterResetAsync(failures).ConfigureAwait(true);
            if (cancellationException is not null && failures.Count == 0)
            {
                ShowError(
                    _errorMapper.Map(
                        cancellationException,
                        UserFacingOperation.General));
            }
            else if (failures.Count == 0)
            {
                ShowStatus(
                    _text.GetStringOrFallback("Status_ResetCompleteTitle", "Reset complete"),
                    _text.GetStringOrFallback(
                        "Status_ResetCompleteMessage",
                        "Settings, recent media, acknowledgement, UI preferences, and the owned shortcut were reset."),
                    UiStatusTone.Success);
            }
            else
            {
                ShowError(
                    _errorMapper.Map(
                        new AggregateException(failures),
                        UserFacingOperation.General));
            }

            EndOperation(operation);
        }
    }

    public async Task RestoreVersion1BackupAsync(
        CancellationToken cancellationToken = default)
    {
        await InitializeAsync().ConfigureAwait(true);
        if (!CanRestoreVersion1Backup)
        {
            return;
        }

        var operation = BeginOperation(
            _text.GetStringOrFallback("Stage_Saving", "Saving settings…"),
            cancellationToken,
            WallpaperOperationStage.Saving);
        try
        {
            var restored = await Settings
                .RestoreVersion1BackupAsync(operation.Token)
                .ConfigureAwait(true);
            Settings.SetPersistedSettings(restored, synchronizeEditor: false);
            Settings.ApplySavedSettingsToEditor(restored);
            _history.Reset(_wallpaper.Workspace);
            NotifyHistoryChanged();
            ShowStatus(
                _text.GetStringOrFallback("Status_BackupRestoredTitle", "Earlier backup restored"),
                _text.GetStringOrFallback(
                    "Status_BackupRestoredMessage",
                    "Settings from the protected backup are now in use. The original backup remains available."),
                UiStatusTone.Success);
        }
        catch (Exception exception)
        {
            ShowError(
                _errorMapper.Map(
                    exception,
                    UserFacingOperation.LoadWallpaperSettings));
        }
        finally
        {
            EndOperation(operation);
        }
    }

    public void ShowUnexpectedError(Exception exception) =>
        ShowError(_errorMapper.Map(exception));

    private async Task InitializeCoreAsync()
    {
        try
        {
            await Settings
                .LoadPreferencesAsync(CancellationToken.None)
                .ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            Settings.UseDefaultPreferences();
            ShowError(_errorMapper.Map(exception));
        }

        _loadingInitialProfiles = true;
        try
        {
            var wallpaperSettings = await Settings
                .InitializeWallpaperSettingsAsync(CancellationToken.None)
                .ConfigureAwait(true);
            Settings.SetPersistedSettings(
                wallpaperSettings.Settings,
                synchronizeEditor: false);
            if (wallpaperSettings.Error is not null)
            {
                ShowError(
                    _errorMapper.Map(
                        wallpaperSettings.Error,
                        UserFacingOperation.LoadWallpaperSettings));
            }

            Settings.ApplySavedSettingsToEditor(SavedDesired);
            _history.Reset(_wallpaper.Workspace);
            NotifyHistoryChanged();

            var draft = _wallpaper.Workspace.Draft;
            if (draft.Profiles.Count > 8)
            {
                // Loading a saved album may inspect hundreds of files. Build the immutable
                // projection on a worker and publish it once on the original UI context.
                var signature = GetProfileCardsTextSignature();
                var cards = await Task.Run(() => _profileProjection.CreateItems(draft, null, null, null))
                    .ConfigureAwait(true);
                if (!_isDisposed && ReferenceEquals(draft, _wallpaper.Workspace.Draft) &&
                    signature == GetProfileCardsTextSignature())
                {
                    PublishProfileCards(draft, cards, signature);
                }
            }
        }
        finally
        {
            _loadingInitialProfiles = false;
        }

        if (_isDisposed)
        {
            return;
        }

        SynchronizeProfileCards();
        await SourceLibrary
            .RefreshActivationAvailabilityAsync(CancellationToken.None)
            .ConfigureAwait(true);
        await SourceLibrary
            .RefreshReferenceAvailabilityAsync(
                Editor.SelectedMediaReference,
                CancellationToken.None)
            .ConfigureAwait(true);
        Settings.RefreshWorkspace();
        IsPaused = _wallpaper.IsPaused;
    }

    private async Task<bool> RunApplyAsync(
        RuntimeLaunchMode launchMode,
        WallpaperSourceResolution? expectedSourceResolution,
        CancellationToken cancellationToken)
    {
        var operation = BeginOperation(
            _text.GetStringOrFallback("Stage_Validating", "Validating media and Codex…"),
            cancellationToken);
        var operationToken = operation.Token;
        ShortcutNeedsRetry = false;
        try
        {
            var result = await _wallpaper
                .ApplyAsync(launchMode, expectedSourceResolution, operationToken)
                .ConfigureAwait(true);
            if (!IsCurrentOperation(operation))
            {
                return false;
            }

            IsPaused = false;
            ShortcutNeedsRetry =
                (result.Outcome == RuntimeActivationOutcome.MediaActive ||
                 result.Outcome == RuntimeActivationOutcome.Official && result.Surface.Region is not null) &&
                !result.ShortcutReady;

            if (result.Outcome == RuntimeActivationOutcome.Superseded)
            {
                ShowStatus(
                    _text.GetStringOrFallback("Status_ApplySupersededTitle", "Apply replaced"),
                    _text.GetStringOrFallback(
                        "Status_ApplySupersededMessage",
                        "A newer draft replaced this activation request."),
                    UiStatusTone.Informational);
                return false;
            }

            if (result.Outcome == RuntimeActivationOutcome.Canceled)
            {
                ShowStatus(
                    _text.GetStringOrFallback("Status_ApplyCanceledTitle", "Apply canceled"),
                    _text.GetStringOrFallback(
                        "Status_ApplyCanceledMessage",
                        "The operation stopped. The latest confirmed wallpaper state remains in use."),
                    UiStatusTone.Warning);
                return false;
            }

            if (result.Outcome is RuntimeActivationOutcome.Failed or
                RuntimeActivationOutcome.SavedButNotActivated)
            {
                if (result.Activation.Error is { } runtimeError)
                {
                    ShowError(
                        _errorMapper.Map(
                            runtimeError,
                            UserFacingOperation.ApplyWallpaper),
                        canRetryApply: true,
                        toneOverride:
                            result.Outcome ==
                                RuntimeActivationOutcome.SavedButNotActivated
                                ? UiStatusTone.Warning
                                : null);
                }
                else
                {
                    ShowStatus(
                        result.Outcome ==
                            RuntimeActivationOutcome.SavedButNotActivated
                            ? _text.GetStringOrFallback(
                                "Status_SavedNotActivatedTitle",
                                "Saved, but not activated")
                            : _text.GetStringOrFallback(
                                "Status_ActivationFailedTitle",
                                "Activation failed"),
                        _text.GetStringOrFallback(
                            "Status_ActivationFailedMessage",
                            "The saved profile could not be applied to Codex."),
                        result.Outcome ==
                            RuntimeActivationOutcome.SavedButNotActivated
                            ? UiStatusTone.Warning
                            : UiStatusTone.Error);
                }

                return false;
            }

            if (result.ActiveSnapshot is not null)
            {
                Settings.SetActive(result.ActiveSnapshot);
            }

            if (result.Surface.Region is not null)
            {
                ShowRegionStatus(result.Surface, result.ShortcutReady);
                return true;
            }

            if (result.Outcome == RuntimeActivationOutcome.Official)
            {
                ShowStatus(
                    _text.GetStringOrFallback("Status_OfficialActiveTitle", "Official background active"),
                    _text.GetStringOrFallback(
                        "Status_OfficialActiveMessage",
                        "The profile was saved without a wallpaper, and Codex is using its official background."),
                    UiStatusTone.Success);
                return true;
            }

            var capabilities = CompatibilityCapabilities;
            var presentationDegraded =
                capabilities is not null &&
                (!capabilities.GlassStyle.IsAvailable ||
                 !capabilities.AdvancedSurfaces.IsAvailable);
            if (result.ShortcutReady && presentationDegraded)
            {
                ShowStatus(
                    _text.GetStringOrFallback("Status_AppliedDegradedTitle", "Wallpaper active with reduced effects"),
                    _text.GetStringOrFallback(
                        "Status_AppliedDegradedMessage",
                        "Some optional effects are unavailable, but the wallpaper is active. Export a diagnostic report if you need help troubleshooting."),
                    UiStatusTone.Warning);
            }
            else if (result.ShortcutReady)
            {
                ShowStatus(
                    _text.GetStringOrFallback("Status_AppliedTitle", "Wallpaper is active"),
                    _text.GetStringOrFallback(
                        "Status_AppliedMessage",
                        "Codex is using the saved wallpaper and the enhanced desktop shortcut is ready."),
                    UiStatusTone.Success);
            }
            else
            {
                ShowStatus(
                    _text.GetStringOrFallback("Status_AppliedShortcutFailedTitle", "Wallpaper active"),
                    _text.GetStringOrFallback(
                        "Status_AppliedShortcutFailedMessage",
                        "The wallpaper is active, but the desktop shortcut could not be updated. You can retry it."),
                    UiStatusTone.Warning);
            }

            return true;
        }
        catch (OperationCanceledException) when (operationToken.IsCancellationRequested)
        {
            if (IsCurrentOperation(operation))
            {
                ShowStatus(
                    _text.GetStringOrFallback("Status_ApplyCanceledTitle", "Apply canceled"),
                    _text.GetStringOrFallback(
                        "Status_ApplyCanceledAfterCleanupMessage",
                        "The operation stopped without applying a new wallpaper."),
                    UiStatusTone.Warning);
            }

            return false;
        }
        catch (Exception exception)
        {
            if (IsCurrentOperation(operation))
            {
                Settings.RefreshWorkspace();
                IsPaused = _wallpaper.IsPaused;
                ShowError(
                    _errorMapper.Map(
                        exception,
                        UserFacingOperation.ApplyWallpaper),
                    canRetryApply: true);
            }

            return false;
        }
        finally
        {
            if (IsCurrentOperation(operation))
            {
                Settings.RefreshWorkspace();
                IsPaused = _wallpaper.IsPaused;
            }
            EndOperation(operation);
        }
    }

    private async Task TogglePauseAsync()
    {
        if (!CanTogglePause())
        {
            return;
        }

        var operation = BeginOperation(
            _text.GetStringOrFallback("Stage_Updating", "Updating playback…"),
            CancellationToken.None,
            WallpaperOperationStage.Updating);
        try
        {
            var pause = !IsPaused;
            await _wallpaper
                .SetPausedAsync(pause, operation.Token)
                .ConfigureAwait(true);
            Settings.RefreshWorkspace();
            IsPaused = _wallpaper.IsActive && _wallpaper.IsPaused;
            ShowStatus(
                IsPaused
                    ? _text.GetStringOrFallback("Status_PausedTitle", "Wallpaper paused")
                    : _text.GetStringOrFallback("Status_ResumedTitle", "Wallpaper resumed"),
                IsPaused
                    ? _text.GetStringOrFallback(
                        "Status_PausedMessage",
                        "The wallpaper is holding its last frame in Codex and the preview.")
                    : _text.GetStringOrFallback(
                        "Status_ResumedMessage",
                        "The wallpaper is playing in Codex and the preview."),
                UiStatusTone.Success);
        }
        catch (Exception exception)
        {
            Settings.RefreshWorkspace();
            IsPaused = _wallpaper.IsActive && _wallpaper.IsPaused;
            ShowError(_errorMapper.Map(exception, UserFacingOperation.ApplyWallpaper));
        }
        finally
        {
            EndOperation(operation);
        }
    }

    public async Task DisableAsync()
    {
        if (!CanDisable())
        {
            return;
        }

        var operation = BeginOperation(
            _text.GetStringOrFallback("Stage_Restoring", "Restoring the official Codex background…"),
            CancellationToken.None,
            WallpaperOperationStage.Restoring);
        try
        {
            var result = await _wallpaper
                .RestoreOfficialAsync(operation.Token)
                .ConfigureAwait(true);
            if (result.Surface.Kind != WallpaperRuntimeSurfaceKind.Official)
            {
                Settings.RefreshWorkspace();
                IsPaused = _wallpaper.IsPaused;
                var mappedError = result.Error is { } runtimeError
                    ? _errorMapper.Map(
                        runtimeError,
                        UserFacingOperation.RestoreWallpaper)
                    : _errorMapper.Map(
                        new InvalidOperationException(
                            "The restore operation returned without the official surface."),
                        UserFacingOperation.RestoreWallpaper);
                ShowError(
                    mappedError with
                    {
                        Title = _text.GetStringOrFallback(
                            "Status_RestoreFailedTitle",
                            "Official background could not be restored"),
                    });
                return;
            }

            Settings.RefreshWorkspace();
            IsPaused = false;
            ShowStatus(
                _text.GetStringOrFallback("Status_RestoredTitle", "Official background restored"),
                _text.GetStringOrFallback(
                    "Status_RestoredMessage",
                    "Saved wallpaper settings remain available for the next launch."),
                UiStatusTone.Success);
        }
        catch (Exception exception)
        {
            Settings.RefreshWorkspace();
            IsPaused = _wallpaper.IsPaused;
            ShowError(_errorMapper.Map(exception, UserFacingOperation.RestoreWallpaper));
        }
        finally
        {
            EndOperation(operation);
        }
    }

    private async Task RetryShortcutAsync()
    {
        if (!CanRetryShortcut())
        {
            return;
        }

        try
        {
            _ = _wallpaper.CreateOrUpdateShortcut();
            ShortcutNeedsRetry = false;
            ShowStatus(
                _text.GetStringOrFallback("Status_ShortcutReadyTitle", "Shortcut ready"),
                _text.GetStringOrFallback(
                    "Status_ShortcutReadyMessage",
                    "The enhanced desktop shortcut was created or updated."),
                UiStatusTone.Success);
        }
        catch (Exception exception)
        {
            ShortcutNeedsRetry = true;
            ShowError(_errorMapper.Map(exception, UserFacingOperation.CreateShortcut));
        }

        await Task.CompletedTask;
    }

    private void Wallpaper_StatusChanged(
        object? sender,
        WallpaperRuntimeStatusChangedEventArgs eventArgs)
    {
        if (eventArgs.Revision is { } revision &&
            revision < _wallpaper.Workspace.LatestRevision)
        {
            return;
        }

        void Update()
        {
            if (_isDisposed)
            {
                return;
            }

            // A newer Apply can be submitted after the producer-side check but
            // before this callback reaches the UI dispatcher.
            if (eventArgs.Revision is { } dispatchedRevision &&
                dispatchedRevision < _wallpaper.Workspace.LatestRevision)
            {
                return;
            }

            RuntimePhase = eventArgs.Phase;
            var stage = eventArgs.Phase switch
            {
                WallpaperRuntimePhase.Validating =>
                    _text.GetStringOrFallback("Stage_Validating", "Validating media and Codex…"),
                WallpaperRuntimePhase.LaunchingCodex =>
                    _text.GetStringOrFallback("Stage_Launching", "Launching Codex securely…"),
                WallpaperRuntimePhase.DiscoveringEndpoint =>
                    _text.GetStringOrFallback("Stage_Discovering", "Finding the Codex window…"),
                WallpaperRuntimePhase.Applying =>
                    _text.GetStringOrFallback("Stage_Applying", "Applying wallpaper and glass effects…"),
                WallpaperRuntimePhase.Stopping =>
                    _text.GetStringOrFallback("Stage_Restoring", "Restoring the official Codex background…"),
                _ => string.Empty,
            };
            if (!string.IsNullOrEmpty(stage))
            {
                OperationStage = stage;
            }

            AdvanceOperation(eventArgs.Phase);

            switch (eventArgs.Phase)
            {
                case WallpaperRuntimePhase.Active:
                    Settings.RefreshWorkspace();
                    IsPaused = false;
                    if (!IsBusy && IsStatusOpen && string.Equals(
                            StatusTitle,
                            _text.GetStringOrFallback("Status_RuntimeStoppedTitle", "Wallpaper connection stopped"),
                            StringComparison.Ordinal))
                    {
                        // An update can recover without a foreground Apply to clear this banner.
                        IsStatusOpen = false;
                    }

                    break;
                case WallpaperRuntimePhase.Paused:
                    Settings.RefreshWorkspace();
                    IsPaused = true;
                    break;
                case WallpaperRuntimePhase.Idle:
                    Settings.RefreshWorkspace();
                    IsPaused = false;
                    break;
                case WallpaperRuntimePhase.Faulted:
                    Settings.RefreshWorkspace();
                    IsPaused = _wallpaper.IsActive && _wallpaper.IsPaused;
                    if (!IsBusy ||
                        OperationProgress.Stage == WallpaperOperationStage.Saving)
                    {
                        ShowStatus(
                            _text.GetStringOrFallback("Status_RuntimeStoppedTitle", "Wallpaper connection stopped"),
                            _text.GetStringOrFallback(
                                "Status_RuntimeStoppedMessage",
                                "The wallpaper connection ended. Backdrop tried to restore the official background."),
                            UiStatusTone.Error);
                    }

                    break;
            }
        }

        if (_uiContext is null || ReferenceEquals(SynchronizationContext.Current, _uiContext))
        {
            Update();
        }
        else
        {
            _uiContext.Post(_ => Update(), null);
        }
    }

    private void Settings_PropertyChanged(
        object? sender,
        PropertyChangedEventArgs eventArgs)
    {
        OnPropertyChanged(eventArgs.PropertyName);
        if (eventArgs.PropertyName is
            nameof(SettingsManagementViewModel.ConfigurationState))
        {
            if (OperationProgress.Stage != WallpaperOperationStage.Resetting && !HasProtectedSettings)
            {
                _history.Observe(_wallpaper.Workspace);
            }

            SynchronizeProfileCards();
            SynchronizeRegionStatus();

            OnPropertyChanged(nameof(ApplyButtonText));
            OnPropertyChanged(nameof(WorkspaceStatusText));
            OnPropertyChanged(nameof(FooterStatusText));
            OnPropertyChanged(nameof(CanSubmitApply));
            OnPropertyChanged(nameof(CanClearSelectedMedia));
            NotifyCommandStateChanged();
        }

        if (eventArgs.PropertyName is nameof(SettingsManagementViewModel.HasProtectedSettings))
        {
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(CanEditDraft));
            OnPropertyChanged(nameof(CanSubmitApply));
            OnPropertyChanged(nameof(CanClearSelectedMedia));
            Editor.SetEditingEnabled(CanEdit);
            NotifyCommandStateChanged();
        }

        if (eventArgs.PropertyName is
            nameof(SettingsManagementViewModel.HasProtectedSettings) or
            nameof(SettingsManagementViewModel.HasVersion1Backup))
        {
            OnPropertyChanged(nameof(CanRestoreVersion1Backup));
        }
    }

    private void Recents_CollectionChanged(
        object? sender,
        NotifyCollectionChangedEventArgs eventArgs)
    {
        _ = sender;
        _ = eventArgs;
        ClearRecentsCommand.NotifyCanExecuteChanged();
        RemoveRecentCommand.NotifyCanExecuteChanged();
    }

    private void SourceLibrary_PropertyChanged(
        object? sender,
        PropertyChangedEventArgs eventArgs)
    {
        _ = sender;
        if (eventArgs.PropertyName is
            nameof(WallpaperSourceLibraryViewModel.DynamicCapability) or
            nameof(WallpaperSourceLibraryViewModel.Items) or
            nameof(WallpaperSourceLibraryViewModel.ResolvedReferenceAvailability))
        {
            OnPropertyChanged(nameof(CanSubmitApply));
            NotifyCommandStateChanged();
        }

        if (eventArgs.PropertyName !=
            nameof(WallpaperSourceLibraryViewModel.HasDiscoveryFailures))
        {
            return;
        }

        void Update()
        {
            var failureTitle = _text.GetStringOrFallback(
                "Status_SourceDiscoveryFailedTitle",
                "Some sources are unavailable");
            var failureMessage = _text.GetStringOrFallback(
                "Status_SourceDiscoveryFailedMessage",
                "Other sources are still available. Open Sources and retry the ones that did not load.");
            if (SourceLibrary.HasDiscoveryFailures)
            {
                var canReplaceCurrentStatus =
                    !IsBusy &&
                    (!IsStatusOpen ||
                     StatusTone is UiStatusTone.Informational or UiStatusTone.Success ||
                     IsCurrentSourceDiscoveryStatus(failureTitle, failureMessage));
                _sourceDiscoveryStatusActive = true;
                if (canReplaceCurrentStatus)
                {
                    ShowStatus(
                        failureTitle,
                        failureMessage,
                        UiStatusTone.Warning);
                }

                return;
            }

            if (!_sourceDiscoveryStatusActive)
            {
                return;
            }

            _sourceDiscoveryStatusActive = false;
            if (IsCurrentSourceDiscoveryStatus(failureTitle, failureMessage))
            {
                IsStatusOpen = false;
            }
        }

        if (_uiContext is null || ReferenceEquals(SynchronizationContext.Current, _uiContext))
        {
            Update();
        }
        else
        {
            _uiContext.Post(_ => Update(), null);
        }
    }

    private bool IsCurrentSourceDiscoveryStatus(string title, string message) =>
        IsStatusOpen &&
        string.Equals(StatusTitle, title, StringComparison.Ordinal) &&
        string.Equals(StatusMessage, message, StringComparison.Ordinal);

    private void SynchronizeProfileCards()
    {
        if (_loadingInitialProfiles)
        {
            return;
        }

        // A command may have already published the workspace before it returns. Always
        // follow the editor's Global selection, even when editing another card's name.
        if (!ProfileCardsMatchDraft(_wallpaper.Workspace.Draft))
        {
            RefreshProfileCards();
        }
        else if (_profileCardsGlobalProfileId != _wallpaper.Workspace.Draft.RegionBindings[SemanticRegion.Global])
        {
            _profileCardsGlobalProfileId = _wallpaper.Workspace.Draft.RegionBindings[SemanticRegion.Global];
            _isSynchronizingProfileSelection = true;
            try
            {
                SelectedProfileCard = ProfileCards.First(card => card.ProfileId == _profileCardsGlobalProfileId);
            }
            finally
            {
                _isSynchronizingProfileSelection = false;
            }

            Regions.Refresh(ProfileCards);
        }
        else
        {
            Regions.Refresh();
        }
    }

    private void RefreshProfileCards(
        bool refreshSelectedFile = false,
        IReadOnlySet<string>? invalidatedPaths = null,
        bool invalidateAll = false)
    {
        var draft = _wallpaper.Workspace.Draft;
        var selectedId = draft.RegionBindings[SemanticRegion.Global];
        var signature = GetProfileCardsTextSignature();
        var reusable = !invalidateAll && _profileCardsTextSignature == signature ? ProfileCards : null;
        var cards = _profileProjection.CreateItems(draft, reusable, invalidatedPaths, _validatedGalleryPaths);
        if (refreshSelectedFile && cards.FirstOrDefault(card => card.ProfileId == selectedId) is
            { PreviewPath: { } path } selected)
        {
            Editor.RefreshSelectedFile(path, selected.IsMissing);
        }

        PublishProfileCards(draft, cards, signature);
    }

    private void PublishProfileCards(
        SettingsV3 draft,
        IReadOnlyList<WallpaperProfileCardItem> cards,
        string signature)
    {
        var selectedId = draft.RegionBindings[SemanticRegion.Global];
        _isSynchronizingProfileSelection = true;
        try
        {
            _profileCards.ReplaceAll(cards);

            SelectedProfileCard =
                ProfileCards.FirstOrDefault(card => card.ProfileId == selectedId) ??
                ProfileCards.FirstOrDefault();
        }
        finally
        {
            _isSynchronizingProfileSelection = false;
        }

        _profileCardsGlobalProfileId = selectedId;
        _profileCardsCatalog = draft.MediaCatalog;
        _profileCardsTextSignature = signature;
        Regions.Refresh(cards);
        UpdateMissingProfileMediaProbe(cards);
        DeleteProfileCommand.NotifyCanExecuteChanged();
    }

    private bool ProfileCardsMatchDraft(SettingsV3 draft)
    {
        var profiles = draft.Profiles;
        if (ProfileCards.Count != profiles.Count ||
            !string.Equals(
                _profileCardsTextSignature,
                GetProfileCardsTextSignature(),
                StringComparison.Ordinal))
        {
            return false;
        }

        // On composition-only edits the immutable entries are identical. Avoid
        // allocating a dictionary and validating a copy of every card's media.
        var changedCatalog = ReferenceEquals(_profileCardsCatalog, draft.MediaCatalog) ||
            _profileCardsCatalog.SequenceEqual(draft.MediaCatalog)
            ? null
            : draft.MediaCatalog.ToDictionary(media => media.MediaId);
        for (var index = 0; index < profiles.Count; index++)
        {
            var profile = profiles[index];
            var card = ProfileCards[index];
            if (card.ProfileId != profile.ProfileId ||
                !string.Equals(card.Name, profile.Name, StringComparison.Ordinal) ||
                card.MediaId != profile.MediaId)
            {
                return false;
            }

            if (changedCatalog is not null && profile.MediaId is { } mediaId &&
                (!changedCatalog.TryGetValue(mediaId, out var media) || !Equals(card.ReferenceSnapshot, media)))
            {
                return false;
            }
        }

        _profileCardsCatalog = draft.MediaCatalog;
        return true;
    }

    private string GetProfileCardsTextSignature() =>
        string.Join(
            '\u001F',
            CultureInfo.CurrentCulture.Name,
            CultureInfo.CurrentUICulture.Name,
            _text.GetString("Profile_DefaultName"),
            _text.GetString("Profile_Official"),
            _text.GetString("Profile_MediaMissing"),
            _text.GetString("Media_Image"),
            _text.GetString("Media_Video"),
            _text.GetString("Profile_Media"),
            _text.GetString("Profile_AutomationName"),
            _text.GetString("Profile_ActionsAutomationName"));

    private void UpdateMissingProfileMediaProbe(
        IReadOnlyList<WallpaperProfileCardItem> cards)
    {
        var missingMedia = cards
            .Where(
                card => card.IsMissing &&
                    card.MediaReference is { SourceKind: MediaSourceKind.LocalFile })
            .Select(card => card.MediaReference!)
            .GroupBy(
                reference => reference.SourceIdentifier,
                StringComparer.OrdinalIgnoreCase)
            .Take(256)
            .ToDictionary(
                group => group.Key,
                group => group.First(),
                StringComparer.OrdinalIgnoreCase);

        lock (_profileMediaInvalidationLock)
        {
            if (_isDisposed)
            {
                return;
            }

            var changed =
                _missingProfileMedia.Count != missingMedia.Count ||
                missingMedia.Any(
                    entry => !_missingProfileMedia.TryGetValue(entry.Key, out var current) ||
                        !Equals(current, entry.Value));
            _missingProfileMedia.Clear();
            foreach (var entry in missingMedia)
            {
                _missingProfileMedia.Add(entry.Key, entry.Value);
            }

            if (_missingProfileMedia.Count == 0)
            {
                _missingProfileMediaProbeFailureCount = 0;
                _missingProfileMediaProbeScheduled = false;
                _missingProfileMediaProbeTimer?.Change(
                    Timeout.InfiniteTimeSpan,
                    Timeout.InfiniteTimeSpan);
                return;
            }

            if (changed)
            {
                _missingProfileMediaProbeFailureCount = 0;
            }

            ScheduleMissingProfileMediaProbeLocked();
        }
    }

    private void ScheduleMissingProfileMediaProbeLocked()
    {
        if (_isDisposed ||
            _missingProfileMedia.Count == 0 ||
            _missingProfileMediaProbeScheduled ||
            _missingProfileMediaProbeRunning)
        {
            return;
        }

        _missingProfileMediaProbeTimer ??= new Timer(
            static state => ((MainWindowViewModel)state!).ProbeMissingProfileMediaSafely(),
            this,
            Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan);
        var delayMilliseconds = Math.Min(
            1_000L << Math.Min(_missingProfileMediaProbeFailureCount, 6),
            60_000L);
        _missingProfileMediaProbeScheduled = true;
        _missingProfileMediaProbeTimer.Change(
            TimeSpan.FromMilliseconds(delayMilliseconds),
            Timeout.InfiniteTimeSpan);
    }

    private void ProbeMissingProfileMediaSafely()
    {
        try
        {
            ProbeMissingProfileMedia();
        }
        catch (Exception exception) when (
            exception is not OutOfMemoryException and not AccessViolationException)
        {
            // An availability provider is an optional background signal. A provider defect must
            // not escape a ThreadPool timer callback and terminate the process; the next bounded
            // backoff probe remains scheduled by ProbeMissingProfileMedia's finally block.
        }
    }

    private void ProbeMissingProfileMedia()
    {
        KeyValuePair<string, MediaReference>[] candidates;
        lock (_profileMediaInvalidationLock)
        {
            _missingProfileMediaProbeScheduled = false;
            if (_isDisposed || _missingProfileMedia.Count == 0)
            {
                return;
            }

            _missingProfileMediaProbeRunning = true;
            candidates = [.. _missingProfileMedia];
        }

        var available = new List<KeyValuePair<string, MediaReference>>();
        try
        {
            foreach (var candidate in candidates)
            {
                if (IsProfileMediaAvailable(candidate.Value))
                {
                    available.Add(candidate);
                }
            }
        }
        finally
        {
            lock (_profileMediaInvalidationLock)
            {
                _missingProfileMediaProbeRunning = false;
                if (!_isDisposed)
                {
                    foreach (var candidate in available)
                    {
                        if (_missingProfileMedia.TryGetValue(candidate.Key, out var current) &&
                            Equals(current, candidate.Value))
                        {
                            _missingProfileMedia.Remove(candidate.Key);
                        }
                    }

                    _missingProfileMediaProbeFailureCount = available.Count == 0
                        ? Math.Min(_missingProfileMediaProbeFailureCount + 1, 6)
                        : 0;
                    ScheduleMissingProfileMediaProbeLocked();
                }
            }
        }

        foreach (var candidate in available)
        {
            MediaThumbnailInvalidationHub.InvalidateSource(candidate.Key);
        }
    }

    private bool IsProfileMediaAvailable(MediaReference reference)
    {
        try
        {
            return _previewMedia.IsAvailable(reference);
        }
        catch (Exception exception) when (
            exception is not OutOfMemoryException and not AccessViolationException)
        {
            // IsAvailable is a non-throwing advisory boundary. Treat an unexpected provider fault
            // as unavailable here; foreground acquisition still reports its typed error normally.
            return false;
        }
    }

    internal void NotifyProfileMediaChanged(string path)
    {
        path = Path.GetFullPath(path);
        if (IsProfileMediaPath(path) ||
            Settings.Recents.Any(item => string.Equals(path, item.Path, StringComparison.OrdinalIgnoreCase)))
        {
            MediaThumbnailInvalidationHub.InvalidateSource(path);
        }
    }

    private void MediaThumbnail_SourceInvalidated(
        object? sender,
        MediaThumbnailSourceInvalidatedEventArgs eventArgs)
    {
        _ = sender;
        lock (_profileMediaInvalidationLock)
        {
            if (_isDisposed)
            {
                return;
            }

            if (!_refreshAllProfileCardsForMediaInvalidation &&
                _pendingProfileMediaInvalidations.Count <
                    MaximumPendingProfileMediaInvalidations)
            {
                _pendingProfileMediaInvalidations.Add(eventArgs.Path);
            }
            else
            {
                _refreshAllProfileCardsForMediaInvalidation = true;
                _pendingProfileMediaInvalidations.Clear();
            }

            _profileMediaInvalidationTimer ??= new Timer(
                _ => DispatchPendingProfileCardRefreshSafely(),
                state: null,
                Timeout.InfiniteTimeSpan,
                Timeout.InfiniteTimeSpan);
            _ = _profileMediaInvalidationTimer.Change(
                TimeSpan.FromMilliseconds(150),
                Timeout.InfiniteTimeSpan);
        }
    }

    private void DispatchPendingProfileCardRefreshSafely()
    {
        try
        {
            DispatchPendingProfileCardRefresh();
        }
        catch (Exception exception) when (
            exception is not OutOfMemoryException and not AccessViolationException)
        {
            // A change notification is advisory. Never let a provider, projection, or dispatch
            // failure escape a ThreadPool timer callback and terminate the process.
        }
    }

    private void DispatchPendingProfileCardRefresh()
    {
        string[] invalidatedPaths;
        bool refreshAll;
        lock (_profileMediaInvalidationLock)
        {
            if (_isDisposed ||
                (!_refreshAllProfileCardsForMediaInvalidation &&
                    _pendingProfileMediaInvalidations.Count == 0))
            {
                return;
            }

            invalidatedPaths = [.. _pendingProfileMediaInvalidations];
            _pendingProfileMediaInvalidations.Clear();
            refreshAll = _refreshAllProfileCardsForMediaInvalidation;
            _refreshAllProfileCardsForMediaInvalidation = false;
        }

        void Refresh()
        {
            try
            {
                if (_isDisposed)
                {
                    return;
                }

                var paths = refreshAll ? null : invalidatedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (paths is null || ProfileCards.Any(card => card.PreviewPath is { } path && paths.Contains(path)))
                {
                    var selectedChanged = Editor.SelectedMediaPath is { } selected &&
                        (paths is null || paths.Contains(selected));
                    RefreshProfileCards(selectedChanged, paths, refreshAll);
                }

                Settings.RefreshRecentAvailability(paths);
            }
            catch (Exception exception) when (
                exception is not OutOfMemoryException and not AccessViolationException)
            {
                // The UI synchronization context runs after the timer callback returns, so guard
                // the posted action independently as well.
            }
        }

        if (_uiContext is null || ReferenceEquals(SynchronizationContext.Current, _uiContext))
        {
            Refresh();
        }
        else
        {
            _uiContext.Post(_ => Refresh(), null);
        }
    }

    private sealed class ProfileCardCollection : ObservableCollection<WallpaperProfileCardItem>
    {
        public void ReplaceAll(IReadOnlyList<WallpaperProfileCardItem> items)
        {
            // Publish one complete list to the rail and page pickers. In particular,
            // never expose an intermediate empty collection while importing a folder.
            CheckReentrancy();
            Items.Clear();
            foreach (var item in items)
            {
                Items.Add(item);
            }

            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }

    private bool IsProfileMediaPath(string path)
    {
        var draft = _wallpaper.Workspace.Draft;
        var referencedMediaIds = draft.Profiles
            .Where(profile => profile.MediaId is not null)
            .Select(profile => profile.MediaId!.Value)
            .ToHashSet();
        return draft.MediaCatalog.Any(
            media => referencedMediaIds.Contains(media.MediaId) &&
                media.SourceKind == MediaSourceKind.LocalFile &&
                string.Equals(
                    media.SourceIdentifier,
                    path,
                    StringComparison.OrdinalIgnoreCase));
    }

    // Two authorized applies can resume from the same prompt together. The owner
    // keeps its linked source until its own work completes, even after replacement.
    private CancellationTokenSource BeginOperation(
        string stage,
        CancellationToken cancellationToken,
        WallpaperOperationStage operationStage = WallpaperOperationStage.Validating)
    {
        var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_operationGate)
        {
            _operationCancellation = operation;
            IsStatusOpen = false;
            OperationStage = stage;
            OperationProgress = WallpaperOperationProgress.Begin(operationStage);
        }
        return operation;
    }

    private bool IsCurrentOperation(CancellationTokenSource operation) =>
        ReferenceEquals(Volatile.Read(ref _operationCancellation), operation);

    private void AdvanceOperation(WallpaperRuntimePhase phase)
    {
        var nextStage = phase switch
        {
            WallpaperRuntimePhase.LaunchingCodex => WallpaperOperationStage.Launching,
            WallpaperRuntimePhase.DiscoveringEndpoint => WallpaperOperationStage.Discovering,
            WallpaperRuntimePhase.Applying => WallpaperOperationStage.Applying,
            WallpaperRuntimePhase.Stopping => WallpaperOperationStage.Restoring,
            _ => WallpaperOperationStage.Idle,
        };
        if (!OperationProgress.IsBusy ||
            nextStage is WallpaperOperationStage.Idle ||
            nextStage <= OperationProgress.Stage)
        {
            return;
        }

        OperationProgress = OperationProgress.AdvanceTo(nextStage);
    }

    private void EndOperation(CancellationTokenSource operation)
    {
        using (operation)
        {
            lock (_operationGate)
            {
                if (IsCurrentOperation(operation))
                {
                    _operationCancellation = null;
                    OperationProgress = OperationProgress.Complete();
                    OperationStage = string.Empty;
                }
            }
        }
    }

    private void CancelCurrentOperation()
    {
        var operation = Volatile.Read(ref _operationCancellation);
        if (operation is null)
        {
            return;
        }

        try
        {
            OperationProgress = OperationProgress.RequestCancellation();
            if (IsCurrentOperation(operation) && OperationProgress.Stage != WallpaperOperationStage.Saving)
            {
                _wallpaper.CancelLatestApply();
            }

            operation.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The operation completed while the cancel input was being delivered.
        }
    }

    private bool CanTogglePause() => !IsBusy && HasPausableWallpaper;

    public bool HasPausableWallpaper =>
        IsActive &&
        ActiveSnapshot is { } active &&
        _wallpaper.Workspace.RuntimeSurface.MediaId is { } mediaId &&
        active.FindMedia(mediaId) is { } media &&
        (media.LastKnownKind == MediaKind.Video ||
         media.LastKnownContentKind is
             WallpaperContentKind.Scene or WallpaperContentKind.Web);

    private static bool IsSelectableReference(MediaReference reference) =>
        reference.LastKnownKind is MediaKind.Image or MediaKind.Video ||
        ((reference.SourceKind is
             MediaSourceKind.WallpaperEngineLocalProject or
             MediaSourceKind.WallpaperEngineWorkshopProject) &&
         reference.LastKnownKind == MediaKind.None &&
         reference.LastKnownContentKind is
             WallpaperContentKind.Scene or WallpaperContentKind.Web);

    private bool CanDisable() =>
        OperationProgress.Stage is not (WallpaperOperationStage.Resetting or WallpaperOperationStage.Saving) &&
        (_wallpaper.Workspace.RuntimeSurface.Region is not null ||
         _wallpaper.Workspace.RuntimeSurface.Kind !=
             WallpaperRuntimeSurfaceKind.Official ||
         OperationProgress.Stage is
             WallpaperOperationStage.Validating or
             WallpaperOperationStage.Launching or
             WallpaperOperationStage.Discovering or
             WallpaperOperationStage.Applying);

    private bool CanRetryShortcut() => !IsBusy && ShortcutNeedsRetry;

    private void NotifyCommandStateChanged()
    {
        NotifyHistoryChanged();
        OnPropertyChanged(nameof(CanUseProfileBackup));
        OnPropertyChanged(nameof(HasPausableWallpaper));
        SaveDraftCommand.NotifyCanExecuteChanged();
        TogglePauseCommand.NotifyCanExecuteChanged();
        DisableCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        RetryShortcutCommand.NotifyCanExecuteChanged();
        ClearRecentsCommand.NotifyCanExecuteChanged();
        RemoveRecentCommand.NotifyCanExecuteChanged();
        CreateProfileCommand.NotifyCanExecuteChanged();
        DuplicateProfileCommand.NotifyCanExecuteChanged();
        RenameProfileCommand.NotifyCanExecuteChanged();
        DeleteProfileCommand.NotifyCanExecuteChanged();
    }

    private void ShowError(
        UserFacingError error,
        bool canRetryApply = false,
        UiStatusTone? toneOverride = null)
    {
        ShowStatus(
            error.Title,
            string.IsNullOrWhiteSpace(error.Recovery)
                ? error.Message
                : $"{error.Message} {error.Recovery}",
            toneOverride ?? (error.Code == UserFacingErrorCode.OperationCanceled
                ? UiStatusTone.Warning
                : UiStatusTone.Error));
        CanRetryStatusApply = canRetryApply && error.CanRetry;
        HasStatusDetails = true;
    }

    private string DescribeRegionFallback(WallpaperRuntimeSurface surface) =>
        surface.MediaId is null
            ? _text.GetStringOrFallback("Region_FallbackOfficial", "Media unavailable · Official background")
            : _text.GetStringOrFallback("Region_FallbackGlobal", "Media unavailable · Using global profile");

    private void SynchronizeRegionStatus()
    {
        var previous = _lastRegionSurface;
        var surface = ConfigurationState.Surface;
        _lastRegionSurface = surface.Region is null ? null : surface;
        if (IsBusy || surface.Region is not { } region ||
            (IsStatusOpen && !_showingRegionStatus && StatusTone is UiStatusTone.Warning or UiStatusTone.Error) ||
            (previous?.Region == region && previous.MediaId.HasValue == surface.MediaId.HasValue))
        {
            return;
        }

        // A successful Apply should give way to the live footer on the next page.
        // A dismissed fallback must not reappear on every editor change or heartbeat.
        if (region.MediaUnavailable ||
            (_showingRegionStatus && (OnlyGlobalAvailable || ShortcutNeedsRetry)))
        {
            ShowRegionStatus(surface, !ShortcutNeedsRetry);
        }
        else if (_showingRegionStatus)
        {
            IsStatusOpen = false;
        }
    }

    private void ShowRegionStatus(WallpaperRuntimeSurface surface, bool shortcutReady)
    {
        var globalOnly = OnlyGlobalAvailable;
        var unavailable = surface.Region is { MediaUnavailable: true };
        var title = unavailable
            ? DescribeRegionFallback(surface)
            : globalOnly
                ? RegionUnavailableTitle
                : _text.GetStringOrFallback("Region_ActiveTitle", "Page switching enabled");
        var message = unavailable
            ? _text.GetStringOrFallback("Region_FallbackHelp", "Check the media and apply again. Applying also saves any draft edits.")
            : globalOnly
                ? _text.GetStringOrFallback("Region_UnavailableMessage", "Using the global profile. Apply again when the Codex workspace is visible.")
                : _text.GetStringOrFallback("Region_ActiveMessage", "Other pages use the global profile. Restore the official background to stop switching.");
        if (!shortcutReady)
        {
            message += " " + _text.GetStringOrFallback("Region_ShortcutFailed", "The desktop shortcut could not be updated. You can retry it.");
        }

        var warning = globalOnly || unavailable || !shortcutReady;
        ShowStatus(title, message, warning ? UiStatusTone.Warning : UiStatusTone.Success, regionStatus: true);
    }

    private void ShowStatus(string title, string message, UiStatusTone tone, bool regionStatus = false)
    {
        _showingRegionStatus = regionStatus;
        CanRetryStatusApply = false;
        HasStatusDetails = false;
        StatusTitle = title;
        StatusMessage = message;
        StatusTone = tone;
        IsStatusOpen = true;
        _ = Interlocked.Increment(ref _statusAnnouncementVersion);
        OnPropertyChanged(nameof(StatusAnnouncementVersion));
    }

    private void Wallpaper_CapabilitiesChanged(
        object? sender,
        WallpaperInjectionCapabilitiesChangedEventArgs eventArgs)
    {
        _ = RefreshDynamicCapabilityAfterRuntimeChangeAsync();

        void Update()
        {
            OnPropertyChanged(nameof(CompatibilityCapabilities));
            OnPropertyChanged(nameof(WallpaperCompatibility));
            OnPropertyChanged(nameof(WorkspaceStatusText));
            OnPropertyChanged(nameof(FooterStatusText));
            if (IsActive && eventArgs.Previous.Regions.IsAvailable && OnlyGlobalAvailable &&
                _wallpaper.Workspace.RuntimeSurface is { Region: not null } surface)
            {
                ShowRegionStatus(surface, !ShortcutNeedsRetry);
                return;
            }

            var visualCapabilityDropped =
                (eventArgs.Previous.GlassStyle.IsAvailable &&
                 !eventArgs.Current.GlassStyle.IsAvailable) ||
                (eventArgs.Previous.AdvancedSurfaces.IsAvailable &&
                 !eventArgs.Current.AdvancedSurfaces.IsAvailable);
            if (IsActive && visualCapabilityDropped)
            {
                ShowStatus(
                    _text.GetStringOrFallback("Status_AppliedDegradedTitle", "Wallpaper active with reduced effects"),
                    _text.GetStringOrFallback(
                        "Status_AppliedDegradedMessage",
                        "Some optional effects are unavailable, but the wallpaper is active. Export a diagnostic report if you need help troubleshooting."),
                    UiStatusTone.Warning);
            }
        }

        if (_uiContext is null ||
            ReferenceEquals(SynchronizationContext.Current, _uiContext))
        {
            Update();
        }
        else
        {
            _uiContext.Post(_ => Update(), null);
        }
    }

    private async Task RefreshDynamicCapabilityAfterRuntimeChangeAsync()
    {
        try
        {
            await SourceLibrary
                .RefreshActivationAvailabilityAsync()
                .ConfigureAwait(true);
        }
        catch (ObjectDisposedException)
        {
            // A queued runtime event can outlive the closing source library.
        }
        catch (OperationCanceledException)
        {
            // A newer refresh owns the current capability snapshot.
        }
    }

    private void QueueReferenceAvailabilityRefresh(MediaReference? reference) =>
        _ = RefreshReferenceAvailabilityAfterSelectionAsync(reference);

    private async Task RefreshReferenceAvailabilityAfterSelectionAsync(
        MediaReference? reference)
    {
        try
        {
            await SourceLibrary
                .RefreshReferenceAvailabilityAsync(reference)
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // A newer profile or recent-media selection owns the latest reference check.
        }
        catch (ObjectDisposedException)
        {
            // A queued selection can outlive the closing source library.
        }
        catch (Exception exception)
        {
            ShowUnexpectedError(exception);
        }
    }

    private static async Task TryStepAsync(
        Func<Task> operation,
        List<Exception> failures)
    {
        try
        {
            await operation().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }
    }

    private async Task ReconcileAfterResetAsync(List<Exception> failures)
    {
        try
        {
            var saved = await Settings
                .LoadWallpaperSettingsAsync(CancellationToken.None)
                .ConfigureAwait(true);
            Settings.SetPersistedSettings(saved, synchronizeEditor: false);
            Settings.ApplySavedSettingsToEditor(saved);
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }

        try
        {
            await Settings
                .LoadPreferencesAsync(CancellationToken.None)
                .ConfigureAwait(true);
        }
        catch (Exception exception)
        {
            failures.Add(exception);
        }

        Settings.RefreshWorkspace();
        IsPaused = _wallpaper.IsActive && _wallpaper.IsPaused;
        ShortcutNeedsRetry = false;
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _wallpaper.StatusChanged -= Wallpaper_StatusChanged;
        if (_capabilitySource is not null)
        {
            _capabilitySource.CapabilitiesChanged -= Wallpaper_CapabilitiesChanged;
        }
        Settings.PropertyChanged -= Settings_PropertyChanged;
        Settings.Recents.CollectionChanged -= Recents_CollectionChanged;
        SourceLibrary.PropertyChanged -= SourceLibrary_PropertyChanged;
        MediaThumbnailInvalidationHub.SourceInvalidated -= MediaThumbnail_SourceInvalidated;
        lock (_profileMediaInvalidationLock)
        {
            _pendingProfileMediaInvalidations.Clear();
            _refreshAllProfileCardsForMediaInvalidation = false;
            _missingProfileMedia.Clear();
            _profileMediaInvalidationTimer?.Dispose();
            _profileMediaInvalidationTimer = null;
            _missingProfileMediaProbeTimer?.Dispose();
            _missingProfileMediaProbeTimer = null;
            _missingProfileMediaProbeScheduled = false;
        }

        SourceLibrary.Dispose();
        Settings.Dispose();
        lock (_operationGate)
        {
            var active = _operationCancellation;
            _operationCancellation = null;
            active?.Cancel();
        }
        GC.SuppressFinalize(this);
    }

}

public sealed class ProfileRenameRequestedEventArgs(
    Guid profileId,
    string currentName) : EventArgs
{
    public Guid ProfileId { get; } = profileId;

    public string CurrentName { get; } = currentName;

    public string? NewName { get; set; }

    public bool IsCanceled { get; set; } = true;
}

public sealed class ProfileDeleteRequestedEventArgs(
    Guid profileId,
    string profileName,
    Guid replacementProfileId,
    string replacementProfileName) : EventArgs
{
    public Guid ProfileId { get; } = profileId;

    public string ProfileName { get; } = profileName;

    public Guid ReplacementProfileId { get; set; } = replacementProfileId;

    public int Count { get; init; } = 1;

    public bool ReassignsRegions { get; init; }

    public string ReplacementProfileName { get; } = replacementProfileName;

    public bool IsConfirmed { get; set; }
}
