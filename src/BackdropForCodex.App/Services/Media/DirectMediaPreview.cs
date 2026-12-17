using System.Windows.Media.Imaging;
using BackdropForCodex.Core.Media;

namespace BackdropForCodex.App.Services.Media;

/// <summary>Serializes large decodes across the workbench and gallery. Only video retains its lease.</summary>
internal sealed class DirectMediaPreview : IDisposable
{
    private const int GallerySide = 2048;
    private static readonly SemaphoreSlim Decoder = new(1, 1);
    private ISafeMediaPreviewLease? _retained;

    private DirectMediaPreview(MediaFileMetadata metadata)
    {
        Metadata = metadata;
    }

    public MediaFileMetadata Metadata { get; }

    public BitmapSource? Image { get; private init; }

    public Uri? Video { get; private init; }

    public static Task<DirectMediaPreview> ReadAsync(
        ISafeMediaPreviewService preview,
        LocalMediaEntry entry,
        bool large,
        CancellationToken cancellationToken) =>
        ReadAsync(preview, new MediaReference
        {
            MediaId = Guid.CreateVersion7(),
            SourceKind = MediaSourceKind.LocalFile,
            SourceIdentifier = entry.Path,
            LastKnownKind = entry.Kind,
        }, large ? GallerySide : 0, cancellationToken);

    public static async Task<DirectMediaPreview> ReadAsync(
        ISafeMediaPreviewService preview,
        MediaReference reference,
        int maximumSide,
        CancellationToken cancellationToken)
    {
        await Decoder.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // A provider can complete synchronously. Header reads, WIC decode and
            // freezing the bitmap all belong on the worker.
            return await Task.Run(
                () => ReadCoreAsync(preview, reference, maximumSide, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _ = Decoder.Release();
        }
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _retained, null)?.Dispose();
    }

    private static async Task<DirectMediaPreview> ReadCoreAsync(
        ISafeMediaPreviewService preview,
        MediaReference reference,
        int maximumSide,
        CancellationToken cancellationToken)
    {
        var lease = await preview.AcquireAsync(reference, cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var metadata = lease.Metadata;
            if (metadata.Kind != reference.LastKnownKind)
            {
                throw new MediaValidationException("The selected media type changed.");
            }

            if (maximumSide == 0)
            {
                return new DirectMediaPreview(metadata);
            }

            if (metadata.Kind == MediaKind.Video)
            {
                var source = new DirectMediaPreview(metadata)
                {
                    Video = lease.CreateVideoSource(),
                    _retained = lease,
                };
                lease = null;
                return source;
            }

            var bitmap = lease.LoadBitmap(maximumSide);
            if (!bitmap.IsFrozen)
            {
                bitmap.Freeze();
            }

            cancellationToken.ThrowIfCancellationRequested();
            return new DirectMediaPreview(metadata) { Image = bitmap };
        }
        finally
        {
            lease?.Dispose();
        }
    }
}
