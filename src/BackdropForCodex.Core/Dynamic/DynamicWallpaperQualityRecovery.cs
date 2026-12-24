namespace BackdropForCodex.Core.Dynamic;

/// <summary>
/// Lets a degraded stream retry a proven tier after two minutes of regular appends.
/// Only acknowledgements from a continuously hidden page can make a retry eligible.
/// </summary>
internal sealed class DynamicWallpaperQualityRecovery
{
    private static readonly TimeSpan RetryRearmInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan StablePlayback = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan HiddenDuration = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(5);
    private readonly TimeProvider _clock;
    private readonly TaskCompletionSource _ready =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _stableSince;
    private long _lastAppend;
    private long? _hiddenSince;
    private bool _eligible;
    private bool _hasSustainedPlayback;

    internal DynamicWallpaperQualityRecovery(TimeProvider clock)
    {
        _clock = clock;
        _stableSince = _lastAppend = clock.GetTimestamp();
    }

    internal Task Ready => _ready.Task;

    internal bool CanRetry =>
        Volatile.Read(ref _eligible) && _clock.GetElapsedTime(Volatile.Read(ref _lastAppend)) <= MaxGap;

    // Latched for this stream only. Clock time spent paused or waiting for an
    // acknowledgement cannot rearm a same-page retry after a failed replacement.
    internal bool HasSustainedPlayback => Volatile.Read(ref _hasSustainedPlayback);

    internal void OnPauseChanged()
    {
        _stableSince = _clock.GetTimestamp();
        _hiddenSince = null;
        Volatile.Write(ref _eligible, false);
    }

    // Called serially under the page gate after an acknowledged segment.
    internal void Observe(bool pageHidden)
    {
        var now = _clock.GetTimestamp();
        if (_clock.GetElapsedTime(_lastAppend, now) > MaxGap)
        {
            _stableSince = now;
            _hiddenSince = null;
        }

        if (!_hasSustainedPlayback && _clock.GetElapsedTime(_stableSince, now) >= RetryRearmInterval)
        {
            Volatile.Write(ref _hasSustainedPlayback, true);
        }

        _hiddenSince = pageHidden ? _hiddenSince ?? now : null;
        var eligible = _hiddenSince is { } hiddenSince &&
            _clock.GetElapsedTime(hiddenSince, now) >= HiddenDuration &&
            _clock.GetElapsedTime(_stableSince, now) >= StablePlayback;
        Volatile.Write(ref _lastAppend, now);
        Volatile.Write(ref _eligible, eligible);
        if (eligible)
        {
            _ready.TrySetResult();
        }
    }
}
