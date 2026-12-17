using System.Globalization;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BackdropForCodex.App.Converters;
using BackdropForCodex.Core.Media;

namespace BackdropForCodex.App.Services.Media;

/// <summary>Limits background reads across the gallery, profile cards and recent items.</summary>
internal sealed class MediaThumbnailLoader(
    IWallpaperThumbnailPreviewService provider,
    ISafeMediaPreviewService preview)
{
    internal const int ParallelReads = 3;
    private const int DecodePixelWidth = 240;
    private static readonly SemaphoreSlim Readers = new(ParallelReads, ParallelReads);
    private MediaThumbnailConverter _images = new(preview);

    internal void ClearImages() => Interlocked.Exchange(ref _images, new MediaThumbnailConverter(preview));

    public static MediaThumbnailLoader Shared { get; } =
        new(AppWallpaperSources.Thumbnails, AppWallpaperSources.Preview);

    public async Task<BitmapSource?> LoadAsync(
        MediaReference? reference,
        string? localPath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var readProvider = reference is { SourceKind: not MediaSourceKind.LocalFile };
        var video = LocalVideoThumbnailCache.SupportsPath(localPath);
        var images = Volatile.Read(ref _images);
        if (readProvider || (!video && !string.IsNullOrEmpty(localPath)))
        {
            await Readers.WaitAsync(cancellationToken).ConfigureAwait(true);
            try
            {
                // Providers may complete synchronously before decoding, so move the entire
                // operation off the dispatcher. Only frozen images cross back to the UI.
                var image = await Task.Run(async () =>
                {
                    if (readProvider)
                    {
                        var supplied = await provider.LoadAsync(reference!, DecodePixelWidth, cancellationToken)
                            .ConfigureAwait(false);
                        if (supplied is not null)
                        {
                            return supplied;
                        }
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    return !video && !string.IsNullOrEmpty(localPath)
                        ? images.Convert(localPath, typeof(ImageSource), string.Empty, CultureInfo.InvariantCulture)
                            as BitmapSource
                        : null;
                }, cancellationToken).ConfigureAwait(true);
                cancellationToken.ThrowIfCancellationRequested();
                if (image is not null)
                {
                    return image;
                }
            }
            finally
            {
                _ = Readers.Release();
            }
        }

        return video
            ? await LocalVideoThumbnailCache.LoadAsync(localPath!, preview, cancellationToken)
                .ConfigureAwait(true)
            : null;
    }
}
