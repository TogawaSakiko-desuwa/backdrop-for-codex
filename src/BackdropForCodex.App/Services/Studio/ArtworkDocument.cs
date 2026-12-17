using System.Buffers.Binary;
using System.IO;
using System.Text;
using BackdropForCodex.Core.Media;

namespace BackdropForCodex.App.Services.Studio;

/// <summary>Optional, non-executable settings embedded in the studio's own PNG files.</summary>
internal readonly record struct ArtworkDocument(ArtworkRecipe Recipe, ArtworkSize Size)
{
    // The WIC encoder puts our tEXt before the first IDAT. Ignore metadata from
    // other editors, late chunks, compressed text and arbitrary canvas sizes.
    private const int MaximumHeader = 2048;

    internal static Task<ArtworkDocument?> TryOpenAsync(
        MediaReference? reference, CancellationToken cancellationToken = default)
    {
        if (reference is not { SourceKind: MediaSourceKind.LocalFile, LastKnownKind: MediaKind.Image } ||
            !Path.GetExtension(reference.SourceIdentifier).Equals(".png", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult<ArtworkDocument?>(null);
        }

        return Task.Run(async () =>
        {
            var reader = new Inspector();
            var provider = new LocalFileWallpaperSourceProvider(reader);
            try
            {
                await using var lease = await provider.AcquireDirectMediaLeaseAsync(reference, cancellationToken)
                    .ConfigureAwait(false);
                return reader.Document;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                ArgumentException or MediaReferenceValidationException or NotSupportedException)
            {
                // An unavailable file should not prevent opening a new design.
                return null;
            }
        }, cancellationToken);
    }

    internal static ArtworkRecipe? ReadRecipe(ReadOnlySpan<byte> header)
    {
        header = header[..Math.Min(header.Length, MaximumHeader)];
        if (!MediaFileInspector.TryDetectFormat(header, out var format) || format != MediaFormat.Png)
        {
            return null;
        }

        var chunks = header[8..];
        while (chunks.Length >= 12)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(chunks);
            if (length > chunks.Length - 12)
            {
                break;
            }

            var kind = chunks.Slice(4, 4);
            if (kind.SequenceEqual("IDAT"u8) || kind.SequenceEqual("IEND"u8))
            {
                break;
            }

            var data = chunks.Slice(8, (int)length);
            if (kind.SequenceEqual("tEXt"u8) && data.Length <= 40 && data.StartsWith("Backdrop\0"u8))
            {
                var expected = BinaryPrimitives.ReadUInt32BigEndian(chunks[(8 + data.Length)..]);
                if (Checksum(chunks.Slice(4, 4 + data.Length)) != expected)
                {
                    return null;
                }

                return ArtworkRecipe.Decode(Encoding.ASCII.GetString(data["Backdrop\0"u8.Length..]));
            }

            chunks = chunks[(12 + data.Length)..];
        }

        return null;
    }

    // PNG CRC-32 over the 4-byte type and a single short text payload.
    private static uint Checksum(ReadOnlySpan<byte> bytes)
    {
        var crc = uint.MaxValue;
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) == 0 ? crc >> 1 : (crc >> 1) ^ 0xEDB88320U;
            }
        }

        return ~crc;
    }

    private sealed class Inspector : IMediaStreamInspector
    {
        public ArtworkDocument? Document { get; private set; }

        public async Task<MediaFileMetadata> InspectAsync(
            Stream mediaStream, string mediaName, CancellationToken cancellationToken = default)
        {
            var metadata = await new MediaFileInspector()
                .InspectAsync(mediaStream, mediaName, cancellationToken).ConfigureAwait(false);
            if (metadata is { Format: MediaFormat.Png, PixelWidth: { } width, PixelHeight: { } height } &&
                ArtworkSize.Sizes.Contains(new ArtworkSize(width, height)))
            {
                var header = new byte[(int)Math.Min(metadata.ContentLength, MaximumHeader)];
                mediaStream.Position = 0;
                await mediaStream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
                if (ReadRecipe(header) is { } recipe)
                {
                    Document = new ArtworkDocument(recipe, new ArtworkSize(width, height));
                }
            }

            return metadata;
        }
    }
}
