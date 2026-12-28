namespace BackdropForCodex.App.Services.Studio;

internal enum LoopMode { Normal, Dissolve, PingPong }
internal enum PhotoEffect { Still, Push, Pan, Breathe }
internal enum FocusEase { Smooth, Linear, In, Out }

internal sealed record FocusKeyframe(double Position, int X, int Y, int Hold = 0, FocusEase Ease = FocusEase.Smooth);

internal sealed record VideoEdits(
    TimeSpan Start,
    TimeSpan End,
    int Speed,
    bool MoveFocus,
    int EndX,
    int EndY)
{
    public LoopMode Loop { get; init; }
    public PhotoEffect Effect { get; init; }
    public int Strength { get; init; } = 60;
    public FocusKeyframe[]? Keyframes { get; init; }

    // Crossfade from the tail into the first part of the clip. Start playback just
    // after that part so it isn't played a second time at the loop boundary.
    internal TimeSpan Overlap => Loop == LoopMode.Dissolve
        ? TimeSpan.FromTicks(Math.Min((End - Start).Ticks / 4, TimeSpan.TicksPerSecond / 2)) : TimeSpan.Zero;

    private const double FrameTicks = (double)TimeSpan.TicksPerSecond / ArtworkMotion.FrameRate;

    internal TimeSpan Duration
    {
        get
        {
            var ticks = (End - Start - Overlap).Ticks * 100d / Speed;
            if (Loop == LoopMode.PingPong && RoundFrameCount(ticks) is var count and >= 2)
            {
                // 0,1,...,n-1,n-2,...,1. Neither endpoint is repeated.
                ticks = 2 * (count - 1) * FrameTicks;
            }

            return FromTicks(ticks);
        }
    }

    private static TimeSpan FromTicks(double ticks) =>
        ticks >= long.MaxValue ? TimeSpan.MaxValue : TimeSpan.FromTicks((long)Math.Round(ticks));

    private static long RoundFrameCount(double ticks) => (long)Math.Round(
        ticks * ArtworkMotion.FrameRate / TimeSpan.TicksPerSecond, MidpointRounding.AwayFromZero);

    private long OutputFrameCount => RoundFrameCount(Duration.Ticks);

    internal int FrameCount => checked((int)OutputFrameCount);
    internal TimeSpan OutputDuration => FromTicks(Math.Floor(OutputFrameCount * FrameTicks));

    internal TimeSpan LastPreviewSample
    {
        get
        {
            var count = OutputFrameCount;
            if (count == 0)
            {
                return End - TimeSpan.FromTicks(1);
            }

            return SourceTime(Loop == LoopMode.PingPong ? count / 2 : count - 1);
        }
    }

    // The timeline binds seconds as a double. Truncating a displayed position
    // by even one tick can move a quarter-speed resume to the previous sample.
    internal static TimeSpan FromTimeline(double seconds) => FromTicks(seconds * TimeSpan.TicksPerSecond);

    internal long FrameIndex(TimeSpan position)
    {
        var offset = (position - Start - Overlap).TotalSeconds * 100 / Speed;
        return (long)Math.Round(offset * ArtworkMotion.FrameRate);
    }

    internal TimeSpan PlaybackPosition(TimeSpan elapsed, out bool reverse)
    {
        var count = OutputFrameCount;
        if (count == 0)
        {
            reverse = false;
            return Start;
        }

        // Loop on the encoder's whole-frame clock even if the requested
        // duration falls between two output frames.
        var index = OutputFrameIndex(elapsed) % count;
        reverse = Loop == LoopMode.PingPong && index > count / 2;
        return SourceTime(index);
    }

    internal static TimeSpan PreviewOverrun(TimeSpan renderTime) =>
        TimeSpan.FromTicks(Math.Max(0, renderTime.Ticks - (long)Math.Round(2 * FrameTicks)));

    internal static TimeSpan NextOutputFrame(TimeSpan elapsed) => FromTicks((OutputFrameIndex(elapsed) + 1) * FrameTicks);

    // Converting rounded source timestamps back at quarter speed can put
    // them up to 2.5 ticks below the output frame boundary.
    private static long OutputFrameIndex(TimeSpan elapsed) =>
        (long)Math.Floor((Math.Max(0, elapsed.Ticks) + 3d) / FrameTicks);

    internal TimeSpan SourceTime(long index)
    {
        if (Loop == LoopMode.PingPong)
        {
            index = Math.Min(index, OutputFrameCount - index);
        }

        var offset = FromTicks(index * FrameTicks * Speed / 100d);
        var first = Start + Overlap;
        return first + TimeSpan.FromTicks(Math.Min(offset.Ticks, (End - first).Ticks - 1));
    }

    internal TimeSpan PlaybackOffset(TimeSpan sourcePosition, bool reverse = false)
    {
        var ticks = Math.Clamp(sourcePosition.Ticks, (Start + Overlap).Ticks, End.Ticks);
        var offset = (ticks - (Start + Overlap).Ticks) * 100d / Speed;
        var period = OutputFrameCount * FrameTicks;
        if (Loop == LoopMode.PingPong)
        {
            offset = Math.Min(period / 2, offset);
            return FromTicks(reverse ? period - offset : offset);
        }

        return FromTicks(Math.Min(offset, Math.Max(0, period - FrameTicks)));
    }

    internal void Validate(TimeSpan sourceDuration)
    {
        if (Start < TimeSpan.Zero || End <= Start || End > sourceDuration ||
            Speed is < 25 or > 300 || EndX is < 0 or > 100 || EndY is < 0 or > 100 ||
            !Enum.IsDefined(Loop) || !Enum.IsDefined(Effect) || Strength is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceDuration), "Invalid video edit range.");
        }

        var previous = -1d;
        foreach (var key in Keyframes ?? [])
        {
            if (key is null || !double.IsFinite(key.Position) || key.Position is < 0 or > 1 ||
                key.Position <= previous || key.X is < 0 or > 100 || key.Y is < 0 or > 100 ||
                key.Hold is < 0 or > 90 || !Enum.IsDefined(key.Ease))
            {
                throw new ArgumentOutOfRangeException(nameof(sourceDuration), "Invalid focus keyframe.");
            }

            previous = key.Position;
        }
    }

    internal (double X, double Y) FocusAt(PhotoEdits edits, TimeSpan position)
    {
        var phase = Math.Clamp((position - Start) / (End - Start), 0, 1);
        if (Keyframes is { Length: > 0 } path)
        {
            return Interpolate(path, phase);
        }

        if (!MoveFocus || phase is 0 or 1)
        {
            return (edits.FocusX, edits.FocusY);
        }

        var weight = (1 - Math.Cos(Math.Tau * phase)) / 2;
        return (edits.FocusX + (EndX - edits.FocusX) * weight,
            edits.FocusY + (EndY - edits.FocusY) * weight);
    }

    private static (double X, double Y) Interpolate(FocusKeyframe[] path, double phase)
    {
        if (phase <= path[0].Position)
        {
            return (path[0].X, path[0].Y);
        }

        for (var i = 1; i < path.Length; i++)
        {
            var next = path[i];
            if (phase > next.Position)
            {
                continue;
            }

            var current = path[i - 1];
            var t = (phase - current.Position) / (next.Position - current.Position);
            var hold = current.Hold / 100d;
            t = Math.Clamp((t - hold) / (1 - hold), 0, 1);
            var blend = current.Ease switch
            {
                FocusEase.Linear => t,
                FocusEase.In => t * t,
                FocusEase.Out => t * (2 - t),
                _ => (1 - Math.Cos(Math.PI * t)) / 2,
            };
            return (current.X + (next.X - current.X) * blend, current.Y + (next.Y - current.Y) * blend);
        }

        return (path[^1].X, path[^1].Y);
    }
}
