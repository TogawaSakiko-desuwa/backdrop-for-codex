using System.IO;
using System.Runtime.InteropServices;
using BackdropForCodex.Core.Media;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace BackdropForCodex.App.Services.Studio;

/// <summary>Silent, seekable decoding from a local file pinned for the editor's lifetime.</summary>
internal sealed partial class VideoArtwork : IDisposable
{
    private const SourceReaderIndex Video = SourceReaderIndex.FirstVideoStream;
    private readonly IDirectMediaLease _lease;
    private readonly Stream _input;
    private readonly Lock _gate = new();
    private MFByteStream? _stream;
    private IMFSourceReader? _reader;
    private bool _started;
    private const int DefaultPreviewWorkers = 6;
    private int _previewWorkers = DefaultPreviewWorkers;
    private bool _advancedProcessing;
    private bool _advancedSupported;
    private volatile bool _closing;
    private bool _disposed;

    private VideoArtwork(IDirectMediaLease lease, Stream input)
    {
        _lease = lease;
        _input = input;
    }

    internal string SourcePath => _lease.ResolvedPath;
    internal LocalFileIdentity FileIdentity => _lease.FileIdentity;
    internal ArtworkSize OriginalSize { get; private set; }
    internal TimeSpan Duration { get; private set; }

    internal static Task<VideoArtwork> OpenAsync(string path, CancellationToken token) =>
        Task.Run(async () =>
        {
            if (!LocalMediaCatalog.IsSingleMediaFile(path) || LocalMediaCatalog.InferKind(path) != MediaKind.Video)
            {
                throw new InvalidDataException("Select a local MP4 or WebM video.");
            }

            var fullPath = Path.GetFullPath(path);
            const FileAttributes recallOnOpenOrRead = (FileAttributes)(0x40000 | 0x400000);
            if ((File.GetAttributes(fullPath) & recallOnOpenOrRead) != 0)
            {
                throw new InvalidDataException("The video must be available offline.");
            }

            var reference = new MediaReference { MediaId = Guid.CreateVersion7(), SourceIdentifier = fullPath };
            var input = new PinnedReader();
            var provider = new LocalFileWallpaperSourceProvider(input);
            VideoArtwork? video = null;
            try
            {
                var lease = await provider.AcquireDirectMediaLeaseAsync(reference, token).ConfigureAwait(false);
                video = new VideoArtwork(lease, input.Stream!);
                video.Initialize(token);
                // The compatible reader establishes the source orientation.
                // Keep rotated video on that path, and switch large unrotated
                // clips to the faster converter when their preview is requested.
                video._advancedSupported = video._rotation == 0 &&
                    Math.Max(video.OriginalSize.Width, video.OriginalSize.Height) >= 1920;
                token.ThrowIfCancellationRequested();
                var ready = video;
                video = null;
                return ready;
            }
            catch (Exception error) when (IsDecoderFailure(error))
            {
                token.ThrowIfCancellationRequested();
                throw new InvalidDataException("The local video could not be opened.", error);
            }
            finally
            {
                video?.Dispose();
            }
        }, token);

    internal byte[] ReadFrame(TimeSpan position, CancellationToken token, bool preview = true) =>
        WithFrame(position, null, preview, DefaultPreviewWorkers, raster => raster.Bytes.ToArray(), token);

    internal void DrawFrame(TimeSpan position, TimeSpan? exclusiveEnd, PhotoEdits edits,
        (double X, double Y) focus, ArtworkSize target, int[] pixels, bool preview, int speed, CancellationToken token)
    {
        // Fast 4K playback can require decoding ninety source frames per second.
        // Keep the lower memory budget for normal editing and small previews.
        var workers = preview && speed >= 200 && OriginalSize.Width * OriginalSize.Height >= 6_000_000
            ? Math.Clamp(Environment.ProcessorCount, DefaultPreviewWorkers, 10)
            : DefaultPreviewWorkers;
        WithFrame(position, exclusiveEnd, preview, workers, raster =>
        {
            PhotoArtwork.DrawVideoFrame(raster, edits, focus, target, pixels, token);
            return true;
        }, token);
    }

    private T WithFrame<T>(TimeSpan position, TimeSpan? exclusiveEnd, bool preview, int workers,
        Func<PhotoArtwork.Raster, T> draw, CancellationToken token)
    {
        while (!_gate.TryEnter(30))
        {
            token.ThrowIfCancellationRequested();
        }

        try
        {
            CheckCancellation(token);
            return draw(ReadRaster(position, exclusiveEnd, preview, workers, token));
        }
        finally
        {
            _gate.Exit();
        }
    }

    private void SelectReader(bool preview, int workers, CancellationToken token)
    {
        var advanced = preview && _advancedSupported;
        if (_reader is null || advanced != _advancedProcessing || (advanced && workers != _previewWorkers))
        {
            // Preview can use the faster color converter. Switch back to the
            // original full-resolution conversion for the entire export.
            ReleaseReader();
            _advancedProcessing = advanced;
            _previewWorkers = workers;
            _seekable = true;
            Initialize(token);
        }
    }

    private PhotoArtwork.Raster ReadRaster(TimeSpan position, TimeSpan? exclusiveEnd, bool preview,
        int workers, CancellationToken token)
    {
        var last = Math.Min(exclusiveEnd?.Ticks ?? Duration.Ticks, Duration.Ticks) - 1;
        var ticks = Math.Clamp(position.Ticks, 0, last);
        var latestSample = Math.Min(ticks + 1, last);
        try
        {
            SelectReader(preview, workers, token);
            try
            {
                return Decode(ticks, latestSample, token);
            }
            catch (Exception error) when (_advancedProcessing && (IsDecoderFailure(error) || error is InvalidDataException))
            {
                UseCompatibleReader(token);
                return Decode(ticks, latestSample, token);
            }
        }
        catch (Exception error) when (IsDecoderFailure(error))
        {
            CheckCancellation(token);
            throw new InvalidDataException("The video frame could not be decoded.", error);
        }
    }

    private static bool IsDecoderFailure(Exception error) => error is
        SharpGenException or COMException or InvalidOperationException or ArgumentException or OverflowException or
        NotSupportedException or FormatException or MediaReferenceValidationException or DllNotFoundException or
        EntryPointNotFoundException;

    private void CheckCancellation(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_closing)
        {
            throw new OperationCanceledException("The video has been closed.", token);
        }
    }

    private void Initialize(CancellationToken token)
    {
        CheckCancellation(token);
        if (!_started)
        {
            MediaFactory.MFStartup(false).CheckError();
            _started = true;
        }

        try
        {
            CreateReader(token);
        }
        catch (Exception error) when (_advancedProcessing && (IsDecoderFailure(error) || error is InvalidDataException))
        {
            UseCompatibleReader(token);
        }
    }

    private void UseCompatibleReader(CancellationToken token)
    {
        CheckCancellation(token);
        ReleaseReader();
        _advancedSupported = false;
        _advancedProcessing = false;
        _seekable = true;
        CreateReader(token);
    }

    private void CreateReader(CancellationToken token)
    {
        _input.Position = 0;
        _stream = new MFByteStream(_input, disposeStream: false);
        try
        {
            using var options = MediaFactory.MFCreateAttributes(1);
            // Keep the source dimensions and timestamps on both RGB paths.
            options.Set(_advancedProcessing ? SourceReaderAttributeKeys.EnableAdvancedVideoProcessing
                : SourceReaderAttributeKeys.EnableVideoProcessing, 1u).CheckError();
            _reader = MediaFactory.MFCreateSourceReaderFromByteStream(_stream, options);
            _reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
            _reader.SetStreamSelection(Video, true);
            var duration = _reader.GetPresentationAttribute(SourceReaderIndex.MediaSource,
                PresentationDescriptionAttributeKeys.Duration);
            if (duration.Value is not ulong ticks || ticks is 0 or > long.MaxValue)
            {
                throw new InvalidDataException("The video has no valid duration.");
            }

            Duration = TimeSpan.FromTicks((long)ticks);
            using var native = _reader.GetNativeMediaType(Video, 0);
            CheckSize(native);
            _ = native.GetUInt32(MediaTypeAttributeKeys.VideoRotation, out var rotation);
            using var output = MediaFactory.MFCreateMediaType();
            output.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video).CheckError();
            output.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Rgb32).CheckError();
            _reader.SetCurrentMediaType(Video, output);
            ConfigureOutput(rotation);
            if (_advancedProcessing)
            {
                ConfigurePreviewTransforms(_reader, native);
            }

            _ended = false;
            BeginReading(token);
        }
        catch
        {
            ReleaseReader();
            throw;
        }
    }

    // H.264 decoders may retain several full-resolution surfaces per
    // worker. Keep preview memory independent of very high core counts.
    // CODECAPI_AVDecNumWorkerThreads (codecapi.h), optional on third-party MFTs.
    private static readonly Guid DecoderWorkerCount = new("9561C3E8-EA9E-4435-9B1E-A93E691894D8");

    private void ConfigurePreviewTransforms(IMFSourceReader reader, IMFMediaType native)
    {
        using var extended = reader.QueryInterface<IMFSourceReaderEx>();
        for (var index = 0; ; index++)
        {
            extended.GetTransformForStream((int)Video, index, out var category, out var transform);
            using (transform)
            {
                if (transform is null)
                {
                    break;
                }

                if (category == TransformCategoryGuids.VideoProcessor)
                {
                    // The playback clock samples the original PTS itself. A
                    // second, fixed-rate clock in the processor re-anchors on
                    // every seek and can pick a different frame for a dissolve.
                    using var attributes = transform.Attributes;
                    attributes?.Set(MediaAttributeKeys.XvpDisableFrcGuid, 1u).CheckError();
                }
                else if (category == TransformCategoryGuids.VideoDecoder && Environment.ProcessorCount >= 4 &&
                    _width * _height >= 1920 * 1080 && native.GetGUID(MediaTypeAttributeKeys.Subtype) == VideoFormatGuids.H264)
                {
                    LimitPreviewWorkers(transform, _previewWorkers);
                }
            }
        }
    }

    private static void LimitPreviewWorkers(IMFTransform decoder, int workers)
    {
        try
        {
            using var attributes = decoder.Attributes;
            if (attributes is not null && attributes.GetUInt32(DecoderWorkerCount, out var current).Success &&
                (current < 2 || current > workers))
            {
                _ = attributes.Set(DecoderWorkerCount, (uint)Math.Min(workers, Environment.ProcessorCount));
            }
        }
        catch (Exception error) when (IsDecoderFailure(error))
        {
            // Preserve the decoder's defaults when the optional control is unavailable.
        }
    }

    private void ReleaseReader()
    {
        ReleaseFrames();
        _reader?.Dispose();
        _reader = null;
        _stream?.Dispose();
        _stream = null;
    }

    public void Dispose()
    {
        _closing = true;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                ReleaseReader();
                _raster = null;
            }
            finally
            {
                if (_started)
                {
                    _ = MediaFactory.MFShutdown();
                    _started = false;
                }

                _lease.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
    }

    // Pass the provider's pinned stream directly to MF. No path or URL is
    // reopened between validation and the decoder reading a sample.
    private sealed class PinnedReader : IMediaStreamInspector
    {
        internal Stream? Stream { get; private set; }

        public async Task<MediaFileMetadata> InspectAsync(
            Stream mediaStream, string mediaName, CancellationToken cancellationToken = default)
        {
            var metadata = await new MediaFileInspector()
                .InspectAsync(mediaStream, mediaName, cancellationToken).ConfigureAwait(false);
            if (metadata.Format is not (MediaFormat.Mp4 or MediaFormat.WebM))
            {
                throw new InvalidDataException("Unsupported video format.");
            }

            mediaStream.Position = 0;
            Stream = mediaStream;
            return metadata;
        }
    }
}
