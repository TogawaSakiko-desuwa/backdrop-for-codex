namespace BackdropForCodex.App.Services.Studio;

internal readonly record struct ArtworkMotion(bool Animated, int Speed, int Strength)
{
    internal static ArtworkMotion Still => new(false, 100, 60);

    internal const int FrameRate = 24;
    internal int Count => checked((int)Math.Round(6d * FrameRate * 100 / Speed));
    internal double Duration => Count / (double)FrameRate;

    internal void Validate()
    {
        if (!Animated || Speed is < 50 or > 200 || Strength is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(ArtworkMotion));
        }
    }
}

// All frequencies are integer multiples of a complete turn. Both the clock and
// the encoder sample this same function; the closing frame is never duplicated.
internal readonly struct MotionFrame
{
    internal readonly float Angle;
    internal readonly float Amount;
    internal readonly float Sine;
    internal readonly float Cosine;
    internal readonly float Swell;
    internal readonly float Flap;

    internal MotionFrame(double turns, int strength)
    {
        Angle = (float)((turns - Math.Floor(turns)) * Math.Tau);
        Amount = strength / 100f;
        Sine = Amount * MathF.Sin(Angle);
        Cosine = Amount * MathF.Cos(Angle);
        Swell = Amount * MathF.Sin(Angle * 2);
        Flap = Amount * MathF.Sin(Angle * 6);
    }
}
