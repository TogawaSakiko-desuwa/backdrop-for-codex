namespace BackdropForCodex.App.Services.Studio;

internal sealed partial class PhotoArtwork
{
    internal void DrawMotionFrame(PhotoEdits edits, VideoEdits clip, TimeSpan position,
        ArtworkSize target, int[] pixels, CancellationToken token)
    {
        var focus = clip.FocusAt(edits, position);
        var phase = Math.Clamp((position - clip.Start) / (clip.End - clip.Start), 0, 1);
        var amount = clip.Strength / 100d;
        double zoom = 1;
        switch (clip.Effect)
        {
            case PhotoEffect.Push:
                // Advance slowly, then pull back to the initial view before the loop.
                var progress = phase < .7 ? phase / .7 : (1 - phase) / .3;
                zoom += .35 * amount * (.5 - .5 * Math.Cos(Math.PI * progress));
                break;
            case PhotoEffect.Breathe:
                zoom += .095 * amount * (.5 - .5 * Math.Cos(2 * Math.Tau * phase));
                break;
            case PhotoEffect.Pan:
                zoom += .25 * amount;
                if (!clip.MoveFocus && clip.Keyframes is not { Length: > 0 })
                {
                    var travel = Math.Sin(Math.Tau * phase) * Math.Sqrt(amount);
                    focus.X += travel * (travel > 0 ? 100 - focus.X : focus.X);
                }

                break;
        }

        // Keep the scale continuous. Rounding a slow zoom to integer percentages
        // makes even a 24 fps clip appear to advance in a handful of jumps.
        Draw(_original, edits, focus, target, pixels, token, zoom);
        FlattenAlpha(pixels, target.Width * target.Height, token);
    }

    // H.264 has no transparency. Use the same black matte for the preview
    // and movie, including the RGB values hidden under transparent PNG pixels.
    private static void FlattenAlpha(int[] pixels, int count, CancellationToken token)
    {
        for (var i = 0; i < count; i++)
        {
            if ((i & 0xffff) == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            var pixel = pixels[i];
            var alpha = (int)((uint)pixel >> 24);
            if (alpha < 255)
            {
                var red = ((pixel >> 16) & 255) * alpha / 255;
                var green = ((pixel >> 8) & 255) * alpha / 255;
                var blue = (pixel & 255) * alpha / 255;
                pixels[i] = unchecked((int)0xff000000) | (red << 16) | (green << 8) | blue;
            }
        }
    }
}
