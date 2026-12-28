using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;
using BackdropForCodex.Core.Media;

namespace BackdropForCodex.App.Services.Studio;

internal static partial class VideoEditor
{
    internal static readonly TimeSpan PhotoDuration = TimeSpan.FromSeconds(6);

    // At the encoder's maximum 40 Mbps target this leaves room for rate
    // fluctuations and the MP4 container within the local 8 GiB media limit.
    internal static readonly TimeSpan MaximumDuration = TimeSpan.FromMinutes(20);
    internal static readonly TimeSpan MinimumDuration =
        TimeSpan.FromTicks(TimeSpan.TicksPerSecond / ArtworkMotion.FrameRate);

    private const int PreviewCacheBytes = 64 * 1024 * 1024;

    private static ArtworkSize FitBufferedPreview(ArtworkSize target, long count, int wanted)
    {
        var pixels = target.Width * target.Height;
        var available = PreviewCacheBytes / (pixels * sizeof(int));
        if (count <= available || available >= wanted)
        {
            return target;
        }

        var scale = Math.Sqrt(PreviewCacheBytes / ((double)pixels * sizeof(int) * wanted));
        return new ArtworkSize(Math.Max(1, (int)(target.Width * scale)), Math.Max(1, (int)(target.Height * scale)));
    }

    // Serialize work per source through the render step, including filmstrip
    // requests. A queued cancellation consumes no worker thread or decoded frame.
    private static readonly ConditionalWeakTable<VideoArtwork, SemaphoreSlim> FrameGates = new();
    private static readonly ConditionalWeakTable<VideoArtwork, FrameWindow> Previews = new();

    private static SemaphoreSlim Gate(VideoArtwork source) =>
        FrameGates.GetValue(source, static _ => new SemaphoreSlim(1, 1));

    internal static Task<BitmapSource> RenderAsync(
        VideoArtwork source, PhotoEdits edits, VideoEdits clip, TimeSpan position,
        ArtworkSize target, CancellationToken token, TimeSpan? focusPosition = null, bool playback = false) =>
        RenderPreviewAsync(source, edits, clip, position, target, focusPosition, playback, null, token);

    private static async Task<BitmapSource> RenderPreviewAsync(
        VideoArtwork source, PhotoEdits edits, VideoEdits clip, TimeSpan position,
        ArtworkSize target, TimeSpan? focusPosition, bool playback, FrameWindow? tail, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        edits.Validate();
        clip.Validate(source.Duration);
        var gate = Gate(source);
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                var window = playback ? Previews.GetValue(source, static _ => new FrameWindow(5)) : tail;
                return PhotoArtwork.Preview(target, pixels =>
                    DrawVideo(source, edits, clip, position, target, pixels, window, preview: true, focusPosition, token), token);
            }, token).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    internal static Task<BitmapSource> RenderAsync(
        PhotoArtwork source, PhotoEdits edits, VideoEdits clip, TimeSpan position,
        ArtworkSize target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        edits.Validate();
        clip.Validate(PhotoDuration);
        return Task.Run(() => PhotoArtwork.Preview(target, pixels =>
            DrawPhoto(source, edits, clip, position, target, pixels, token), token), token);
    }

    internal static async Task ExportAsync(
        VideoArtwork source, PhotoEdits edits, VideoEdits clip, ArtworkSize target,
        string destination, bool overwrite, IProgress<int>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ValidateExport(edits, clip, source.Duration, destination);
        if (Path.GetFullPath(destination).Equals(source.SourcePath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Save the edited video as a separate local MP4.");
        }

        var gate = Gate(source);
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var window = new FrameWindow(24);
            await ArtworkMovie.ExportFramesAsync(destination, target, clip.FrameCount, (index, pixels) =>
                DrawVideo(source, edits, clip, clip.SourceTime(index), target, pixels, window,
                    preview: false, focusPosition: null, token),
                overwrite, progress, token, source.FileIdentity).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    internal static Task ExportAsync(
        PhotoArtwork source, PhotoEdits edits, VideoEdits clip, ArtworkSize target,
        string destination, bool overwrite, IProgress<int>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ValidateExport(edits, clip, PhotoDuration, destination);
        if (source.IsOriginalPath(Path.GetFullPath(destination)))
        {
            throw new InvalidDataException("Save the animated photo as a separate local MP4.");
        }

        return ArtworkMovie.ExportFramesAsync(destination, target, clip.FrameCount, (index, pixels) =>
            DrawPhoto(source, edits, clip, clip.SourceTime(index), target, pixels, token),
            overwrite, progress, token, source.FileIdentity);
    }

    private static void ValidateExport(PhotoEdits edits, VideoEdits clip, TimeSpan duration, string destination)
    {
        edits.Validate();
        clip.Validate(duration);
        if (clip.Duration < MinimumDuration || clip.Duration > MaximumDuration)
        {
            throw new ArgumentOutOfRangeException(nameof(clip), "The output duration is outside the supported range.");
        }

        if (!LocalMediaCatalog.IsLocalPath(destination))
        {
            throw new InvalidDataException("Choose a local file for the edited movie.");
        }
    }
}
