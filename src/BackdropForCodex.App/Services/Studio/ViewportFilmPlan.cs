using System.Windows.Media.Imaging;

namespace BackdropForCodex.App.Services.Studio;

internal readonly record struct ViewportFilmSlot(long Start, long End)
{
    internal TimeSpan Position => TimeSpan.FromTicks(Start + (End - Start) / 2);
}

internal sealed record ViewportFilmFrame(ViewportFilmSlot Slot, BitmapSource Image);

internal readonly record struct ViewportFilmPlan(long Start, long End, long Step)
{
    internal const int MaximumTiles = 18;
    private const double TileWidth = 96;

    internal static ViewportFilmPlan Create(TimeSpan duration, double viewportStart, double viewportSpan, double width)
    {
        var length = duration.Ticks;
        var start = Math.Min(length - 1, ToTicks(viewportStart, length));
        var end = Math.Max(start + 1, ToTicks(viewportStart + viewportSpan, length));
        // Keep the grid aligned to the source so nearby pans can reuse interior samples.
        // Leave room for the two cells clipped at the visible edges.
        var count = (int)Math.Clamp(Math.Ceiling(width / TileWidth), 1, MaximumTiles - 2);
        var span = Math.Max(1, ToTicks(viewportSpan, length));
        return new(start, end, (span - 1) / count + 1);
    }

    internal IEnumerable<ViewportFilmSlot> Slots()
    {
        for (var start = Start; start < End;)
        {
            var end = start + Math.Min(End - start, Step - start % Step);
            yield return new(start, end);
            start = end;
        }
    }

    private static long ToTicks(double fraction, long duration) => fraction switch
    {
        <= 0 => 0,
        >= 1 => duration,
        _ => (long)Math.Round(fraction * duration),
    };
}
