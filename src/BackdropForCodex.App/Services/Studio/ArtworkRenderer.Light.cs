using System.Numerics;

namespace BackdropForCodex.App.Services.Studio;

internal static partial class ArtworkRenderer
{
    // A continuous mesh rotated around the brightest part of the composition.
    // Two scales of curvature form broad pools of colour and fine luminous folds.
    private static Vector3 Bloom(in Column column, float y, float aspect, in ArtworkColors colors)
    {
        var x = (column.X - column.Center) * aspect;
        var h = y - column.Level;
        var d = x * x + h * h;
        var angle = 2.9f * Glow(d * 5) + column.B;
        var (sine, cosine) = MathF.SinCos(angle);
        var u = x * cosine + h * sine;
        var v = h * cosine - x * sine;
        var fold = v + 0.135f * MathF.Sin(4.5f * u + column.B)
            + 0.08f * (column.C * u + column.D * v);
        var t = u * 0.7f - v * 0.3f + column.A;
        var color = Mix(colors.Ink, colors.Shadow, Smooth(-0.36f, 0.32f, t));
        color = Mix(color, colors.Midtone, Glow(fold * 3.5f) * Glow(u * 1.22f));
        color = Mix(color, colors.Accent, Smooth(-0.42f, 0.32f, fold) * Glow((u - 0.12f) * 1.8f));
        color = Mix(color, colors.Highlight, 0.80f * Glow((fold - 0.22f) * 7) * Glow(u * 4.35f));

        var trail = u + 0.17f * MathF.Cos(5 * v - column.B) - 0.31f;
        var light = Mix(colors.Accent, colors.Highlight, Smooth(-0.5f, 0.46f, v));
        color = Mix(color, colors.Shadow, 0.61f * Glow((trail - 0.15f) * 7));
        color = Mix(color, light, 0.68f * Glow(trail * 8) * Glow((v + 0.32f) * 1.75f));
        var edge = fold + 0.13f + 0.1f * u;
        var sheen = Glow((u + 0.09f) * 4.5f);
        color = Mix(color, colors.Highlight, sheen * (0.41f * Glow(16 * edge) + 0.39f * Glow(62 * edge)));
        color = Mix(color, colors.Ink, Glow((fold + 0.31f) * 5) * Glow((u + 0.26f) * 3) * 0.56f);
        var veil = fold - 0.3f + 0.09f * MathF.Sin(4 * u);
        return Mix(color, colors.Midtone, Glow(7 * veil) * Smooth(0, 0.4f, -u));
    }

    private static Vector3 Prism(in Column column, float y, float aspect, in ArtworkColors colors, in MotionFrame frame)
    {
        var dx = (column.X - column.Center) * aspect;
        var dy = y - column.Level;
        var across = dx - column.C * dy + 0.105f;
        var edge = across + column.D * 0.27f;
        var glass = edge < 0;
        var bend = 0f;
        var rim = 0f;
        if (glass)
        {
            // The flutes share a plane, with a rounded crown and a narrow bevel.
            var groove = edge * 24;
            var normal = 2 * (groove - MathF.Floor(groove)) - 1;
            var z = MathF.Sqrt(MathF.Max(0, 1 - normal * normal));
            bend = normal * (0.12f + 0.05f * z) * Smooth(0, 0.44f, z);
            rim = Glow((normal + 0.88f) * 8) + Glow((normal - 0.73f) * 4) * 0.47f;
        }

        var u = dx + bend + frame.Sine * 0.072f;
        var v = dy + bend * 0.5f - frame.Cosine * 0.061f;
        var r = MathF.Sqrt(u * u + v * v);
        var color = Mix(colors.Ink, colors.Shadow, Smooth(-0.49f, 0.42f, v + 0.34f * u));
        color = Mix(color, colors.Midtone, Glow((r - 0.36f) * 4.8f) * 0.75f);
        color = Mix(color, colors.Accent, 0.65f * Glow((r - 0.42f) * 13) * Smooth(0, 0.46f, v - u));
        var lit = Smooth(-0.33f, 0.31f, 0.73f * u - v + frame.Swell * 0.14f);
        var ball = Mix(colors.Ink, colors.Midtone, 0.13f + 0.76f * lit);
        var arc = r - 0.36f;
        ball = Mix(ball, colors.Shadow, 0.68f * Glow((u - 0.15f + 0.64f * v) * 6.2f));
        ball = Mix(ball, colors.Accent, 0.92f * Glow(arc * 8.1f) * lit);
        ball = Mix(ball, colors.Highlight, 0.82f * Glow(arc * 23) * lit);
        ball = Mix(ball, colors.Accent, 0.82f * Glow((arc + 0.027f) * 19) * (1 - lit));
        color = Mix(color, ball, 1 - Smooth(-0.001f, 0.001f, arc));
        color = Mix(color, colors.Highlight, Glow(arc * 240) * (0.4f + 0.6f * lit));
        if (glass)
        {
            color = Mix(color, colors.Shadow, 0.28f - bend);
            color = Mix(color, colors.Highlight, 0.07f + 0.34f * rim);
        }

        color = Mix(color, colors.Highlight, 0.6f * Glow(edge * 690));
        return Pearl(color, (column.X - column.A) * aspect, y - column.B, colors);
    }

    private static Vector3 Pearl(Vector3 background, float x, float y, in ArtworkColors colors)
    {
        var r = MathF.Sqrt(x * x + y * y);
        var edge = r - 0.133f;
        var shadow = Glow((x + 0.048f) * 8) * Glow((y - 0.09f) * 11);
        background = Mix(background, colors.Ink, 0.66f * shadow);
        if (edge > 0.001f)
        {
            return background;
        }

        var light = Smooth(-0.13f, 0.14f, x - y);
        var color = Mix(colors.Ink, colors.Midtone, light);
        color = Mix(color, colors.Accent, Glow((r - 0.11f) * 18) * (1 - light));
        color = Mix(color, colors.Highlight, light * Glow((x - y - 0.152f) * 24));
        color = Mix(color, colors.Highlight, Glow(370 * edge) * 0.84f);
        return Mix(background, color, 1 - Smooth(-0.001f, 0.001f, edge));
    }
}
