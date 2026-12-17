using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BackdropForCodex.Core.Media;

namespace BackdropForCodex.App.Services.Media;

/// <summary>
/// Renders one still frame from a validated local video for rail thumbnails. Frames are
/// produced on the UI thread through WPF's own media pipeline, one video at a time, and kept
/// in a small in-memory cache. Nothing is written to disk.
/// </summary>
internal static class LocalVideoThumbnailCache
{
    private const int MaximumCachedItems = 32;
    private const int MaximumPreviewSide = 240;
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan FrameSettleDelay = TimeSpan.FromMilliseconds(320);
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly object CacheGate = new();
    private static readonly LocalThumbnailCache<CachedFrame> Cache = new(MaximumCachedItems);

    internal static void Clear()
    {
        lock (CacheGate)
        {
            Cache.Clear();
        }
    }

    public static bool SupportsPath(string? path) =>
        path is not null && LocalMediaCatalog.InferKind(path) == MediaKind.Video;

    public static async Task<BitmapSource?> LoadAsync(
        string path,
        ISafeMediaPreviewService previewMedia,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(previewMedia);
        cancellationToken.ThrowIfCancellationRequested();
        var fullPath = Path.GetFullPath(path);
        if (GetCached(fullPath) is { } current)
        {
            return current.Image;
        }

        await Gate.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            if (GetCached(fullPath) is { } cached)
            {
                return cached.Image;
            }

            BitmapSource? frame = null;
            var generation = MediaThumbnailInvalidationHub.ObserveSource(fullPath);
            try
            {
                // Validate off the dispatcher, then keep the lease until the player closes,
                // including when the item scrolls out of view.
                using var lease = await Task.Run(() => previewMedia.Acquire(fullPath), cancellationToken)
                    .ConfigureAwait(true);
                cancellationToken.ThrowIfCancellationRequested();
                generation = MediaThumbnailInvalidationHub.ObserveSource(fullPath);
                if (lease.Metadata.Kind == MediaKind.Video)
                {
                    frame = await RenderFrameAsync(lease, cancellationToken).ConfigureAwait(true);
                }
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // A still frame is optional; the caller keeps its video glyph.
            }

            cancellationToken.ThrowIfCancellationRequested();
            lock (CacheGate)
            {
                Cache.Set(fullPath, new CachedFrame(generation, frame, Environment.TickCount64));
            }

            return frame;
        }
        finally
        {
            _ = Gate.Release();
        }
    }

    private static CachedFrame? GetCached(string path)
    {
        var generation = MediaThumbnailInvalidationHub.ObserveSource(path);
        lock (CacheGate)
        {
            var cached = Cache.Get(path);
            if (cached is null || cached.Generation != generation ||
                (cached.Image is null && Environment.TickCount64 - cached.CreatedAt >= 5_000))
            {
                return null;
            }

            return cached;
        }
    }

    private sealed record CachedFrame(long Generation, BitmapSource? Image, long CreatedAt);

    private static async Task<BitmapSource?> RenderFrameAsync(
        ISafeMediaPreviewLease lease,
        CancellationToken cancellationToken)
    {
        var source = lease.CreateVideoSource();
        var player = new MediaPlayer
        {
            ScrubbingEnabled = true,
            IsMuted = true,
            Volume = 0,
        };
        var opened = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        player.MediaOpened += (_, _) => opened.TrySetResult(true);
        player.MediaFailed += (_, _) => opened.TrySetResult(false);
        try
        {
            player.Open(source);
            if (!await opened.Task.WaitAsync(OpenTimeout, cancellationToken).ConfigureAwait(true))
            {
                return null;
            }

            var width = player.NaturalVideoWidth;
            var height = player.NaturalVideoHeight;
            if (width <= 0 || height <= 0)
            {
                return null;
            }

            // Skip the first frames, which are often a fade from black.
            var seek = TimeSpan.FromSeconds(1);
            if (player.NaturalDuration.HasTimeSpan)
            {
                var duration = player.NaturalDuration.TimeSpan;
                seek = TimeSpan.FromTicks(
                    Math.Min(seek.Ticks, Math.Max(0, duration.Ticks / 10)));
            }

            player.Position = seek;
            await Task.Delay(FrameSettleDelay, cancellationToken).ConfigureAwait(true);

            var scale = (double)MaximumPreviewSide / Math.Max(width, height);
            var targetWidth = Math.Max(1, (int)Math.Round(width * scale));
            var targetHeight = Math.Max(1, (int)Math.Round(height * scale));
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.DrawVideo(player, new Rect(0, 0, targetWidth, targetHeight));
            }

            var bitmap = new RenderTargetBitmap(
                targetWidth,
                targetHeight,
                96,
                96,
                PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }
        finally
        {
            player.Close();
        }
    }
}
