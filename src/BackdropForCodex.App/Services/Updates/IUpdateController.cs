namespace BackdropForCodex.App.Services.Updates;

internal enum UpdateMode
{
    Manual,
    Notify,
    Automatic,
}

internal enum UpdateStatus
{
    Idle,
    Checking,
    Current,
    Available,
    Downloading,
    Ready,
    Failed,
    InstallFailed,
    RolledBack,
    ReadOnly,
}

internal interface IUpdateController
{
    event EventHandler? Changed;

    UpdateMode Mode { get; }
    bool HasChosenMode { get; }
    UpdateStatus Status { get; }
    bool IsReady { get; }
    Version CurrentVersion { get; }
    Version? LatestVersion { get; }
    DateTimeOffset? LastChecked { get; }

    void SetMode(UpdateMode mode);
    void CancelPending();
    Task CheckAsync();
    Task DownloadAsync();
}
