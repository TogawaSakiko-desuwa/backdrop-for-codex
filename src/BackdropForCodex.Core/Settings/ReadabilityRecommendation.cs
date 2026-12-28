namespace BackdropForCodex.Core.Settings;

/// <summary>Estimate the veil and glass from a tiny, unmodified BGRA wallpaper frame.</summary>
public readonly record struct ReadabilityRecommendation(
    double PanelOpacity, double BlurPx, double DarkOverlay, double LightOverlay)
{
    /// <returns>Null when there are no visible pixels, so the profile's manual values still apply.</returns>
    public static ReadabilityRecommendation? Estimate(ReadOnlySpan<byte> bgra)
    {
        if (bgra.IsEmpty || bgra.Length % 4 != 0)
        {
            throw new ArgumentException("Expected packed BGRA pixels.", nameof(bgra));
        }

        // Keep in sync with the one-frame page probe in Readability.js. Weight the
        // bright and dark tails separately so mixed scenes work in either theme.
        double sum = 0, squares = 0, color = 0, highlights = 0, shadows = 0, weight = 0;
        for (var i = 0; i < bgra.Length; i += 4)
        {
            var b = bgra[i] / 255d;
            var g = bgra[i + 1] / 255d;
            var r = bgra[i + 2] / 255d;
            var alpha = bgra[i + 3] / 255d;
            var y = .2126 * r + .7152 * g + .0722 * b;
            weight += alpha;
            sum += y * alpha;
            squares += y * y * alpha;
            color += (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b))) * alpha;
            highlights += Math.Max(0, y - .65) * alpha;
            shadows += Math.Max(0, .35 - y) * alpha;
        }

        if (weight == 0)
        {
            return null;
        }

        var mean = sum / weight;
        var contrast = Math.Sqrt(Math.Max(0, (squares / weight) - (mean * mean)));
        var detail = Math.Min(1, 2.2 * contrast + .35 * color / weight);
        static double Percent(double value) => Math.Floor(Math.Min(.60, value) * 100 + .5) / 100;
        return new(
            Math.Floor(65 + 23 * detail + .5) / 100,
            Math.Floor(4 + 20 * detail + .5),
            Percent(.08 + .34 * mean + .40 * highlights / weight + .17 * detail),
            Percent(.08 + .34 * (1 - mean) + .40 * shadows / weight + .17 * detail));
    }
}
