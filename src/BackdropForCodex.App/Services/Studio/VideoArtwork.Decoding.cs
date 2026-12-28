using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace BackdropForCodex.App.Services.Studio;

internal sealed partial class VideoArtwork
{
    private IMFSample? _current;
    private IMFSample? _next;
    private PhotoArtwork.Raster? _raster;
    private bool _rasterReady;
    private long _firstTime;
    private long _time;
    private long _nextTime;
    private bool _ended;
    private bool _seekable = true;
    private int _width;
    private int _height;
    private int _bufferHeight;
    private int _left;
    private int _top;
    private int _pitch;
    private uint _rotation;

    private static ArtworkSize CheckSize(IMFMediaType format)
    {
        MediaFactory.MFGetAttributeSize(format, MediaTypeAttributeKeys.FrameSize,
            out var width, out var height).CheckError();
        if (width is 0 or > 8192 || height is 0 or > 8192 || (long)width * height > 33_554_432)
        {
            throw new InvalidDataException("The video dimensions exceed the decoder limit.");
        }

        return new ArtworkSize((int)width, (int)height);
    }

    private void ConfigureOutput(uint rotation)
    {
        using var format = _reader!.GetCurrentMediaType(Video);
        var storage = CheckSize(format);
        var size = DisplayArea(format, storage);
        if (format.GetGUID(MediaTypeAttributeKeys.Subtype) != VideoFormatGuids.Rgb32 ||
            rotation is not (0 or 90 or 180 or 270) ||
            (_width != 0 && (_width != size.Width || _height != size.Height)))
        {
            throw new InvalidDataException("Unsupported video layout change.");
        }

        _width = size.Width;
        _height = size.Height;
        _bufferHeight = storage.Height;
        _rotation = rotation;
        _pitch = format.GetUInt32(MediaTypeAttributeKeys.DefaultStride, out var stride).Success
            ? unchecked((int)stride)
            : storage.Width * 4;
        if (Math.Abs((long)_pitch) < storage.Width * 4 || Math.Abs((long)_pitch) * _bufferHeight > int.MaxValue)
        {
            throw new InvalidDataException("Invalid video stride.");
        }

        OriginalSize = rotation is 90 or 270 ? new ArtworkSize(_height, _width) : size;
    }

    // H.264 may switch to a macroblock-aligned buffer on the first sample
    // (e.g. 1920 x 1088). Use the MFVideoArea to omit padding from the result.
    private ArtworkSize DisplayArea(IMFMediaType format, ArtworkSize storage)
    {
        _left = 0;
        _top = 0;
        var key = MediaTypeAttributeKeys.MinimumDisplayAperture;
        if (format.GetBlobSize(key, out var count).Failure || count != 16)
        {
            key = MediaTypeAttributeKeys.GeometricAperture;
            if (format.GetBlobSize(key, out count).Failure || count != 16)
            {
                return storage;
            }
        }

        var area = format.GetBlob(key).AsSpan();
        _left = BinaryPrimitives.ReadInt16LittleEndian(area[2..]);
        _top = BinaryPrimitives.ReadInt16LittleEndian(area[6..]);
        var width = BinaryPrimitives.ReadInt32LittleEndian(area[8..]);
        var height = BinaryPrimitives.ReadInt32LittleEndian(area[12..]);
        if (_left < 0 || _top < 0 || width <= 0 || height <= 0 ||
            width > storage.Width - _left || height > storage.Height - _top)
        {
            throw new InvalidDataException("Invalid video display area.");
        }

        return new ArtworkSize(width, height);
    }

    private void BeginReading(CancellationToken token)
    {
        _current = ReadSample(out _firstTime, token) ?? throw new InvalidDataException("The video contains no frames.");
        _time = 0;
    }

    private PhotoArtwork.Raster Decode(long position, long latestSample, CancellationToken token)
    {
        // A seek lands on a keyframe. Decode forward from there, retaining the
        // adjacent samples so variable-rate footage uses real presentation times.
        if (_current is null || latestSample < _time || (_seekable && position - _time > TimeSpan.TicksPerSecond))
        {
            // Seeking just before a keyframe can make a long GOP decode in full.
            // Try the requested preview time first, keeping the conservative
            // pre-roll for readers that land after it and for export.
            var preRoll = Math.Max(0, position - TimeSpan.TicksPerSecond / 4);
            Seek(_advancedProcessing ? position : preRoll, token);
            if (_advancedProcessing && preRoll > 0 && (_current is null || _time > latestSample))
            {
                Seek(preRoll, token);
            }

            if (_current is null || _time > latestSample)
            {
                Seek(0, token);
            }
        }

        while (_current is not null)
        {
            CheckCancellation(token);
            if (_next is null)
            {
                _next = ReadSample(out var pts, token);
                _nextTime = checked(pts - _firstTime);
            }

            // The clock permits one tick of rounding error within the clip.
            if (_next is null || _nextTime > latestSample)
            {
                return FrameRaster(_current, token);
            }

            _current.Dispose();
            _current = _next;
            _rasterReady = false;
            _time = _nextTime;
            _next = null;
        }

        throw new InvalidDataException("No video frame was available.");
    }

    private void Seek(long position, CancellationToken token)
    {
        if (_seekable)
        {
            ReleaseFrames();
            try
            {
                _reader!.SetCurrentPosition(position);
            }
            catch (SharpGenException)
            {
                // Windows can decode some WebM files without an index, but
                // rejects random access. Rewind the pinned stream in that case.
                _seekable = false;
            }

            if (_seekable)
            {
                _ended = false;
                _current = ReadSample(out var pts, token);
                _time = checked(pts - _firstTime);
                return;
            }
        }

        ReleaseReader();
        Initialize(token);
    }

    private IMFSample? ReadSample(out long time, CancellationToken token)
    {
        time = 0;
        while (!_ended)
        {
            CheckCancellation(token);
            var sample = _reader!.ReadSample(Video, SourceReaderControlFlag.None, out _, out var flags, out time);
            try
            {
                if ((flags & SourceReaderFlag.Error) != 0)
                {
                    throw new InvalidDataException("The video stream could not be read.");
                }

                if ((flags & SourceReaderFlag.CurrentMediaTypeChanged) != 0)
                {
                    ConfigureOutput(_rotation);
                }

                _ended = (flags & SourceReaderFlag.EndOfStream) != 0;
                if (sample is not null)
                {
                    return sample;
                }
            }
            catch
            {
                sample?.Dispose();
                throw;
            }
        }

        return null;
    }

    private void ReleaseFrames()
    {
        _next?.Dispose();
        _next = null;
        _current?.Dispose();
        _current = null;
        _rasterReady = false;
    }

    private PhotoArtwork.Raster FrameRaster(IMFSample sample, CancellationToken token)
    {
        if (_rasterReady)
        {
            return _raster!;
        }

        using var buffer = sample.ConvertToContiguousBuffer();
        buffer.Lock(out var address, out _, out var length);
        try
        {
            var pitch = Math.Abs(_pitch);
            if (length < (long)pitch * (_bufferHeight - 1) + (_left + _width) * 4)
            {
                throw new InvalidDataException("The decoded video frame was truncated.");
            }

            var raster = _raster ??= new PhotoArtwork.Raster(OriginalSize.Width, OriginalSize.Height,
                GC.AllocateUninitializedArray<byte>(_width * _height * 4), opaque: true);
            raster.InvalidateLevels();
            var output = raster.Bytes;
            var pixels = MemoryMarshal.Cast<byte, uint>(output.AsSpan());
            var row = _rotation == 0 ? null : new int[_width];
            for (var y = 0; y < _height; y++)
            {
                CheckCancellation(token);
                int sourceRow = _pitch < 0 ? _bufferHeight - 1 - _top - y : _top + y;
                var source = address + sourceRow * pitch + _left * 4;
                if (row is null)
                {
                    Marshal.Copy(source, output, y * _width * 4, _width * 4);
                    var line = pixels.Slice(y * _width, _width);
                    SetOpaque(line);
                }
                else
                {
                    Marshal.Copy(source, row, 0, _width);
                    var (index, step) = _rotation switch
                    {
                        90 => (_height - 1 - y, _height),
                        180 => ((_height - y) * _width - 1, -1),
                        _ => ((_width - 1) * _height + y, -_height),
                    };
                    for (int x = 0; x < row.Length; x++, index += step)
                    {
                        pixels[index] = (uint)row[x] | 0xff000000u;
                    }
                }
            }

            _rasterReady = true;
            return raster;
        }
        finally
        {
            buffer.Unlock();
        }
    }

    private static void SetOpaque(Span<uint> line)
    {
        const uint alpha = 0xff000000;
        if (Vector.IsHardwareAccelerated)
        {
            var chunks = MemoryMarshal.Cast<uint, Vector<uint>>(line);
            var mask = new Vector<uint>(alpha);
            foreach (ref var chunk in chunks)
            {
                chunk |= mask;
            }

            line = line[(chunks.Length * Vector<uint>.Count)..];
        }

        foreach (ref var pixel in line)
        {
            pixel |= alpha;
        }
    }
}
