using System.IO;
using System.Runtime.InteropServices;
using BackdropForCodex.Core.Media;
using Vortice.MediaFoundation;

namespace BackdropForCodex.App.Services.Studio;

/// <summary>Stream silent H.264 into the same cancellable, local-only export as PNG.</summary>
internal static class ArtworkMovie
{
    internal static Task ExportAsync(
        string destination,
        ArtworkRecipe recipe,
        ArtworkSize size,
        ArtworkMotion motion,
        bool overwrite,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        recipe.Validate();
        motion.Validate();
        if (size.Height > 2160)
        {
            throw new ArgumentOutOfRangeException(nameof(size));
        }

        return ExportFramesAsync(destination, size, motion.Count, (index, pixels) =>
        {
            var frame = new MotionFrame(index / (double)motion.Count, motion.Strength);
            ArtworkRenderer.DrawPixels(recipe, size.Width, size.Height, frame, pixels, cancellationToken);
        }, overwrite, progress, cancellationToken);
    }

    // One reusable RGB32 workspace feeds the sink for both generated and
    // source-based movies. Decoded frames never pass through a WPF bitmap here.
    internal static Task ExportFramesAsync(
        string destination, ArtworkSize size, int frames, Action<int, int[]> render,
        bool overwrite, IProgress<int>? progress, CancellationToken cancellationToken,
        LocalFileIdentity? protectedFile = null)
    {
        if (Math.Min(size.Width, size.Height) is < 64 or > 2160 ||
            Math.Max(size.Width, size.Height) > 3840 || size.Width % 2 != 0 || size.Height % 2 != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(size));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frames);
        return Task.Run(() => LocalFileExport.Write(destination, ".mp4", overwrite, output =>
        {
            MediaFactory.MFStartup(false).CheckError();
            try
            {
                Encode(output, size, frames, render, progress, cancellationToken);
            }
            finally
            {
                MediaFactory.MFShutdown().CheckError();
            }
        }, cancellationToken, protectedFile), cancellationToken);
    }

    private static void Encode(
        Stream output, ArtworkSize size, int frames, Action<int, int[]> render,
        IProgress<int>? progress, CancellationToken cancellationToken)
    {
        using var stream = new MFByteStream(output, disposeStream: false);
        using var format = CreateType(VideoFormatGuids.H264, size);
        var count = size.Width * size.Height;
        format.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)Math.Clamp(count * 5, 800_000, 40_000_000)).CheckError();
        format.Set(MediaTypeAttributeKeys.Mpeg2Profile, 100u).CheckError();
        MediaFactory.MFCreateMPEG4MediaSink(stream, format, null!, out var sink).CheckError();
        using (sink)
        {
            try
            {
                using var input = CreateType(VideoFormatGuids.Rgb32, size);
                input.Set(MediaTypeAttributeKeys.DefaultStride, (uint)(size.Width * 4)).CheckError();
                // Leave Media Foundation's input throttling enabled. A long cut
                // with no filters can supply raw frames faster than H.264 consumes them.
                using var writer = MediaFactory.MFCreateSinkWriterFromMediaSink(sink, null!);
                writer.SetInputMediaType(0, input, null!);
                writer.BeginWriting();

                var pixels = GC.AllocateUninitializedArray<int>(count);
                var lastProgress = -1;
                for (var index = 0; index < frames; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    render(index, pixels);
                    cancellationToken.ThrowIfCancellationRequested();
                    WriteFrame(writer, pixels, index);
                    var percent = 99 * (index + 1) / frames;
                    if (percent != lastProgress)
                    {
                        progress?.Report(percent);
                        lastProgress = percent;
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();
                writer.Finalize();
                if (output.Length > MediaFileInspector.MaximumVideoLength)
                {
                    throw new InvalidDataException("The encoded video exceeds the local video limit.");
                }
            }
            finally
            {
                sink.Shutdown();
            }
        }
    }

    private static void WriteFrame(IMFSinkWriter writer, int[] pixels, int index)
    {
        var bytes = pixels.Length * sizeof(int);
        using var buffer = MediaFactory.MFCreateMemoryBuffer(bytes);
        buffer.Lock(out var pointer, out _, out _);
        try
        {
            Marshal.Copy(pixels, 0, pointer, pixels.Length);
        }
        finally
        {
            buffer.Unlock();
        }

        buffer.CurrentLength = bytes;
        using var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        sample.SampleTime = Timestamp(index);
        sample.SampleDuration = Timestamp(index + 1) - Timestamp(index);
        writer.WriteSample(0, sample);
    }

    private static long Timestamp(int index) => index * TimeSpan.TicksPerSecond / ArtworkMotion.FrameRate;

    private static IMFMediaType CreateType(Guid subtype, ArtworkSize size)
    {
        var format = MediaFactory.MFCreateMediaType();
        try
        {
            format.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video).CheckError();
            format.Set(MediaTypeAttributeKeys.Subtype, subtype).CheckError();
            format.Set(MediaTypeAttributeKeys.InterlaceMode, 2u).CheckError();
            MediaFactory.MFSetAttributeSize(format, MediaTypeAttributeKeys.FrameSize,
                (uint)size.Width, (uint)size.Height).CheckError();
            MediaFactory.MFSetAttributeRatio(format, MediaTypeAttributeKeys.FrameRate, ArtworkMotion.FrameRate, 1).CheckError();
            MediaFactory.MFSetAttributeRatio(format, MediaTypeAttributeKeys.PixelAspectRatio, 1, 1).CheckError();
            return format;
        }
        catch
        {
            format.Dispose();
            throw;
        }
    }
}
