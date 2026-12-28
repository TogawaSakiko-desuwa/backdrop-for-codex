namespace BackdropForCodex.Core.Injection;

public enum WallpaperTransitionMode
{
    Off,
    Fade,
    Crossfade,
}

/// <summary>Only the transition style and duration are sent to the reviewed page.</summary>
public sealed record WallpaperTransition
{
    public const int MinimumMs = 150;
    public const int MaximumMs = 1500;

    public WallpaperTransition(WallpaperTransitionMode mode = WallpaperTransitionMode.Off, int durationMs = 450)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(durationMs, MinimumMs);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(durationMs, MaximumMs);
        Mode = mode;
        DurationMs = durationMs;
    }

    public WallpaperTransitionMode Mode { get; }

    public int DurationMs { get; }
}
