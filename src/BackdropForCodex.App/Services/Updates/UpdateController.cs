using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Threading;

namespace BackdropForCodex.App.Services.Updates;

/// <summary>Owned by the WPF dispatcher. Only the feed and file copy run off the UI thread.</summary>
internal sealed class UpdateController : IUpdateController, IDisposable
{
    private sealed record Preferences(UpdateMode? Mode = null, DateTimeOffset? LastChecked = null,
        Version? Rejected = null, byte[]? Offer = null);

    private static readonly JsonSerializerOptions PreferenceFormat = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 8,
    };

    private readonly PortableUpdate _install;
    private readonly string _preferencesPath;
    private readonly TimeProvider _clock;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(15) };
    private Preferences _preferences = new();
    private UpdateManifest? _offer;
    private UpdateManifest? _staged;
    private CancellationTokenSource? _operation;
    private Task _downloadCleanup = Task.CompletedTask;
    private Task? _promotion;
    private bool _installFailed;
    private bool _retryRejection;
    private bool _stopped;

    internal UpdateController(PortableUpdate install, string preferencesPath,
        Version? rejected = null, TimeProvider? clock = null)
    {
        _install = install;
        _preferencesPath = preferencesPath;
        _clock = clock ?? TimeProvider.System;
        _timer.Tick += OnTick;
        try
        {
            if (File.Exists(preferencesPath))
            {
                var bytes = PortableUpdate.ReadBounded(preferencesPath, 32 * 1024);
                var saved = JsonSerializer.Deserialize<Preferences>(bytes, PreferenceFormat) ?? throw new InvalidDataException();
                if (saved.Mode is { } mode && !Enum.IsDefined(mode))
                {
                    throw new InvalidDataException();
                }

                if (saved.Offer is not null && rejected is null)
                {
                    var offer = install.Feed.Verify(saved.Offer);
                    if (offer.Version > install.Current)
                    {
                        _offer = offer;
                        Status = UpdateStatus.Available;
                    }
                }

                _preferences = saved with { Offer = _offer?.Envelope };
            }

            if (rejected is not null)
            {
                Status = UpdateStatus.RolledBack;
                _preferences = _preferences with { Rejected = rejected, LastChecked = _clock.GetUtcNow(), Offer = null };
                _retryRejection = true;
                Save(_preferences);
            }
        }
        catch (Exception)
        {
            Status = _retryRejection ? UpdateStatus.RolledBack : UpdateStatus.Failed;
        }
    }

    public event EventHandler? Changed;

    public UpdateMode Mode => _preferences.Mode ?? UpdateMode.Manual;
    public bool HasChosenMode => _preferences.Mode.HasValue;
    public UpdateStatus Status { get; private set; }
    public bool IsReady => _staged is not null;
    public Version CurrentVersion => _install.Current;
    public Version? LatestVersion => _offer?.Version;
    public DateTimeOffset? LastChecked => _preferences.LastChecked;

    internal void Start(bool trial)
    {
        if (trial)
        {
            _promotion = PromoteAsync();
        }
        else
        {
            StartChecks();
        }
    }

    private async Task PromoteAsync()
    {
        try
        {
            await Task.Run(_install.PromoteAsync);
            if (!_stopped)
            {
                StartChecks();
            }
        }
        catch (Exception)
        {
            // The shortcut still points to the previous working version.
            _installFailed = true;
            CancelOperation();
            SetStatus(UpdateStatus.InstallFailed);
        }
    }

    private void StartChecks()
    {
        _timer.Start();
        _ = CheckIfDueAsync();
    }

    private void OnTick(object? sender, EventArgs args) => _ = CheckIfDueAsync();

    private bool IsCheckDue
    {
        get
        {
            var now = _clock.GetUtcNow();
            return LastChecked is not { } last || now < last || now - last >= TimeSpan.FromDays(1);
        }
    }

    internal Task CheckIfDueAsync()
    {
        if (Mode == UpdateMode.Manual || _stopped || _operation is not null || IsReady || !IsCheckDue)
        {
            return Task.CompletedTask;
        }

        return RunAsync(downloadOnly: false);
    }

    public void SetMode(UpdateMode mode)
    {
        if (_stopped || !Enum.IsDefined(mode) || _preferences.Mode == mode)
        {
            return;
        }

        CancelOperation();
        try
        {
            Save(_preferences with { Mode = mode });
        }
        catch (Exception)
        {
            SetStatus(UpdateStatus.ReadOnly);
            return;
        }

        if (_installFailed)
        {
            SetStatus(UpdateStatus.InstallFailed);
            return;
        }

        if (_staged is not null)
        {
            SetStatus(UpdateStatus.Ready);
            return;
        }

        SetStatus(_offer is null ? UpdateStatus.Idle : UpdateStatus.Available);
        if (CanDownloadAutomatically && !IsCheckDue)
        {
            _ = DownloadAsync();
        }
        else
        {
            _ = CheckIfDueAsync();
        }
    }

    private bool CanDownloadAutomatically =>
        Mode == UpdateMode.Automatic && _offer is { } offer &&
        offer.Version.Major == CurrentVersion.Major && offer.Version != _preferences.Rejected;

    public Task CheckAsync() => RunAsync(downloadOnly: false);

    public Task DownloadAsync() => _offer is not null ? RunAsync(downloadOnly: true) : Task.CompletedTask;

    public void CancelPending()
    {
        if (_stopped || _offer is not { } offer || (!IsReady && Status != UpdateStatus.Downloading))
        {
            return;
        }

        CancelOperation();
        var staged = _staged;
        _staged = null;
        // A daily check can still offer this version. Downloading it again requires a click.
        _preferences = _preferences with { Rejected = offer.Version };
        _retryRejection = true;
        try
        {
            try
            {
                Save(_preferences);
            }
            finally
            {
                if (staged is not null)
                {
                    _install.Discard(staged.Version);
                }
            }

            SetStatus(UpdateStatus.Available);
        }
        catch (Exception)
        {
            // Without a pending manifest the leftover candidate cannot run.
            SetStatus(UpdateStatus.ReadOnly);
        }
    }

    private async Task RunAsync(bool downloadOnly)
    {
        if (_stopped || _installFailed || _operation is not null || _staged is not null)
        {
            return;
        }

        using var operation = new CancellationTokenSource();
        _operation = operation;
        var token = operation.Token;
        try
        {
            if (!downloadOnly)
            {
                _offer = null;
                SetStatus(UpdateStatus.Checking);
                token.ThrowIfCancellationRequested();
                // Persist the attempt before networking, including when offline or rate limited.
                Save(_preferences with { LastChecked = _clock.GetUtcNow(), Offer = null });
                var result = await _install.Feed.CheckAsync(_install.Current, token);
                token.ThrowIfCancellationRequested();
                _offer = result;
                if (result is not null)
                {
                    Save(_preferences with { Offer = result.Envelope });
                }

                if (!CanDownloadAutomatically)
                {
                    SetStatus(result is null ? UpdateStatus.Current : UpdateStatus.Available);
                    return;
                }
            }

            await StageOfferAsync(_offer!, token);
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            // Switching modes or resetting the app invalidates stale continuations.
        }
        catch (UnauthorizedAccessException)
        {
            SetStatus(UpdateStatus.ReadOnly);
        }
        catch (Exception)
        {
            SetStatus(UpdateStatus.Failed);
        }
        finally
        {
            if (_operation == operation)
            {
                _operation = null;
            }
        }
    }

    private async Task StageOfferAsync(UpdateManifest manifest, CancellationToken token)
    {
        // A quick cancel and retry must not race the old writer at the same candidate path.
        var previous = _downloadCleanup;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _downloadCleanup = completion.Task;
        try
        {
            SetStatus(UpdateStatus.Downloading);
            await previous;
            await Task.Run(() => _install.StageAsync(manifest, token), token);
            if (token.IsCancellationRequested)
            {
                _install.Discard(manifest.Version);
                return;
            }

            _staged = manifest;
            SetStatus(UpdateStatus.Ready);
        }
        finally
        {
            completion.TrySetResult();
        }
    }

    private void Save(Preferences preferences)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_preferencesPath)!);
        PortableUpdate.WriteAtomic(_preferencesPath, JsonSerializer.SerializeToUtf8Bytes(preferences, PreferenceFormat));
        _preferences = preferences;
        _retryRejection = false;
    }

    private void SetStatus(UpdateStatus status)
    {
        Status = status;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void CancelOperation()
    {
        _operation?.Cancel();
        _operation = null;
    }

    internal void Reset()
    {
        CancelOperation();
        var staged = _staged;
        _staged = null;
        _offer = null;
        _preferences = new();
        _retryRejection = false;
        SetStatus(_installFailed ? UpdateStatus.InstallFailed : UpdateStatus.Idle);
        File.Delete(_preferencesPath);
        if (staged is not null)
        {
            _install.Discard(staged.Version);
        }
    }

    internal async Task ExitAsync(bool clean)
    {
        Dispose();
        await _downloadCleanup;
        if (_promotion is not null)
        {
            await _promotion;
        }

        if (_retryRejection)
        {
            Save(_preferences);
        }

        if (_staged is not null)
        {
            if (clean && !_installFailed)
            {
                _install.Publish(_staged);
            }
            else
            {
                _install.Discard(_staged.Version);
            }
        }
    }

    public void Dispose()
    {
        _stopped = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
        CancelOperation();
    }
}
