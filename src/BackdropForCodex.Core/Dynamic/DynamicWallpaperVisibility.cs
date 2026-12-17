namespace BackdropForCodex.Core.Dynamic;

internal enum DynamicWallpaperHeartbeat
{
    Rejected = 0,
    Active = 1,
    HiddenAndPaused = 2,
}

/// <summary>
/// A verified heartbeat is the only source of visibility evidence. A short tab change, a
/// missing heartbeat, or an invisible page that still plays must not stop capture.
/// </summary>
internal sealed class DynamicWallpaperVisibility(TimeProvider clock)
{
    private static readonly TimeSpan SuspendAfter = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan MaxSampleGap = TimeSpan.FromSeconds(5);
    private readonly Lock _gate = new();
    private TaskCompletionSource _changed = NewSignal();
    private long? _hiddenSince;
    private long _lastSample;
    private bool _suspended;

    internal bool IsSuspended
    {
        get
        {
            lock (_gate)
            {
                return _suspended;
            }
        }
    }

    internal Task WaitForChange(bool suspended)
    {
        lock (_gate)
        {
            return suspended == _suspended ? _changed.Task : Task.CompletedTask;
        }
    }

    internal void Observe(DynamicWallpaperHeartbeat heartbeat)
    {
        lock (_gate)
        {
            if (heartbeat == DynamicWallpaperHeartbeat.Rejected)
            {
                _hiddenSince = null;
                return;
            }

            var hidden = heartbeat == DynamicWallpaperHeartbeat.HiddenAndPaused;
            if (hidden && !_suspended)
            {
                var now = clock.GetTimestamp();
                if (_hiddenSince is null || clock.GetElapsedTime(_lastSample, now) > MaxSampleGap)
                {
                    _hiddenSince = now;
                }

                _lastSample = now;
                if (clock.GetElapsedTime(_hiddenSince.Value, now) < SuspendAfter)
                {
                    return;
                }
            }
            else
            {
                _hiddenSince = null;
            }

            if (_suspended == hidden)
            {
                return;
            }

            _suspended = hidden;
            _changed.TrySetResult();
            _changed = NewSignal();
        }
    }

    private static TaskCompletionSource NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}
