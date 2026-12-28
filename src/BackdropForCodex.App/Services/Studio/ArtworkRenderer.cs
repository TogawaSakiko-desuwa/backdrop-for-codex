using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BackdropForCodex.App.Services.Studio;

internal static partial class ArtworkRenderer
{
    // All geometry uses normalized coordinates. Preview, thumbnail and export render the
    // same composition. The last pass dithers the 8-bit channels to avoid broad colour bands.
    internal static BitmapSource Render(
        ArtworkRecipe recipe,
        int width,
        int height,
        CancellationToken cancellationToken = default)
        => RenderFrame(recipe, width, height, default, cancellationToken);

    internal static BitmapSource RenderFrame(
        ArtworkRecipe recipe, int width, int height, MotionFrame frame, CancellationToken cancellationToken = default)
    {
        ValidateSize(width, height);
        var pixels = GC.AllocateUninitializedArray<int>(checked(width * height));
        DrawPixels(recipe, width, height, frame, pixels, cancellationToken);
        var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4);
        result.Freeze();
        return result;
    }

    private static void ValidateSize(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, 3840);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, 2160);
    }

    internal static void DrawPixels(
        ArtworkRecipe recipe, int width, int height, MotionFrame frame, int[] pixels, CancellationToken cancellationToken)
    {
        recipe.Validate();
        ValidateSize(width, height);
        ArgumentOutOfRangeException.ThrowIfLessThan(pixels.Length, width * height);
        cancellationToken.ThrowIfCancellationRequested();

        var palette = ArtworkColors.From(recipe.Palette, recipe.Hue);
        var aspect = width / (float)height;
        var phase = recipe.Variation * 2.3999632f;
        var columns = new Column[width];
        for (var i = 0; i < width; i++)
        {
            columns[i] = new Column(recipe.Pattern, (i + 0.5f) / width, phase, frame);
        }

        var options = new ParallelOptions
        {
            CancellationToken = cancellationToken,
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6),
        };
        var brightness = recipe.Brightness * 0.01f;
        var add = new Vector3(MathF.Max(brightness, 0) * 255);
        var multiplier = 1 - MathF.Abs(brightness);
        Parallel.For(0, height, options, row =>
        {
            var y = (row + 0.5f) / height;
            var start = row * width;
            for (var i = 0; i < width; i++)
            {
                ref readonly var column = ref columns[i];
                var color = recipe.Pattern switch
                {
                    ArtworkPattern.Ridges => Ridges(column, y, aspect, palette, frame),
                    ArtworkPattern.Silk => Silk(column, y, palette),
                    ArtworkPattern.Aurora => Aurora(column, y, aspect, palette, frame),
                    ArtworkPattern.Orbit => Orbit(column, y, aspect, palette, frame),
                    ArtworkPattern.Lake => Lake(column, y, aspect, palette, frame),
                    ArtworkPattern.Washi => Washi(column, y, aspect, palette, frame),
                    ArtworkPattern.Bloom => Bloom(column, y, aspect, palette),
                    ArtworkPattern.Prism => Prism(column, y, aspect, palette, frame),
                    _ => throw new ArgumentOutOfRangeException(nameof(recipe)),
                };

                var grain = (Hash(i, row) - 0.5f) * 3.4f;
                pixels[start + i] = Pack(color * multiplier + add + new Vector3(grain + 0.5f));
            }
        });
        cancellationToken.ThrowIfCancellationRequested();
    }

    // Expensive ridge noise and curve intersections depend only on x. Compute them once
    // per column rather than repeating the same trigonometry for every output pixel.
    private readonly struct Column
    {
        internal readonly float X;
        internal readonly float Center;
        internal readonly float Level;
        internal readonly float A;
        internal readonly float B;
        internal readonly float C;
        internal readonly float D;
        internal readonly float E;
        internal readonly float F;

        internal Column(ArtworkPattern pattern, float x, float phase, in MotionFrame frame)
        {
            X = x;
            Center = 0.66f + 0.2f * MathF.Sin(phase * 0.63f);
            Level = 0.35f + 0.09f * MathF.Sin(phase);
            var t = x + phase;
            switch (pattern)
            {
                case ArtworkPattern.Ridges:
                    Center += 0.055f * frame.Sine;
                    Level += 0.033f * frame.Cosine;
                    A = 0.46f + 0.045f * MathF.Sin(9 * x + phase) + Terrain(t, 3) * 0.10f;
                    B = 0.49f + x * 0.14f + Terrain(t, 5) * 0.125f;
                    C = 0.75f - x * 0.23f + Terrain(t, 7) * 0.12f;
                    D = 0.59f + x * 0.29f + Terrain(t, 9) * 0.085f;
                    E = 1.01f - x * 0.37f + Terrain(t, 11) * 0.078f;
                    F = 0.78f + x * x * 0.48f + Terrain(t, 15) * 0.072f;
                    break;
                case ArtworkPattern.Silk:
                    A = 0.43f + MathF.Sin(x * 4.35f + 0.35f + phase + 0.48f * frame.Cosine) * 0.26f;
                    B = 0.52f + MathF.Sin(x * 5.2f - 0.77f + phase + 0.45f * frame.Sine) * 0.32f;
                    C = 0.65f - MathF.Cos(x * 3.7f - 0.8f + phase - 0.55f * frame.Cosine) * 0.34f;
                    D = 0.55f + MathF.Cos(x * 4.5f - 0.3f + 0.4f * phase - 0.6f * frame.Sine) * 0.32f;
                    E = 0.31f + MathF.Cos(x * 3.0f + 0.85f + phase + 0.4f * frame.Swell) * 0.26f;
                    F = 0.5f + 0.48f * MathF.Sin(x * 4.7f + phase + 1.8f * frame.Sine);
                    break;
                case ArtworkPattern.Aurora:
                    A = 0.26f + 0.16f * MathF.Sin(6.6f * x + phase - 0.6f)
                        + 0.026f * MathF.Sin(24 * x + phase - 1.8f * frame.Sine)
                        + 0.072f * frame.Amount * MathF.Sin(11 * x + frame.Angle);
                    B = 0.40f + 0.13f * MathF.Cos(8.4f * x + phase + 0.6f - frame.Cosine);
                    C = 0.57f + 0.06f * MathF.Sin(7 * x + phase) + Terrain(t, 15) * 0.09f;
                    D = 0.635f + 0.08f * MathF.Sin(6 * x + phase - 2.3f) + Terrain(t, 17) * 0.07f;
                    E = 0.6f + 0.20f * Noise(t * 34 + 4 * frame.Sine, 3) + 0.18f * Noise(t * 120 + 6 * frame.Sine, 5)
                        + 0.14f * Noise(t * 360 - 8 * frame.Cosine, 8);
                    F = 0.58f + 0.35f * MathF.Cos(9 * x + phase - 1.3f + 0.77f * frame.Cosine);
                    break;
                case ArtworkPattern.Orbit:
                    A = 0.48f + 0.13f * MathF.Cos(phase);
                    B = 0.56f + 0.13f * MathF.Sin(phase + 0.6f);
                    C = MathF.Sin(0.38f + 0.3f * MathF.Sin(phase) + frame.Sine * 0.16f);
                    D = MathF.Cos(0.38f + 0.3f * MathF.Sin(phase) + frame.Sine * 0.16f);
                    break;
                case ArtworkPattern.Lake:
                    // Keep the noise origin small so adjacent 4K samples remain distinct
                    // even for the largest variation IDs in a saved recipe.
                    t = x + 17 * MathF.Sin(0.37f * phase);
                    Center = 0.65f + 0.18f * MathF.Sin(phase);
                    Level = 0.255f + 0.061f * MathF.Sin(0.58f * phase);
                    var bank = MathF.Abs(x - Center);
                    A = 0.531f - 0.25f * bank + 0.12f * Terrain(t, 7);
                    B = 0.571f - 0.24f * bank + 0.076f * Terrain(t, 9);
                    var slope = 0.628f - 0.50f * bank * bank + 0.042f * Terrain(t, 13);
                    var woodland = 1 - Smooth(0.56f, 0.59f, slope);
                    C = slope - woodland * (Pines(t, 99) * (0.027f + 0.078f * bank) + Pines(t, 223) * 0.02f);
                    D = 0.57f - x * 0.76f + 0.05f * MathF.Sin(phase + x * 6.5f);
                    E = 1.2f * frame.Amount * MathF.Cos(frame.Angle * 2 + x * 9.4f);
                    break;
                case ArtworkPattern.Washi:
                    t = x + 17 * MathF.Sin(0.37f * phase);
                    Center = 0.67f + 0.13f * MathF.Sin(phase);
                    Level = 0.256f + 0.033f * MathF.Sin(1.2f * phase);
                    A = 0.462f + 0.055f * MathF.Sin(6 * x + phase) + 0.034f * Terrain(t, 12);
                    B = 0.555f + 0.103f * MathF.Sin(8 * x + 2.3f + phase + 0.35f * frame.Sine);
                    C = 0.618f + 0.14f * MathF.Sin(6.2f * x + 0.15f + phase - 0.45f * frame.Cosine);
                    D = 0.704f + 0.11f * MathF.Sin(9.3f * x - 0.8f + phase + 0.55f * frame.Swell);
                    E = 0.785f + 0.116f * MathF.Sin(7 * x + 2 + phase - 0.58f * frame.Sine);
                    F = 0.879f + 0.072f * MathF.Sin(10.6f * x - 1 + phase + 0.54f * frame.Cosine);
                    break;
                case ArtworkPattern.Bloom:
                    Center = 0.55f + 0.185f * MathF.Sin(0.76f * phase);
                    Level = 0.46f + 0.14f * MathF.Sin(phase);
                    A = 0.46f + 0.15f * MathF.Sin(phase);
                    B = 0.8f * MathF.Sin(0.34f * phase);
                    C = MathF.Cos(phase);
                    D = MathF.Sin(phase);
                    Center += frame.Cosine * 0.09f;
                    Level += frame.Sine * 0.14f;
                    A += frame.Swell * 0.16f;
                    B += frame.Sine * 0.68f;
                    break;
                case ArtworkPattern.Prism:
                    Center = 0.63f + 0.125f * MathF.Sin(phase);
                    Level = 0.416f + 0.1f * MathF.Sin(0.6f * phase);
                    A = 0.29f + 0.08f * MathF.Sin(phase);
                    B = 0.65f + 0.05f * MathF.Sin(phase + 1.2f);
                    C = 0.16f + 0.25f * MathF.Cos(phase);
                    D = 0.36f + 0.15f * MathF.Sin(phase + 1.8f);
                    A += frame.Cosine * 0.11f;
                    B += frame.Sine * 0.13f;
                    D += frame.Swell * 0.075f;
                    break;
            }
        }
    }

    private static Vector3 Ridges(in Column column, float y, float aspect, in ArtworkColors colors, in MotionFrame frame)
    {
        var x = column.X;
        var dx = (x - column.Center) * aspect;
        var dy = y - column.Level;
        var radius = MathF.Sqrt(dx * dx + dy * dy);
        var glow = Glow(dx * 2.5f);
        var sky = Mix(colors.Shadow, colors.Midtone, Smooth(-0.08f, 0.34f, y));
        sky = Mix(sky, colors.Accent, Smooth(0.15f, 0.55f, y));
        sky = Mix(sky, colors.Highlight, 0.54f * Glow(radius * 5.5f));
        var sun = Mix(colors.Highlight, new Vector3(255, 253, 233), 0.85f - dy * 5);
        var color = Mix(sky, sun, 1 - Smooth(0.085f, 0.0865f, radius));
        color += new Vector3(Star(x * aspect, y, frame) * 0.72f * (1 - Smooth(0, 0.26f, y)));
        var haze = Mix(colors.Accent, colors.Highlight, 0.32f * glow);

        color = Range(color, colors.Midtone, haze, y - column.A, y - 0.43f, 0.32f + glow * 0.36f);
        color = Range(color, Mix(colors.Shadow, colors.Midtone, 0.48f), haze,
            y - column.B, y - 0.46f, 0.12f + glow * 0.31f);
        color = Range(color, colors.Shadow, haze, y - column.C, y - 0.51f, 0.05f + glow * 0.24f);
        color = Range(color, Mix(colors.Ink, colors.Shadow, 0.72f), colors.Midtone,
            y - column.D, y - 0.62f, glow * 0.20f);
        color = Range(color, Mix(colors.Ink, colors.Shadow, 0.35f), colors.Shadow,
            y - column.E, y - 0.76f, glow * 0.09f);
        return Range(color, colors.Ink, colors.Shadow, y - column.F, y - 0.9f, 0);
    }

    private static Vector3 Range(
        Vector3 background, Vector3 face, Vector3 mist, float edge, float height, float light)
    {
        if (edge < -0.001f)
        {
            return background;
        }

        var color = Mix(face, mist, light + 0.50f * Smooth(-0.02f, 0.30f, height + edge * 0.12f));
        return Mix(background, color, Smooth(-0.001f, 0.001f, edge));
    }

    private static Vector3 Silk(in Column column, float y, in ArtworkColors colors)
    {
        var x = column.X;
        var sky = Mix(colors.Ink, colors.Shadow, Smooth(-0.08f, 0.58f, y));
        sky = Mix(sky, colors.Midtone, 0.50f * Glow(4 * (x - 0.85f)) * Glow(y * 2.1f));
        var edge = Mix(colors.Accent, colors.Highlight, column.F);
        var fold = Mix(colors.Shadow, colors.Midtone, 0.32f + 0.64f * column.F);

        var color = Fold(sky, column.E - y, 0.21f, colors.Shadow, colors.Midtone, 0.52f);
        color = Fold(color, y - column.A, 0.19f + 0.14f * x, colors.Ink, colors.Midtone, 0.96f);
        color = Fold(color, y - column.B, 0.22f, colors.Shadow, edge, 0.2f + 0.68f * column.F);
        color = Fold(color, y - column.C, 0.28f - 0.07f * x, colors.Ink, colors.Accent, 0.90f);
        return Fold(color, y - column.D, 0.28f, colors.Ink, fold, 0.93f);
    }

    private static Vector3 Fold(
        Vector3 background, float distance, float width, Vector3 shadow, Vector3 light, float opacity)
    {
        var t = distance / width;
        var face = Mix(light, shadow, Smooth(-0.16f, 1.12f, t));
        var rim = 0.25f * Glow(distance * 165);
        face = Mix(face, new Vector3(255), rim);
        var glow = Glow(distance * 13) * 0.20f * opacity;
        return Mix(Mix(background, light, glow), face, opacity * Smooth(-0.0013f, 0.0013f, distance));
    }

    private static Vector3 Aurora(in Column column, float y, float aspect, in ArtworkColors colors, in MotionFrame frame)
    {
        const float shore = 0.69f;
        var water = y >= shore;
        var x = column.X;
        var ripple = water ? Noise(y * 370 + frame.Swell, 4) * Noise(x * 26 + y * 52 + frame.Cosine, 8) : 0;
        var height = water ? 2 * shore - y + (y - shore) * ripple * 0.22f : y;
        var color = Mix(colors.Ink, colors.Shadow, Smooth(0.04f, 0.65f, height));
        var arc = column.A - height;
        var beam = 0.53f * Glow(arc * 8.5f) + 0.39f * Glow(arc * 24) + 0.2f * Glow(arc * 46);
        beam *= Smooth(-0.07f, 0.007f, arc);
        color = Mix(color, colors.Midtone, 0.74f * Glow((height - column.B) * 7));
        color = Mix(color, colors.Accent, beam * column.E + Glow((height - column.A) * 4.2f) * 0.27f);
        color = Mix(color, colors.Highlight, Glow(arc * 52) * column.E * 0.26f);
        color = Mix(color, colors.Accent, 0.44f * Glow(8 * (height - 0.56f)) * column.F);
        if (!water)
        {
            color += new Vector3(Star(x * aspect, height, frame));
        }

        color = Mix(color, colors.Shadow * 0.76f, Smooth(-0.001f, 0.001f, height - column.C));
        color = Mix(color, colors.Ink * 0.7f, Smooth(-0.001f, 0.001f, height - column.D));
        return water
            ? Mix(colors.Ink, color, 0.62f + 0.45f * ripple) + new Vector3(6 * ripple)
            : color;
    }

    private static Vector3 Orbit(in Column column, float y, float aspect, in ArtworkColors colors, in MotionFrame frame)
    {
        var x = column.X;
        var dx = (x - column.A) * aspect;
        var dy = y - column.B;
        var radius = MathF.Sqrt(dx * dx + dy * dy);
        var halo = (radius - 0.51f) * 4.3f;
        var intensity = Smooth(-0.40f, 0.15f, -dx + 0.12f * dy);
        var arc = Mix(colors.Midtone, colors.Accent, intensity);
        var background = Mix(colors.Ink, colors.Shadow, Glow(halo * 0.43f));
        background = Mix(background, arc, Glow(halo) * 0.82f);
        var planet = Mix(colors.Ink * 0.47f, colors.Shadow, Smooth(-0.40f, 0.48f, dx - dy));
        planet = Mix(planet, colors.Midtone, Glow(halo + 1.7f) * 0.32f * (1 - intensity));
        var color = Mix(planet, background, Smooth(-0.003f, 0.003f, halo));
        color = Mix(color, arc, Glow(halo * 5.2f) * (0.22f + 0.52f * intensity));
        color = Mix(color, colors.Highlight, Glow(halo * 29) * (0.20f + 0.72f * intensity));

        color += new Vector3(Star(x * aspect, y, frame) * Smooth(0.1f, 0.9f, halo));

        // Rotate into the plane of the rings. The far arc disappears behind the planet.
        var u = dx * column.D - dy * column.C;
        var v = dy * column.D + dx * column.C;
        if (v < 0 && radius < 0.51f)
        {
            return color;
        }

        var ring = MathF.Sqrt(u * u + v * v * 17);
        var lit = 0.16f + 0.84f * Smooth(-0.45f, 0.68f, -u + 0.24f + 0.16f * frame.Cosine);
        var band = Smooth(0.64f, 0.66f, ring) * (1 - Smooth(0.908f, 0.915f, ring));
        var gap = Smooth(0.766f, 0.77f, ring) * (1 - Smooth(0.788f, 0.791f, ring));
        var texture = 0.44f + 0.055f * MathF.Cos(ring * 155) + 0.065f * Noise(ring * 165, 28);
        var reflection = Mix(colors.Midtone, colors.Highlight, lit * texture);
        color = Mix(color, reflection, (0.55f + 0.35f * lit) * band * (1 - gap * 0.9f));
        var light = Glow((ring - 0.65f) * 73) + 0.73f * Glow((ring - 0.766f) * 180)
            + 0.62f * Glow((ring - 0.911f) * 222) + 0.3f * Glow((ring - 0.95f) * 214);
        return Mix(color, colors.Highlight, lit * light);
    }

    private static float Star(float x, float y, in MotionFrame frame)
    {
        x *= 34;
        y *= 34;
        var cellX = (int)x;
        var cellY = (int)y;
        var light = Hash(cellX, cellY);
        if (light < 0.58f)
        {
            return 0;
        }

        var dx = x - cellX - 0.12f - 0.76f * Hash(cellX + 25, cellY);
        var dy = y - cellY - 0.12f - 0.76f * Hash(cellX, cellY + 17);
        var d = (dx * dx + dy * dy) * 1400;
        var pulse = d < 30 && frame.Amount > 0
            ? 1 + 0.72f * frame.Amount * MathF.Sin((1 + cellX % 3) * frame.Angle + 41 * light)
            : 1;
        return (light - 0.58f) * 530 * pulse / (1 + d * 1.8f);
    }

    private static float Terrain(float x, int seed)
    {
        var sum = 0f;
        var weight = 0.76f;
        var frequency = 4.8f;
        for (var i = 0; i < 8; i++)
        {
            sum += weight * Noise(x * frequency, seed + 23 * i);
            frequency *= 2.05f;
            weight *= 0.54f;
        }

        return sum;
    }

    private static float Noise(float x, int seed)
    {
        var cell = (int)MathF.Floor(x);
        var t = x - cell;
        return 2 * ((1 - t) * Hash(cell, seed) + t * Hash(cell + 1, seed)) - 1;
    }

    private static float Hash(int x, int y)
    {
        unchecked
        {
            uint n = (uint)x * 0x6c8e9cf5u + (uint)y * 0x1b873593u;
            n = (n ^ (n >> 16)) * 0x7feb352du;
            n = (n ^ (n >> 15)) * 0x846ca68bu;
            return (n ^ (n >> 16)) / (float)uint.MaxValue;
        }
    }

    private static float Glow(float distance) => 1 / (1 + distance * distance);

    private static float Smooth(float from, float to, float value)
    {
        var t = Math.Clamp((value - from) / (to - from), 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static Vector3 Mix(Vector3 left, Vector3 right, float amount) =>
        Vector3.Lerp(left, right, Math.Clamp(amount, 0, 1));

    private static int Pack(Vector3 value)
    {
        var rgb = Vector3.Clamp(value, Vector3.Zero, new Vector3(255));
        return unchecked((int)0xFF000000) | ((int)rgb.X << 16) | ((int)rgb.Y << 8) | (int)rgb.Z;
    }
}
