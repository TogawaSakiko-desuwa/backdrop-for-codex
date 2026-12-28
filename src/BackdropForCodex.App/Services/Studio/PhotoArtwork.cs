using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using BackdropForCodex.Core.Media;
using Imaging = Windows.Graphics.Imaging;

namespace BackdropForCodex.App.Services.Studio;

internal sealed partial class PhotoArtwork
{
    private readonly string _selectedPath;
    private readonly LocalFileIdentity _identity;
    private readonly Raster _original;

    private PhotoArtwork(string selectedPath, IDirectMediaLease source, Raster pixels)
    {
        _selectedPath = selectedPath;
        SourcePath = source.ResolvedPath;
        _identity = source.FileIdentity;
        _original = pixels;
    }

    internal string SourcePath { get; }

    internal LocalFileIdentity FileIdentity => _identity;

    internal bool IsOriginalPath(string fullPath) =>
        fullPath.Equals(SourcePath, StringComparison.OrdinalIgnoreCase) ||
        fullPath.Equals(_selectedPath, StringComparison.OrdinalIgnoreCase);

    internal ArtworkSize OriginalSize => new(_original.Width, _original.Height);

    internal static Task<PhotoArtwork> OpenAsync(string path, CancellationToken token) =>
        Task.Run(async () =>
        {
            if (!LocalMediaCatalog.IsSingleMediaFile(path) || LocalMediaCatalog.InferKind(path) != MediaKind.Image)
            {
                throw new InvalidDataException("Select a local PNG, JPEG or WebP image.");
            }

            var fullPath = Path.GetFullPath(path);
            const FileAttributes recallOnOpenOrRead = (FileAttributes)(0x40000 | 0x400000);
            if ((File.GetAttributes(fullPath) & recallOnOpenOrRead) != 0)
            {
                throw new InvalidDataException("The image must be available offline.");
            }

            var reference = new MediaReference { MediaId = Guid.CreateVersion7(), SourceIdentifier = fullPath };
            var reader = new PinnedReader();
            var provider = new LocalFileWallpaperSourceProvider(reader);
            try
            {
                await using var lease = await provider.AcquireDirectMediaLeaseAsync(reference, token).ConfigureAwait(false);
                var pixels = await reader.DecodeAsync(lease.Metadata, token).ConfigureAwait(false);
                return new PhotoArtwork(fullPath, lease, pixels);
            }
            catch (Exception error) when (error is COMException or NotSupportedException or ArgumentException or
                InvalidOperationException or OverflowException or FormatException or MediaReferenceValidationException)
            {
                token.ThrowIfCancellationRequested();
                throw new InvalidDataException("The image could not be decoded.", error);
            }
        }, token);

    internal Task<BitmapSource> RenderAsync(PhotoEdits edits, ArtworkSize target, CancellationToken token) =>
        Task.Run(() => Render(edits, target, token), token);

    internal Task ExportAsync(PhotoEdits edits, ArtworkSize target, string path, bool overwrite, CancellationToken token) =>
        Task.Run(() =>
        {
            if (!LocalMediaCatalog.IsLocalPath(path) || IsOriginalPath(Path.GetFullPath(path)))
            {
                throw new InvalidDataException("Save the edited image as a separate local PNG.");
            }

            // The stored identity also covers a renamed original, hard link or DOS alias.
            LocalFileExport.Write(path, ".png", overwrite, output =>
            {
                var bitmap = Render(edits, target, token);
                token.ThrowIfCancellationRequested();
                try
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    encoder.Save(output);
                }
                catch (Exception error) when (error is COMException or NotSupportedException or InvalidOperationException)
                {
                    throw new IOException("The PNG could not be encoded.", error);
                }
            }, token, protectedFile: _identity);
        }, token);

    // Decode from the exact stream validated by the local provider, while its lease
    // is alive. The editor keeps only the decoded snapshot, never a file handle.
    private sealed class PinnedReader : IMediaStreamInspector
    {
        private Stream? _stream;

        public async Task<MediaFileMetadata> InspectAsync(
            Stream mediaStream, string mediaName, CancellationToken cancellationToken = default)
        {
            var metadata = await new MediaFileInspector()
                .InspectAsync(mediaStream, mediaName, cancellationToken).ConfigureAwait(false);
            if (metadata.Kind != MediaKind.Image || IsAnimated(mediaStream, metadata.Format, cancellationToken))
            {
                throw new InvalidDataException("Only still images can be edited.");
            }

            mediaStream.Position = 0;
            _stream = mediaStream;
            return metadata;
        }

        internal async Task<Raster> DecodeAsync(MediaFileMetadata metadata, CancellationToken token)
        {
            using var input = _stream!.AsRandomAccessStream();
            var decoder = await Imaging.BitmapDecoder.CreateAsync(input).AsTask(token).ConfigureAwait(false);
            if (decoder.FrameCount != 1 || decoder.PixelWidth != metadata.PixelWidth ||
                decoder.PixelHeight != metadata.PixelHeight)
            {
                throw new InvalidDataException("Unexpected image dimensions or frame count.");
            }

            var width = checked((int)decoder.OrientedPixelWidth);
            var height = checked((int)decoder.OrientedPixelHeight);
            ValidateSize(new ArtworkSize(width, height));
            var data = await decoder.GetPixelDataAsync(
                Imaging.BitmapPixelFormat.Bgra8, Imaging.BitmapAlphaMode.Straight,
                new Imaging.BitmapTransform(), Imaging.ExifOrientationMode.RespectExifOrientation,
                Imaging.ColorManagementMode.ColorManageToSRgb).AsTask(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var pixels = data.DetachPixelData();
            if (pixels.Length != width * height * 4)
            {
                throw new InvalidDataException("Unexpected image stride.");
            }

            return new Raster(width, height, pixels);
        }

        // Some WIC codecs expose only the first frame of an animated container.
        private static bool IsAnimated(Stream stream, MediaFormat format, CancellationToken token)
        {
            Span<byte> chunk = stackalloc byte[8];
            if (format == MediaFormat.WebP)
            {
                stream.Position = 12;
                stream.ReadExactly(chunk);
                return chunk[..4].SequenceEqual("VP8X"u8) && (stream.ReadByte() & 2) != 0;
            }

            if (format == MediaFormat.Png)
            {
                stream.Position = 8;
                for (var i = 0; i < 4096; i++)
                {
                    token.ThrowIfCancellationRequested();
                    stream.ReadExactly(chunk);
                    var remaining = BinaryPrimitives.ReadUInt32BigEndian(chunk) + 4L;
                    if (remaining > stream.Length - stream.Position)
                    {
                        throw new InvalidDataException("Truncated PNG chunk.");
                    }

                    if (chunk[4..].SequenceEqual("IDAT"u8))
                    {
                        return false;
                    }

                    if (chunk[4..].SequenceEqual("acTL"u8))
                    {
                        return true;
                    }

                    stream.Position += remaining;
                }

                throw new InvalidDataException("Invalid PNG chunk table.");
            }

            return false;
        }
    }

    private static void ValidateSize(ArtworkSize size)
    {
        if (size.Width is <= 0 or > MediaFileInspector.MaximumImageDimension ||
            size.Height is <= 0 or > MediaFileInspector.MaximumImageDimension ||
            (long)size.Width * size.Height > MediaFileInspector.MaximumImagePixelCount)
        {
            throw new ArgumentOutOfRangeException(nameof(size));
        }
    }
}
