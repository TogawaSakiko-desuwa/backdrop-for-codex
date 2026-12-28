using System.Numerics;

namespace BackdropForCodex.App.Services.Studio;

internal static partial class ArtworkRenderer
{
    private static float Pines(float x, int density)
    {
        var cell = x * density + Noise(45 * x, 36) * 0.58f;
        var index = (int)MathF.Floor(cell);
        var top = 0.13f + Hash(index, 17) * 0.91f;
        var branch = MathF.Abs(cell - index - 0.5f);
        return top * MathF.Max(0, 1 - branch * (2.15f + Noise(cell * 30, 7) * 0.53f));
    }

    private static Vector3 Lake(in Column column, float y, float aspect, in ArtworkColors colors, in MotionFrame frame)
    {
        const float horizon = 0.588f;
        var x = column.X;
        var dx = (x - column.Center) * aspect;
        var depth = MathF.Max(0, y - horizon);
        var water = depth > 0;
        // Reflections stretch towards the viewer. Horizontal bands break the moon
        // and the hills into short glints while keeping the shoreline continuous.
        var ripple = water
            ? 0.52f * Noise(410 * y + x * 8 + frame.Swell, 31)
                + 0.52f * Wavelet(42 * x + frame.Cosine, 670 * y + column.E)
                + 0.27f * Noise(870 * y - 1.5f * frame.Sine, 11)
            : 0;
        var h = water ? horizon - depth * (1 + ripple * 0.38f) : y;
        var dy = h - column.Level;
        var radius = MathF.Sqrt(dx * dx + dy * dy);
        var glow = Glow(dx * 2.9f);
        var sky = Mix(colors.Ink, colors.Shadow, Smooth(0, 0.34f, h));
        sky = Mix(sky, colors.Midtone, Smooth(0.18f, 0.49f, h));
        sky = Mix(sky, colors.Accent, Smooth(0.34f, 0.565f, h) * (0.67f + 0.3f * glow));
        sky = Mix(sky, colors.Highlight, Smooth(0.48f, 0.65f, h) * glow);

        var haze = Glow((h - column.D) * 8);
        sky = Mix(sky, colors.Midtone, haze * 0.35f * (1 - Smooth(0.09f, 0.42f, h)));
        if (!water)
        {
            sky += new Vector3((Star(x * aspect, h, frame) + haze * Star(x * aspect * 2, h * 2, frame))
                * (1 - Smooth(0.23f, 0.48f, h)));
        }

        var moon = Mix(colors.Highlight, new Vector3(255), 0.75f - 3 * dy);
        sky = Mix(sky, moon, 0.33f * Glow(7 * radius) + 0.30f * Glow((radius - 0.067f) * 64));
        sky = Mix(sky, moon, 1 - Smooth(0.064f, 0.066f, radius));

        var mist = Mix(colors.Midtone, colors.Accent, 0.63f);
        var color = Range(sky, Mix(colors.Shadow, colors.Midtone, 0.48f), mist, h - column.A, h - 0.44f, 0.28f);
        color = Range(color, Mix(colors.Ink, colors.Shadow, 0.72f), mist, h - column.B, h - 0.46f, 0.10f);
        color = Range(color, colors.Ink * 0.46f, colors.Shadow, h - column.C, h - 0.48f, 0);
        if (!water)
        {
            return color;
        }

        color = Mix(colors.Ink, color, 0.84f - depth * 0.79f + 0.25f * ripple);
        var crescent = Glow(dx / (0.02f + 0.22f * depth));
        var wave = Wavelet(70 * x - 1.3f * frame.Sine, 620 * y + frame.Swell)
            + Noise(745 * y + 3 * x + column.E, 21);
        var sparkle = Smooth(0.41f, 1.17f, wave) * crescent;
        var light = (0.2f + 0.3f * ripple) * crescent + sparkle * 1.2f;
        color = Mix(color, moon, light);
        return color + new Vector3(12 * ripple * (0.28f + depth));
    }

    private static float Wavelet(float x, float y)
    {
        var row = (int)y;
        var t = y - row;
        return (1 - t) * Noise(x, row) + t * Noise(x, row + 1);
    }

    private static Vector3 Washi(in Column column, float y, float aspect, in ArtworkColors colors, in MotionFrame frame)
    {
        var x = column.X;
        var dx = (x - column.Center) * aspect;
        var dy = y - column.Level;
        var radius = MathF.Sqrt(dx * dx + dy * dy);
        var paper = Mix(colors.Highlight, new Vector3(255, 251, 238), 0.45f);
        var color = Mix(paper, colors.Midtone, 0.28f * (1 - Smooth(0, 0.43f, y)));
        var sun = Mix(colors.Accent, colors.Highlight, 0.25f * Smooth(-0.08f, 0.21f, dy));
        color = Mix(color, sun, 1 - Smooth(0.14f, 0.142f, radius));
        if (frame.Amount > 0 && y < 0.34f)
        {
            var cloud = Glow((dy + 0.08f) * 115) * Glow((dx + 0.35f - frame.Cosine * 0.12f) * 3.5f)
                + Glow((dy + 0.042f) * 80) * Glow((dx + 0.42f - frame.Sine * 0.12f) * 5.5f);
            color = Mix(color, new Vector3(255), cloud * 0.85f * frame.Amount);
        }

        // A snow cap and rays cut into the slope of the central peak.
        var ridge = dx + 0.40f;
        var slope = MathF.Max(0, MathF.Abs(ridge) - 0.034f);
        var peak = 0.265f + 0.83f * slope / (1 + 1.58f * slope) + 0.003f * Noise(86 * dx, 15);
        var striation = ridge / (0.05f + MathF.Abs(y - 0.24f));
        var snow = 0.333f + 0.027f * Noise(14 * striation, 18) + 0.013f * Noise(37 * striation, 24);
        var face = Mix(colors.Shadow, colors.Midtone, 0.21f + 0.69f * Smooth(-0.05f, 0.01f, ridge));
        face = Mix(face, paper, 1 - Smooth(snow, snow + 0.001f, y));
        face = Mix(face, paper, 0.56f * Smooth(0.32f, 0.56f, y));
        color = Mix(color, face, Smooth(peak - 0.001f, peak + 0.001f, y));

        var gold = Mix(colors.Highlight, colors.Accent, 0.38f);
        var foam = Mix(colors.Midtone, paper, 0.56f);
        color = CutPaper(color, y - column.A, foam, paper, 0.2f);
        color = CutPaper(color, y - column.B, colors.Midtone, paper, 0.35f);
        color = CutPaper(color, y - column.C, Mix(colors.Shadow, colors.Midtone, 0.45f), gold, 0.68f);
        color = CutPaper(color, y - column.D, colors.Shadow, paper, 0.22f);
        color = CutPaper(color, y - column.E, Mix(colors.Ink, colors.Shadow, 0.42f), gold, 0.75f);
        color = CutPaper(color, y - column.F, colors.Ink, paper, 0.24f);

        // Nested semicircular seigaiha waves, printed only in selected layers.
        if ((y > column.C && y < column.D && y < column.E) || y > column.F)
        {
            var u = x * aspect * 16 + 0.3f * frame.Sine;
            var v = y * 16;
            var row = (int)(v * 2);
            var ax = u - 0.5f * (row & 1);
            var ay = v - row * 0.5f;
            var bx = ax - MathF.Floor(ax) - 0.5f;
            var by = ay - 0.5f;
            var arc = MathF.Sqrt(bx * bx + by * by);
            var distance = arc <= 0.5f ? arc : MathF.Sqrt((0.5f - MathF.Abs(bx)) * (0.5f - MathF.Abs(bx)) + ay * ay);
            var line = Glow(32 * (distance - 0.5f))
                + Glow(48 * (distance - 0.382f)) + Glow(48 * (distance - 0.264f));
            color = Mix(color, paper, line * (0.07f + 0.08f * x));
        }

        var flight = dx - 0.36f * frame.Sine;
        var rise = dy - 0.045f * frame.Cosine;
        var birds = Gull(flight - 0.27f, rise + 0.03f, 0.042f, frame.Flap)
            + Gull(flight - 0.20f, rise + 0.098f, 0.027f, frame.Flap * 0.8f)
            + Gull(flight - 0.36f, rise - 0.032f, 0.032f, -frame.Flap);
        return Mix(color, colors.Ink, birds);
    }

    private static float Gull(float x, float y, float wingspan, float flap)
    {
        var t = MathF.Abs(x) / wingspan;
        if (t > 1)
        {
            return 0;
        }

        var distance = y + wingspan * (t * (1 - t) + (0.18f + 0.54f * flap) * t) - 0.18f * x;
        var weight = wingspan * 0.074f * (1 - t);
        return 1 - Smooth(weight, weight + 0.0015f, MathF.Abs(distance));
    }

    private static Vector3 CutPaper(Vector3 color, float edge, Vector3 face, Vector3 trim, float gilding)
    {
        var shade = Glow((edge + 0.006f) * 46);
        color *= 1 - 0.21f * shade;
        var layer = Mix(face * 0.82f, face, 1 - Smooth(0, 0.19f, edge));
        layer = Mix(layer, trim, 0.23f * Glow(edge * 112));
        var result = Mix(color, layer, Smooth(-0.001f, 0.001f, edge));
        return Mix(result, trim, gilding * (Glow(edge * 650) + 0.54f * Glow((edge - 0.009f) * 950)));
    }
}
