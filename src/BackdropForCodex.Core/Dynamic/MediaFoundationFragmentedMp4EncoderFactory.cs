using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.MediaFoundation;
using Windows.Graphics.DirectX.Direct3D11;

namespace BackdropForCodex.Core.Dynamic;

internal enum MediaFoundationEncodingMode
{
    FixedGop,
    RequestKeyFrames,
    SystemEncoder,
}

/// <summary>
/// Creates hardware-preferred H.264 encoders backed by the Windows Media Foundation platform.
/// </summary>
public sealed class MediaFoundationFragmentedMp4EncoderFactory :
    IFragmentedMp4WallpaperEncoderFactory
{
    // A device rejecting 1440p60 may still support 1440p30 or 1080p in hardware.
    private readonly int[] _modesByLevel = new int[byte.MaxValue + 1];

    internal MediaFoundationEncodingMode Mode => ModeFor(40);

    internal MediaFoundationEncodingMode ModeFor(byte level) =>
        (MediaFoundationEncodingMode)Volatile.Read(ref _modesByLevel[level]);

    // Drivers can accept a GOP hint but silently ignore it. Try explicit IDRs before
    // falling back to the system encoder on a lower render tier. A stream keeps one
    // mode for its lifetime so a new codec configuration gets its own MP4 init segment.
    internal DynamicWallpaperUnavailableException RejectMode(
        MediaFoundationEncodingMode rejected,
        Exception? cause = null,
        byte level = 40)
    {
        var next = rejected == MediaFoundationEncodingMode.FixedGop
            ? MediaFoundationEncodingMode.RequestKeyFrames
            : MediaFoundationEncodingMode.SystemEncoder;
        Interlocked.CompareExchange(ref _modesByLevel[level], (int)next, (int)rejected);
        var reason = rejected == MediaFoundationEncodingMode.FixedGop
            ? DynamicWallpaperCapabilityReasonCode.EncodingFailed
            : DynamicWallpaperCapabilityReasonCode.CodecUnavailable;
        return cause is null
            ? new DynamicWallpaperUnavailableException(reason)
            : new DynamicWallpaperUnavailableException(reason, cause);
    }

    internal DynamicWallpaperUnavailableException RepeatedGroupTimeout(
        MediaFoundationEncodingMode mode,
        H264StreamFormat format,
        bool deliveredLiveGroup) =>
        // Once the hardware has produced a valid cut without finalization, two
        // missed deadlines signal sustained overload.
        // Descend one tier without blacklisting that codec for the session.
        format.RequiresHardware && deliveredLiveGroup
            ? new(DynamicWallpaperCapabilityReasonCode.SustainedStreamBackpressure)
            : RejectMode(mode, level: format.Level);

    private static bool IsCodecConfigurationFailure(Exception exception) =>
        exception is SharpGenException or COMException or NotSupportedException;

    internal T CreateUnpreparedWriter<T>(
        H264StreamFormat format,
        MediaFoundationEncodingMode mode,
        bool failedPrefetch,
        Func<bool, T> create)
    {
        // Hardware tiers use the same one-second cadence throughout. Avoid a
        // second hardware activation that can outlast the startup fragment.
        if (format.RequiresHardware || failedPrefetch)
        {
            try
            {
                return create(true);
            }
            catch (Exception exception) when (IsCodecConfigurationFailure(exception))
            {
                if (failedPrefetch)
                {
                    // The startup writer worked, but the live configuration
                    // failed both during prefetch and again with the device free.
                    throw RejectMode(mode, exception, format.Level);
                }

                // A transient device error can also fail initial activation.
                // Retry with the plain startup writer before changing modes.
            }
        }

        return create(false);
    }

    public ValueTask<DynamicWallpaperCapability> ProbeAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ||
            RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            return ValueTask.FromResult(DynamicWallpaperCapability.Unavailable(
                DynamicWallpaperCapabilityReasonCode.UnsupportedOperatingSystem));
        }

        try
        {
            using var lifetime = MediaFoundationLifetime.Acquire();
            return ValueTask.FromResult(MediaFoundationHardwareProbe.HasHardwareH264Encoder()
                ? DynamicWallpaperCapability.Available()
                : DynamicWallpaperCapability.Unavailable(
                    DynamicWallpaperCapabilityReasonCode.HardwareEncoderUnavailable));
        }
        catch (Exception exception) when (
            exception is COMException or
                DllNotFoundException or
                EntryPointNotFoundException or
                PlatformNotSupportedException)
        {
            return ValueTask.FromResult(DynamicWallpaperCapability.Unavailable(
                DynamicWallpaperCapabilityReasonCode.CodecUnavailable));
        }
    }

    public async ValueTask<IFragmentedMp4WallpaperEncoder> StartAsync(
        EncodedWallpaperStreamDescriptor descriptor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        cancellationToken.ThrowIfCancellationRequested();
        if (H264StreamFormat.Match(descriptor) is not { } format)
        {
            throw new DynamicWallpaperUnavailableException(
                DynamicWallpaperCapabilityReasonCode.CodecUnavailable);
        }

        var mode = ModeFor(format.Level);
        if (mode == MediaFoundationEncodingMode.SystemEncoder && format.RequiresHardware)
        {
            throw new DynamicWallpaperUnavailableException(
                DynamicWallpaperCapabilityReasonCode.CodecUnavailable);
        }

        var capability = await ProbeAsync(cancellationToken).ConfigureAwait(false);
        if (!capability.IsAvailable)
        {
            throw new DynamicWallpaperUnavailableException(capability.ReasonCode);
        }

        return new MediaFoundationFragmentedMp4Encoder(descriptor, this, mode, format);
    }

    internal static bool IsSupportedProfile(EncodedWallpaperStreamDescriptor descriptor) =>
        H264StreamFormat.Match(descriptor).HasValue;

    private static class MediaFoundationHardwareProbe
    {
        private const uint HardwareAndSortedTransforms = 0x44;

        private static readonly Guid VideoEncoderCategory =
            new("F79EAC7D-E545-4387-BDEE-D647D7BDE42A");

        private static readonly Guid VideoMajorType =
            new("73646976-0000-0010-8000-00AA00389B71");

        private static readonly Guid Nv12Subtype =
            new("3231564E-0000-0010-8000-00AA00389B71");

        private static readonly Guid H264Subtype =
            new("34363248-0000-0010-8000-00AA00389B71");

        public static bool HasHardwareH264Encoder()
        {
            var input = new MftRegisterTypeInfo(VideoMajorType, Nv12Subtype);
            var output = new MftRegisterTypeInfo(VideoMajorType, H264Subtype);
            nint activations = nint.Zero;
            uint count = 0;
            try
            {
                var category = VideoEncoderCategory;
                Marshal.ThrowExceptionForHR(NativeMethods.MFTEnumEx(
                    ref category,
                    HardwareAndSortedTransforms,
                    in input,
                    in output,
                    out activations,
                    out count));
                return count > 0;
            }
            finally
            {
                if (activations != nint.Zero)
                {
                    for (var index = 0u; index < count; index++)
                    {
                        var activation = Marshal.ReadIntPtr(
                            activations,
                            checked((int)index * IntPtr.Size));
                        if (activation != nint.Zero)
                        {
                            Marshal.Release(activation);
                        }
                    }

                    Marshal.FreeCoTaskMem(activations);
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private readonly struct MftRegisterTypeInfo
        {
            public MftRegisterTypeInfo(Guid majorType, Guid subtype)
            {
                MajorType = majorType;
                Subtype = subtype;
            }

            public Guid MajorType { get; }

            public Guid Subtype { get; }
        }

        private static class NativeMethods
        {
            [DllImport("mfplat.dll", ExactSpelling = true)]
            internal static extern int MFTEnumEx(
                ref Guid category,
                uint flags,
                in MftRegisterTypeInfo inputType,
                in MftRegisterTypeInfo outputType,
                out nint activations,
                out uint count);
        }
    }

    private sealed class MediaFoundationLifetime : IDisposable
    {
        private const uint MediaFoundationVersion = 0x00020070;
        private static readonly object Sync = new();
        private static int _referenceCount;
        private int _disposed;

        private MediaFoundationLifetime()
        {
        }

        public static MediaFoundationLifetime Acquire()
        {
            lock (Sync)
            {
                if (_referenceCount == 0)
                {
                    Marshal.ThrowExceptionForHR(NativeMethods.MFStartup(
                        MediaFoundationVersion,
                        flags: 0));
                }

                checked
                {
                    _referenceCount++;
                }
            }

            return new MediaFoundationLifetime();
        }

        public void Dispose()
        {
            lock (Sync)
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return;
                }

                _referenceCount--;
                try
                {
                    if (_referenceCount == 0)
                    {
                        Marshal.ThrowExceptionForHR(NativeMethods.MFShutdown());
                    }
                }
                catch
                {
                    _referenceCount++;
                    throw;
                }

                Volatile.Write(ref _disposed, 1);
            }
        }

        private static class NativeMethods
        {
            [DllImport("mfplat.dll", ExactSpelling = true)]
            internal static extern int MFStartup(uint version, uint flags);

            [DllImport("mfplat.dll", ExactSpelling = true)]
            internal static extern int MFShutdown();
        }
    }

    private sealed class MediaFoundationFragmentedMp4Encoder :
        IFragmentedMp4WallpaperEncoder,
        ICapturePauseBoundaryFragmentedMp4WallpaperEncoder
    {
        private const int HighProfile = 100;
        private static readonly TimeSpan NativeGroupTimeout = TimeSpan.FromMilliseconds(500);
        private const int MaximumFinalizedChunkBytes =
            EncodedWallpaperStreamBuffer.MaximumBufferedBytes + (1024 * 1024);

        private readonly MediaFoundationFragmentedMp4EncoderFactory _factory;
        private readonly MediaFoundationEncodingMode _mode;
        private readonly H264StreamFormat _format;
        private MediaFoundationLifetime? _lifetime;
        // MFByteStream(Stream) creates a managed COM proxy. Keeping it encoder-scoped
        // prevents one proxy from being destroyed while native fragment work retires.
        private MediaFoundationChunkOutput? _chunkOutput;
        // A short or compatibility startup fragment gets its own output
        // while the steady-state writer is prepared.
        private MediaFoundationChunkOutput? _spareChunkOutput;
        private readonly MediaFoundationFragmentWriterPrefetch<MediaFoundationChunkWriter>
            _nextChunk = new();
        private readonly MediaFoundationFragmentedMp4Segmenter _segmenter;
        private readonly GenerationScopedWallpaperFrameOrder _frameOrder;
        private readonly DynamicWallpaperBackpressureMonitor _backpressureMonitor = new();
        private readonly MediaFoundationFragmentBoundaryState _fragmentBoundary;
        private readonly MediaFoundationEncoderOperationGate _operationGate = new();
        private readonly long _sampleDuration;
        private readonly int _steadyGroupFrames;
        private readonly int _maximumPendingFrames;
        private bool _previousGroupTimedOut;
        private MediaFoundationChunkWriter? _chunk;
        private bool _completed;

        public MediaFoundationFragmentedMp4Encoder(
            EncodedWallpaperStreamDescriptor descriptor,
            MediaFoundationFragmentedMp4EncoderFactory factory,
            MediaFoundationEncodingMode mode,
            H264StreamFormat format)
        {
            Descriptor = descriptor;
            _factory = factory;
            _mode = mode;
            _format = format;
            _lifetime = MediaFoundationLifetime.Acquire();
            _chunkOutput = new MediaFoundationChunkOutput(MaximumFinalizedChunkBytes);
            _segmenter = new MediaFoundationFragmentedMp4Segmenter(descriptor.Generation, format.Level);
            _frameOrder = new GenerationScopedWallpaperFrameOrder(descriptor.Generation);
            var isPrimary = format.RequiresHardware;
            _fragmentBoundary = new MediaFoundationFragmentBoundaryState(
                descriptor.FrameRate,
                isPrimary);
            _steadyGroupFrames = MediaFoundationFragmentCadence.GetSteadyStateFrameCount(
                descriptor.FrameRate,
                isPrimary);
            _maximumPendingFrames =
                _steadyGroupFrames + Math.Max(8, (int)Math.Ceiling(descriptor.FrameRate / 2));
            _sampleDuration = checked((long)Math.Round(
                TimeSpan.TicksPerSecond / descriptor.FrameRate));
        }

        public EncodedWallpaperStreamDescriptor Descriptor { get; }

        public async ValueTask DiscardPendingFragmentForCapturePauseAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(
                _operationGate.IsDisposeStarted,
                this);
            await _operationGate.WaitAsync(this, cancellationToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(
                    _operationGate.IsDisposeStarted,
                    this);
                if (_completed)
                {
                    throw new InvalidOperationException(
                        "The fragmented MP4 encoder has already completed.");
                }

                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    DiscardPendingFragmentForCapturePause();
                }
                finally
                {
                    // The resumed capture session renders on a new Direct3D device. A writer
                    // prepared for the old device can never be adopted, and keeping it would
                    // hold that device and a hardware encoder session for the whole pause.
                    await _nextChunk.DiscardAsync().ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DynamicWallpaperUnavailableException)
            {
                throw;
            }
            catch (Exception exception)
            {
                throw new DynamicWallpaperUnavailableException(
                    DynamicWallpaperCapabilityReasonCode.EncodingFailed,
                    exception);
            }
            finally
            {
                _operationGate.Release();
            }
        }

        public async ValueTask EncodeAsync(
            IWallpaperCapturedFrame frame,
            IEncodedWallpaperSegmentSink output,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(frame);
            ArgumentNullException.ThrowIfNull(output);
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(
                _operationGate.IsDisposeStarted,
                this);
            ValidateStream(output);
            if (frame is not WindowsGraphicsCaptureFactory.WindowsGraphicsCapturedFrame windowsFrame ||
                frame.Generation != Descriptor.Generation ||
                frame.Width != Descriptor.Width ||
                frame.Height != Descriptor.Height)
            {
                throw new DynamicWallpaperUnavailableException(
                    DynamicWallpaperCapabilityReasonCode.EncodingFailed);
            }

            await _operationGate.WaitAsync(this, cancellationToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(
                    _operationGate.IsDisposeStarted,
                    this);
                if (_completed)
                {
                    throw new InvalidOperationException(
                        "The fragmented MP4 encoder has already completed.");
                }

                cancellationToken.ThrowIfCancellationRequested();
                _frameOrder.Accept(frame);
                using var surfaceFrame =
                    MediaFoundationDxgiSurfaceFrame.Create(windowsFrame.Surface);
                if (_chunk is null)
                {
                    _chunk = await TakeOrCreateChunkWriterAsync(surfaceFrame.Device)
                        .ConfigureAwait(false);
                    if (!_chunk.IsContinuous)
                    {
                        PrepareNextChunkWriter(surfaceFrame.Device);
                    }
                }

                if (_chunk.KeyFrameRequestDue)
                {
                    try
                    {
                        _chunk.RequestKeyFrame();
                    }
                    catch (Exception exception) when (IsCodecConfigurationFailure(exception))
                    {
                        throw _factory.RejectMode(_mode, exception, _format.Level);
                    }
                }

                _chunk.WriteFrame(surfaceFrame.Buffer, _sampleDuration);
                if (_fragmentBoundary.RecordFrame())
                {
                    await PublishReadyGroupAsync(output, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DynamicWallpaperUnavailableException exception)
            {
                output.Complete(exception);
                throw;
            }
            catch (Exception exception)
            {
                var unavailable = new DynamicWallpaperUnavailableException(
                    DynamicWallpaperCapabilityReasonCode.EncodingFailed,
                    exception);
                output.Complete(unavailable);
                throw unavailable;
            }
            finally
            {
                _operationGate.Release();
            }
        }

        public async ValueTask CompleteAsync(
            IEncodedWallpaperSegmentSink output,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(output);
            ValidateStream(output);
            await _operationGate.WaitAsync(this, cancellationToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(
                    _operationGate.IsDisposeStarted,
                    this);
                if (_completed)
                {
                    return;
                }

                cancellationToken.ThrowIfCancellationRequested();
                var flushPendingFragment = false;
                _fragmentBoundary.FlushPendingFragmentForCompletion(
                    () => flushPendingFragment = true);
                if (flushPendingFragment)
                {
                    await FlushChunkAsync(output, cancellationToken).ConfigureAwait(false);
                }
                else if (_chunk is not null)
                {
                    // A live writer may already have published its last complete group.
                    // Only a file index and header fixups remain.
                    _chunk.Dispose();
                    _chunk = null;
                }

                _completed = true;
                output.Complete();
                await _nextChunk.DiscardAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (DynamicWallpaperUnavailableException exception)
            {
                output.Complete(exception);
                throw;
            }
            catch (Exception exception)
            {
                var unavailable = new DynamicWallpaperUnavailableException(
                    DynamicWallpaperCapabilityReasonCode.EncodingFailed,
                    exception);
                output.Complete(unavailable);
                throw unavailable;
            }
            finally
            {
                _operationGate.Release();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (!_operationGate.TryBeginDispose())
            {
                return;
            }

            await _operationGate.WaitForDisposalAsync().ConfigureAwait(false);
            try
            {
                if (_operationGate.IsDisposeCompleted)
                {
                    return;
                }

                if (_chunk is not null)
                {
                    _chunk.Dispose();
                    _chunk = null;
                }

                // A preparation still running uses the spare output and Media Foundation, so it
                // must retire before either is released.
                await _nextChunk.DiscardAsync().ConfigureAwait(false);
                if (_spareChunkOutput is not null)
                {
                    _spareChunkOutput.Dispose();
                    _spareChunkOutput = null;
                }

                if (_chunkOutput is not null)
                {
                    _chunkOutput.Dispose();
                    _chunkOutput = null;
                }

                if (_lifetime is not null)
                {
                    _lifetime.Dispose();
                    _lifetime = null;
                }

                _operationGate.MarkDisposeCompleted();
            }
            finally
            {
                // SemaphoreSlim is deliberately kept alive for the encoder object's lifetime.
                // A caller may have passed its pre-disposal check and still be queued; releasing
                // that caller against a disposed semaphore would mask the intended disposed error.
                _operationGate.Release();
            }
        }

        private async ValueTask<MediaFoundationChunkWriter> TakeOrCreateChunkWriterAsync(
            ComObject device)
        {
            var hadPreparation = _nextChunk.IsPendingFor(device.NativePointer);
            var prepared = await _nextChunk.TakeAsync(device.NativePointer).ConfigureAwait(false);
            if (prepared is null)
            {
                var output = _chunkOutput ?? throw new ObjectDisposedException(GetType().Name);
                return _factory.CreateUnpreparedWriter(
                    _format, _mode, hadPreparation,
                    continuous => CreateChunkWriter(device, output, continuous ? _steadyGroupFrames : 0));
            }

            // The prepared writer owns the spare output. The finished fragment's bytes were
            // copied when it was finalized, so its output becomes the next spare.
            (_chunkOutput, _spareChunkOutput) = (_spareChunkOutput, _chunkOutput);
            return prepared;
        }

        private void PrepareNextChunkWriter(ComObject device)
        {
            var output = _spareChunkOutput ??= new MediaFoundationChunkOutput(MaximumFinalizedChunkBytes);
            // The surface frame releases its device reference when this encode returns. The
            // background build keeps its own until the writer's DXGI manager holds the device.
            Marshal.AddRef(device.NativePointer);
            var buildDevice = new ComObject(device.NativePointer);
            try
            {
                _nextChunk.Start(device.NativePointer, () =>
                {
                    using (buildDevice)
                    {
                        return CreateChunkWriter(buildDevice, output, _steadyGroupFrames);
                    }
                });
            }
            catch
            {
                buildDevice.Dispose();
                throw;
            }
        }

        private MediaFoundationChunkWriter CreateChunkWriter(
            ComObject device,
            MediaFoundationChunkOutput output,
            int groupFrames) =>
            new(
                Descriptor.Width,
                Descriptor.Height,
                checked((int)Math.Round(Descriptor.FrameRate)),
                _format.Bitrate,
                MaximumFinalizedChunkBytes,
                HighProfile,
                _format.Level,
                groupFrames,
                _sampleDuration,
                _mode,
                device,
                output);

        private async ValueTask PublishReadyGroupAsync(
            IEncodedWallpaperSegmentSink output,
            CancellationToken cancellationToken)
        {
            if (_chunk!.IsContinuous)
            {
                var atLimit = _fragmentBoundary.PendingFrameCount >= _maximumPendingFrames;
                var segments = await _chunkOutput!.WaitForGroupAsync(
                    _segmenter,
                    _steadyGroupFrames,
                    atLimit ? NativeGroupTimeout : TimeSpan.Zero,
                    cancellationToken).ConfigureAwait(false);
                if (segments is not null)
                {
                    await PublishGroupAsync(segments, output, continuous: true, cancellationToken)
                        .ConfigureAwait(false);
                    _fragmentBoundary.MarkLiveGroupPublished();
                    _previousGroupTimedOut = false;
                    return;
                }

                if (!atLimit)
                {
                    return;
                }

                // Drain a single delayed cut. Repeated timeouts would fall back to
                // opening a native encoder per group, leaking handles on some drivers.
                if (_previousGroupTimedOut)
                {
                    throw _factory.RepeatedGroupTimeout(
                        _mode, _format, _fragmentBoundary.HasPublishedLiveGroup);
                }

                _previousGroupTimedOut = true;
            }

            await FlushChunkAsync(output, cancellationToken).ConfigureAwait(false);
        }

        private async ValueTask FlushChunkAsync(
            IEncodedWallpaperSegmentSink output,
            CancellationToken cancellationToken)
        {
            var chunk = _chunk ?? throw new InvalidOperationException(
                "No Media Foundation chunk is active.");
            _chunk = null;
            byte[] finalized;
            try
            {
                finalized = chunk.FinalizeAndTakeBytes();
            }
            finally
            {
                chunk.Dispose();
            }

            await PublishGroupAsync(_segmenter.Split(finalized), output, chunk.IsContinuous, cancellationToken)
                .ConfigureAwait(false);
            _fragmentBoundary.MarkFragmentPublished();
        }

        private async ValueTask PublishGroupAsync(
            IReadOnlyList<EncodedWallpaperSegment> segments,
            IEncodedWallpaperSegmentSink output,
            bool continuous,
            CancellationToken cancellationToken)
        {
            try
            {
                var firstMedia = segments.FirstOrDefault(
                    segment => segment.Kind == EncodedWallpaperSegmentKind.Media);
                if (firstMedia?.IsKeyFrame != true && continuous)
                {
                    throw _factory.RejectMode(_mode, level: _format.Level);
                }

                _fragmentBoundary.ValidateFragmentForPublication(
                    firstMedia?.IsKeyFrame == true);
                var publicationResult = await PublishSegmentsAsync(
                    segments,
                    output,
                    cancellationToken).ConfigureAwait(false);
                if (!_segmenter.TryCommitPendingBatch(publicationResult))
                {
                    throw new DynamicWallpaperUnavailableException(
                        DynamicWallpaperCapabilityReasonCode.EncodingFailed);
                }
            }
            catch
            {
                _segmenter.DiscardPendingBatch();
                throw;
            }
        }

        private void DiscardPendingFragmentForCapturePause()
        {
            var chunk = _chunk;
            _chunk = null;
            try
            {
                chunk?.Dispose();
            }
            finally
            {
                _segmenter.DiscardPendingBatch();
                _previousGroupTimedOut = false;
                _fragmentBoundary.ResetForCapturePause();
                _backpressureMonitor.ResetForCapturePause();
                _chunkOutput!.Reset();
            }
        }

        private async ValueTask<EncodedWallpaperWriteResult> PublishSegmentsAsync(
            IReadOnlyList<EncodedWallpaperSegment> segments,
            IEncodedWallpaperSegmentSink output,
            CancellationToken cancellationToken)
        {
            var result = await output
                .WriteBatchAsync(segments, cancellationToken)
                .ConfigureAwait(false);
            if (_backpressureMonitor.Observe(result, GetMonotonicNow()))
            {
                throw new DynamicWallpaperUnavailableException(
                    DynamicWallpaperCapabilityReasonCode.SustainedStreamBackpressure);
            }

            return result;
        }

        private static TimeSpan GetMonotonicNow() =>
            System.Diagnostics.Stopwatch.GetElapsedTime(
                startingTimestamp: 0,
                endingTimestamp: System.Diagnostics.Stopwatch.GetTimestamp());

        private void ValidateStream(IEncodedWallpaperSegmentSink output)
        {
            if (output.Descriptor != Descriptor)
            {
                throw new ArgumentException(
                    "The encoded segment sink has a different stream descriptor.",
                    nameof(output));
            }
        }

        private sealed class MediaFoundationChunkWriter : IDisposable
        {
            // MF_MPEG4SINK_MIN_FRAGMENT_DURATION (mfidl.h), CODECAPI_AVEncMPVGOPSize
            // and CODECAPI_AVEncVideoForceKeyFrame (codecapi.h).
            private static readonly Guid MinimumFragmentDuration =
                new("A30B570C-8EFD-45E8-94FE-27C84B5BDFF6");
            private static readonly Guid GopSize =
                new("95F31B26-95A4-41AA-9303-246A7FC6EEF1");
            private static readonly Guid ForceKeyFrame =
                new("398C1B98-8353-475A-9EF2-8F265D260345");
            private readonly long _keyFramePeriod;
            private readonly MediaFoundationChunkOutput _output;
            private readonly IMFMediaSink _sink;
            private readonly IMFSinkWriter _writer;
            private readonly IMFDXGIDeviceManager _deviceManager;
            private readonly int _pixelByteCount;
            private long _nextSampleTime;
            private readonly object _disposeSync = new();
            private bool _finalized;
            private bool _writerReleased;
            private bool _sinkShutdown;
            private bool _sinkDisposed;
            private bool _deviceManagerDisposed;
            private int _disposed;

            internal MediaFoundationChunkWriter(
                int width,
                int height,
                int frameRate,
                int bitrate,
                int maximumBytes,
                int profile,
                int level,
                int groupFrames,
                long sampleDuration,
                MediaFoundationEncodingMode mode,
                ComObject device,
                MediaFoundationChunkOutput output)
            {
                ArgumentNullException.ThrowIfNull(device);
                ArgumentNullException.ThrowIfNull(output);
                _pixelByteCount = checked(width * height * 4);
                if (maximumBytes != output.MaximumBytes)
                {
                    throw new ArgumentException(
                        "The chunk output has a different memory bound.",
                        nameof(output));
                }

                _output = output;
                IsContinuous = groupFrames > 0;
                _keyFramePeriod = mode == MediaFoundationEncodingMode.RequestKeyFrames
                    ? checked(groupFrames * sampleDuration)
                    : 0;
                _output.Reset();
                using var outputType = CreateMediaType(
                    VideoFormatGuids.H264,
                    width,
                    height,
                    frameRate);
                outputType.Set(MediaTypeAttributeKeys.AvgBitrate, checked((uint)bitrate))
                    .CheckError();
                outputType.Set(MediaTypeAttributeKeys.Mpeg2Profile, checked((uint)profile))
                    .CheckError();
                outputType.Set(MediaTypeAttributeKeys.Mpeg2Level, checked((uint)level))
                    .CheckError();
                IMFMediaSink? sink = null;
                IMFDXGIDeviceManager? deviceManager = null;
                IMFSinkWriter? writer = null;
                try
                {
                    MediaFactory.MFCreateFMPEG4MediaSink(
                        _output.ByteStream,
                        outputType,
                        null!,
                        out sink).CheckError();
                    using var codecParameters = IsContinuous && _keyFramePeriod == 0
                        ? MediaFactory.MFCreateAttributes(1)
                        : null;
                    if (IsContinuous)
                    {
                        using var sinkAttributes = sink.QueryInterface<IMFAttributes>();
                        // The sink rounds the minimum duration against sample timestamps.
                        // Stay inside the Nth sample, clear of the N+1 half-frame boundary.
                        var duration = checked((ulong)(
                            (sampleDuration * groupFrames) - (sampleDuration * 3 / 4)));
                        sinkAttributes.Set(MinimumFragmentDuration, duration).CheckError();
                        codecParameters?.Set(GopSize, checked((uint)groupFrames)).CheckError();
                    }

                    deviceManager = MediaFactory.MFCreateDXGIDeviceManager();
                    deviceManager.ResetDevice(device).CheckError();
                    using var attributes = MediaFactory.MFCreateAttributes(4);
                    attributes.Set(
                        SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms,
                        mode == MediaFoundationEncodingMode.SystemEncoder ? 0u : 1u).CheckError();
                    attributes.Set(SinkWriterAttributeKeys.LowLatency, 1u).CheckError();
                    attributes.Set(SinkWriterAttributeKeys.DisableThrottling, 1u).CheckError();
                    attributes.Set(
                        SinkWriterAttributeKeys.D3DManager,
                        deviceManager).CheckError();
                    writer = MediaFactory.MFCreateSinkWriterFromMediaSink(
                        sink,
                        attributes);
                    using var inputType = CreateMediaType(
                        VideoFormatGuids.Argb32,
                        width,
                        height,
                        frameRate);
                    // Activates the hardware encoder; this costs several frame intervals.
                    writer.SetInputMediaType(0, inputType, codecParameters!);
                    writer.BeginWriting();
                }
                catch (Exception primaryFailure)
                {
                    // A prepared writer may fail and be rebuilt at the boundary, so a failed
                    // build must not keep its encoder session or device reference alive.
                    try
                    {
                        writer?.Dispose();
                        sink?.Shutdown();
                        sink?.Dispose();
                        deviceManager?.Dispose();
                    }
                    catch (Exception cleanupFailure)
                    {
                        throw new AggregateException(primaryFailure, cleanupFailure);
                    }

                    throw;
                }

                _sink = sink;
                _deviceManager = deviceManager;
                _writer = writer;
            }

            internal bool IsContinuous { get; }

            internal bool KeyFrameRequestDue =>
                _keyFramePeriod > 0 && _nextSampleTime > 0 && _nextSampleTime % _keyFramePeriod == 0;

            internal void RequestKeyFrame()
            {
                using var parameters = MediaFactory.MFCreateAttributes(1);
                parameters.Set(ForceKeyFrame, 1u).CheckError();
                using var config = _writer.QueryInterface<IMFSinkWriterEncoderConfig>();
                config.PlaceEncodingParameters(0, parameters);
            }

            internal void WriteFrame(IMFMediaBuffer surfaceBuffer, long sampleDuration)
            {
                ArgumentNullException.ThrowIfNull(surfaceBuffer);
                ObjectDisposedException.ThrowIf(
                    Volatile.Read(ref _disposed) != 0,
                    this);
                if (_finalized)
                {
                    throw new InvalidOperationException(
                        "The Media Foundation chunk cannot accept this frame.");
                }

                surfaceBuffer.CurrentLength = _pixelByteCount;
                using var sample = MediaFactory.MFCreateSample();
                sample.AddBuffer(surfaceBuffer);
                sample.SampleTime = _nextSampleTime;
                sample.SampleDuration = sampleDuration;
                _writer.WriteSample(0, sample);
                _nextSampleTime = checked(_nextSampleTime + sampleDuration);
            }

            internal byte[] FinalizeAndTakeBytes()
            {
                ObjectDisposedException.ThrowIf(
                    Volatile.Read(ref _disposed) != 0,
                    this);
                if (_finalized)
                {
                    throw new InvalidOperationException(
                        "The Media Foundation chunk has already been finalized.");
                }

                _writer.Finalize();
                ReleaseWriter();
                _sink.Shutdown();
                _sinkShutdown = true;
                _finalized = true;
                return _output.ToArray();
            }

            public void Dispose()
            {
                lock (_disposeSync)
                {
                    if (Volatile.Read(ref _disposed) != 0)
                    {
                        return;
                    }

                    ReleaseWriter();
                    if (!_finalized && !_sinkShutdown)
                    {
                        _sink.Shutdown();
                        _sinkShutdown = true;
                    }

                    if (!_sinkDisposed)
                    {
                        _sink.Dispose();
                        _sinkDisposed = true;
                    }

                    if (!_deviceManagerDisposed)
                    {
                        _deviceManager.Dispose();
                        _deviceManagerDisposed = true;
                    }

                    Volatile.Write(ref _disposed, 1);
                }
            }

            private void ReleaseWriter()
            {
                if (_writerReleased)
                {
                    return;
                }

                // MF requires the sink writer to be released before its media sink is shut down.
                _writer.Dispose();
                _writerReleased = true;
            }

            private static IMFMediaType CreateMediaType(
                Guid subtype,
                int width,
                int height,
                int frameRate)
            {
                var type = MediaFactory.MFCreateMediaType();
                type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video)
                    .CheckError();
                type.Set(MediaTypeAttributeKeys.Subtype, subtype).CheckError();
                type.Set(MediaTypeAttributeKeys.InterlaceMode, 2u).CheckError();
                MediaFactory.MFSetAttributeSize(
                    type,
                    MediaTypeAttributeKeys.FrameSize,
                    checked((uint)width),
                    checked((uint)height)).CheckError();
                MediaFactory.MFSetAttributeRatio(
                    type,
                    MediaTypeAttributeKeys.FrameRate,
                    checked((uint)frameRate),
                    1).CheckError();
                MediaFactory.MFSetAttributeRatio(
                    type,
                    MediaTypeAttributeKeys.PixelAspectRatio,
                    1,
                    1).CheckError();
                return type;
            }

        }

        private sealed class MediaFoundationChunkOutput : IDisposable
        {
            private readonly MediaFoundationFragmentStream _stream;
            private readonly MFByteStream _byteStream;
            private readonly object _disposeSync = new();
            private bool _byteStreamDisposed;
            private bool _streamDisposed;
            private int _disposed;

            internal MediaFoundationChunkOutput(int maximumBytes)
            {
                MaximumBytes = maximumBytes;
                _stream = new MediaFoundationFragmentStream(maximumBytes);
                _byteStream = new MFByteStream(_stream, disposeStream: false);
            }

            internal int MaximumBytes { get; }

            internal MFByteStream ByteStream
            {
                get
                {
                    ObjectDisposedException.ThrowIf(
                        Volatile.Read(ref _disposed) != 0,
                        this);
                    return _byteStream;
                }
            }

            internal void Reset()
            {
                ObjectDisposedException.ThrowIf(
                    Volatile.Read(ref _disposed) != 0,
                    this);
                _stream.SetLength(0);
                _stream.Position = 0;
                // IMFByteStream also tracks its current position independently.
                _byteStream.SetCurrentPosition(0);
            }

            internal ValueTask<IReadOnlyList<EncodedWallpaperSegment>?> WaitForGroupAsync(
                MediaFoundationFragmentedMp4Segmenter segmenter,
                int requiredFrames,
                TimeSpan timeout,
                CancellationToken cancellationToken) =>
                _stream.WaitForGroupAsync(segmenter, requiredFrames, timeout, cancellationToken);

            internal byte[] ToArray()
            {
                ObjectDisposedException.ThrowIf(
                    Volatile.Read(ref _disposed) != 0,
                    this);
                return _stream.ToArray();
            }

            public void Dispose()
            {
                lock (_disposeSync)
                {
                    if (Volatile.Read(ref _disposed) != 0)
                    {
                        return;
                    }

                    if (!_byteStreamDisposed)
                    {
                        _byteStream.Dispose();
                        _byteStreamDisposed = true;
                    }

                    if (!_streamDisposed)
                    {
                        _stream.Dispose();
                        _streamDisposed = true;
                    }

                    Volatile.Write(ref _disposed, 1);
                }
            }
        }

        private sealed class MediaFoundationDxgiSurfaceFrame : IDisposable
        {
            private static readonly Guid Direct3DDxgiInterfaceAccessId =
                new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");

            private static readonly Guid Direct3D11Texture2DId =
                new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");

            private IMFMediaBuffer? _buffer;
            private ComObject? _device;

            private MediaFoundationDxgiSurfaceFrame(
                IMFMediaBuffer buffer,
                ComObject device)
            {
                _buffer = buffer;
                _device = device;
            }

            internal IMFMediaBuffer Buffer =>
                Volatile.Read(ref _buffer) ??
                throw new ObjectDisposedException(nameof(MediaFoundationDxgiSurfaceFrame));

            internal ComObject Device =>
                Volatile.Read(ref _device) ??
                throw new ObjectDisposedException(nameof(MediaFoundationDxgiSurfaceFrame));

            internal static MediaFoundationDxgiSurfaceFrame Create(
                IDirect3DSurface surface)
            {
                ArgumentNullException.ThrowIfNull(surface);
                nint inspectable = nint.Zero;
                nint interfaceAccess = nint.Zero;
                nint texture = nint.Zero;
                nint device = nint.Zero;
                nint mediaBuffer = nint.Zero;
                try
                {
                    inspectable = WinRT.MarshalInterface<IDirect3DSurface>
                        .FromManaged(surface);
                    var accessId = Direct3DDxgiInterfaceAccessId;
                    Marshal.ThrowExceptionForHR(Marshal.QueryInterface(
                        inspectable,
                        in accessId,
                        out interfaceAccess));
                    var vtable = Marshal.ReadIntPtr(interfaceAccess);
                    var getInterfaceAddress = Marshal.ReadIntPtr(
                        vtable,
                        3 * IntPtr.Size);
                    var getInterface = Marshal.GetDelegateForFunctionPointer<
                        GetInterfaceDelegate>(getInterfaceAddress);
                    var textureId = Direct3D11Texture2DId;
                    Marshal.ThrowExceptionForHR(getInterface(
                        interfaceAccess,
                        in textureId,
                        out texture));
                    var textureVtable = Marshal.ReadIntPtr(texture);
                    var getDeviceAddress = Marshal.ReadIntPtr(
                        textureVtable,
                        3 * IntPtr.Size);
                    var getDevice = Marshal.GetDelegateForFunctionPointer<
                        GetDeviceDelegate>(getDeviceAddress);
                    getDevice(texture, out device);
                    if (device == nint.Zero)
                    {
                        throw new InvalidOperationException(
                            "The captured texture did not expose its Direct3D device.");
                    }

                    Marshal.ThrowExceptionForHR(NativeMethods.MFCreateDXGISurfaceBuffer(
                        in textureId,
                        texture,
                        subresourceIndex: 0,
                        bottomUpWhenLinear: false,
                        out mediaBuffer));
                    var result = new MediaFoundationDxgiSurfaceFrame(
                        new IMFMediaBuffer(mediaBuffer),
                        new ComObject(device));
                    mediaBuffer = nint.Zero;
                    device = nint.Zero;
                    return result;
                }
                finally
                {
                    ReleaseIfPresent(mediaBuffer);
                    ReleaseIfPresent(device);
                    ReleaseIfPresent(texture);
                    ReleaseIfPresent(interfaceAccess);
                    ReleaseIfPresent(inspectable);
                }
            }

            private static void ReleaseIfPresent(nint value)
            {
                if (value != nint.Zero)
                {
                    Marshal.Release(value);
                }
            }

            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate int GetInterfaceDelegate(
                nint @this,
                in Guid interfaceId,
                out nint result);

            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate void GetDeviceDelegate(
                nint @this,
                out nint device);

            public void Dispose()
            {
                Interlocked.Exchange(ref _buffer, null)?.Dispose();
                Interlocked.Exchange(ref _device, null)?.Dispose();
            }

            private static class NativeMethods
            {
                [DllImport("mfplat.dll", ExactSpelling = true)]
                internal static extern int MFCreateDXGISurfaceBuffer(
                    in Guid interfaceId,
                    nint surface,
                    uint subresourceIndex,
                    [MarshalAs(UnmanagedType.Bool)] bool bottomUpWhenLinear,
                    out nint buffer);
            }
        }
    }
}

/// <summary>
/// Serializes encoder operations with disposal without disposing the underlying managed semaphore.
/// A caller can pass the first lifetime check and become queued immediately before disposal starts;
/// it must still be able to acquire, observe disposal, and release the gate safely.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "The managed semaphore intentionally follows owner GC lifetime; disposing it while a pre-disposal caller is queued would make that caller release a disposed gate.")]
internal sealed class MediaFoundationEncoderOperationGate
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _disposeStarted;
    private int _disposeCompleted;

    internal bool IsDisposeStarted => Volatile.Read(ref _disposeStarted) != 0;

    internal bool IsDisposeCompleted => Volatile.Read(ref _disposeCompleted) != 0;

    internal async ValueTask WaitAsync(
        object owner,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ObjectDisposedException.ThrowIf(IsDisposeStarted, owner);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(IsDisposeStarted, owner);
        }
        catch
        {
            _gate.Release();
            throw;
        }
    }

    internal bool TryBeginDispose()
    {
        if (IsDisposeCompleted)
        {
            return false;
        }

        Volatile.Write(ref _disposeStarted, 1);
        return true;
    }

    internal async ValueTask WaitForDisposalAsync()
    {
        if (!IsDisposeStarted)
        {
            throw new InvalidOperationException(
                "Encoder disposal must begin before waiting for exclusive cleanup access.");
        }

        await _gate.WaitAsync().ConfigureAwait(false);
    }

    internal void MarkDisposeCompleted()
    {
        if (!IsDisposeStarted)
        {
            throw new InvalidOperationException(
                "Encoder disposal cannot complete before disposal admission.");
        }

        Volatile.Write(ref _disposeCompleted, 1);
    }

    internal void Release() => _gate.Release();
}

/// <summary>
/// Builds the next fragment writer while the current fragment is still being written. Activating
/// a hardware encoder takes several frame intervals; doing it between two paced samples stalls
/// the frame path and starves the player at every fragment boundary. A prepared writer is adopted
/// only for the device it was built on. Callers serialize access; only the build runs elsewhere.
/// </summary>
internal sealed class MediaFoundationFragmentWriterPrefetch<TWriter>
    where TWriter : class, IDisposable
{
    private Task<TWriter>? _pending;
    private nint _pendingDevice;

    internal bool IsPending => _pending is not null;

    internal bool IsPendingFor(nint device) => IsPending && _pendingDevice == device;

    internal void Start(nint device, Func<TWriter> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        if (device == nint.Zero)
        {
            throw new ArgumentException(
                "A fragment writer must be prepared for a known device.",
                nameof(device));
        }

        if (_pending is not null)
        {
            throw new InvalidOperationException(
                "The next fragment writer is already being prepared.");
        }

        _pendingDevice = device;
        _pending = Task.Run(build);
    }

    /// <summary>
    /// Returns the writer prepared for <paramref name="device"/>, waiting for a build that is
    /// still running. Null means nothing usable was prepared; the caller then builds the writer
    /// itself, so a persistent failure still surfaces at the boundary as it did before.
    /// </summary>
    internal async ValueTask<TWriter?> TakeAsync(nint device)
    {
        var pending = _pending;
        if (pending is null)
        {
            return null;
        }

        _pending = null;
        TWriter writer;
        try
        {
            writer = await pending.ConfigureAwait(false);
        }
        catch (Exception)
        {
            return null;
        }

        if (_pendingDevice == device)
        {
            return writer;
        }

        writer.Dispose();
        return null;
    }

    internal async ValueTask DiscardAsync()
    {
        var pending = _pending;
        if (pending is null)
        {
            return;
        }

        _pending = null;
        TWriter writer;
        try
        {
            writer = await pending.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A failed build owns nothing, and no boundary is waiting for it any more.
            return;
        }

        writer.Dispose();
    }
}

internal static class MediaFoundationFragmentCadence
{
    internal static int GetInitialFrameCount(double frameRate)
    {
        if (!double.IsFinite(frameRate) || frameRate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(frameRate));
        }

        return checked((int)Math.Round(frameRate));
    }

    internal static int GetSteadyStateFrameCount(double frameRate, bool isPrimary)
    {
        var initialFrameCount = GetInitialFrameCount(frameRate);
        // A trun is bounded to 240 samples, including non-preset high refresh rates.
        return isPrimary || initialFrameCount > 120
            ? initialFrameCount
            : checked(initialFrameCount * 2);
    }

    internal static bool IsFragmentBoundary(
        long completedFrameCount,
        int initialFrameCount,
        int steadyStateFrameCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(initialFrameCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(steadyStateFrameCount);
        if (completedFrameCount < initialFrameCount)
        {
            return false;
        }

        return completedFrameCount == initialFrameCount ||
            (completedFrameCount - initialFrameCount) % steadyStateFrameCount == 0;
    }
}

/// <summary>
/// Owns fragment cadence independently from capture-session cadence. A capture pause discards
/// every unpublished sample and deliberately restarts the one-second initial fragment without
/// making the MP4 initialization segment eligible for re-publication.
/// </summary>
internal sealed class MediaFoundationFragmentBoundaryState
{
    private readonly int _initialFrameCount;
    private readonly int _steadyStateFrameCount;
    private int _requiredFrameCount;
    private bool _hasPublishedFragment;

    internal MediaFoundationFragmentBoundaryState(double frameRate, bool isPrimary)
    {
        _initialFrameCount =
            MediaFoundationFragmentCadence.GetInitialFrameCount(frameRate);
        _steadyStateFrameCount =
            MediaFoundationFragmentCadence.GetSteadyStateFrameCount(
                frameRate,
                isPrimary);
        _requiredFrameCount = _initialFrameCount;
    }

    internal int PendingFrameCount { get; private set; }

    internal bool HasPublishedLiveGroup { get; private set; }

    internal int RequiredFrameCount => _requiredFrameCount;

    internal bool RecordFrame()
    {
        PendingFrameCount = checked(PendingFrameCount + 1);
        return PendingFrameCount >= _requiredFrameCount;
    }

    internal void MarkLiveGroupPublished()
    {
        if (_requiredFrameCount != _steadyStateFrameCount || PendingFrameCount < _requiredFrameCount)
        {
            throw new InvalidOperationException("No complete live group is pending publication.");
        }

        PendingFrameCount -= _requiredFrameCount;
        HasPublishedLiveGroup = true;
        _hasPublishedFragment = true;
    }

    internal void ValidateFragmentForPublication(bool startsWithKeyFrame)
    {
        if (PendingFrameCount <= 0 || !startsWithKeyFrame)
        {
            throw new DynamicWallpaperUnavailableException(
                DynamicWallpaperCapabilityReasonCode.EncodingFailed);
        }
    }

    internal void MarkFragmentPublished()
    {
        if (PendingFrameCount <= 0)
        {
            throw new InvalidOperationException(
                "No Media Foundation fragment is pending publication.");
        }

        PendingFrameCount = 0;
        _requiredFrameCount = _steadyStateFrameCount;
        _hasPublishedFragment = true;
    }

    internal void FlushPendingFragmentForCompletion(Action flushPendingFragment)
    {
        ArgumentNullException.ThrowIfNull(flushPendingFragment);
        if (PendingFrameCount == 0)
        {
            return;
        }

        // Finalization can deliver the first complete group before the
        // asynchronous encoder has emitted a live cut.
        if (!_hasPublishedFragment && PendingFrameCount < _requiredFrameCount)
        {
            throw new DynamicWallpaperUnavailableException(
                DynamicWallpaperCapabilityReasonCode.EncodingFailed);
        }

        flushPendingFragment();
    }

    internal void ResetForCapturePause()
    {
        PendingFrameCount = 0;
        HasPublishedLiveGroup = false;
        _requiredFrameCount = _initialFrameCount;
    }
}
