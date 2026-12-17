using System.Diagnostics;

namespace BackdropForCodex.Core.Dynamic;

/// <summary>
/// A seekable MF output with a stable file address space and a bounded working set.
/// The sink appends at absolute offsets, then seeks back into the movie header on finalize.
/// Keep that header and the unpublished tail. Released sample bytes are never addressable.
/// </summary>
internal sealed class MediaFoundationFragmentStream : Stream
{
    private readonly object _sync = new();
    private readonly MemoryStream _storage;
    private readonly int _maximumBytes;
    private long _position;
    private long _releasedBytes;
    private int _headerLength;
    private TaskCompletionSource? _dataWritten;

    internal MediaFoundationFragmentStream(int maximumBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumBytes);
        _maximumBytes = maximumBytes;
        _storage = new MemoryStream(Math.Min(maximumBytes, 1024 * 1024));
    }

    public override bool CanRead => _storage.CanRead;

    public override bool CanWrite => _storage.CanWrite;

    public override bool CanSeek => _storage.CanSeek;

    public override long Length
    {
        get
        {
            lock (_sync)
            {
                return _releasedBytes + _storage.Length;
            }
        }
    }

    public override long Position
    {
        get
        {
            lock (_sync)
            {
                return _position;
            }
        }
        set => Seek(value, SeekOrigin.Begin);
    }

    internal int RetainedLength
    {
        get
        {
            lock (_sync)
            {
                return checked((int)_storage.Length);
            }
        }
    }

    internal int RetainedCapacity
    {
        get
        {
            lock (_sync)
            {
                return _storage.Capacity;
            }
        }
    }

    internal IReadOnlyList<EncodedWallpaperSegment>? TrySplitGroup(
        MediaFoundationFragmentedMp4Segmenter segmenter,
        int requiredFrames)
    {
        // Media Foundation can still be writing the next fragment while the capture thread
        // consumes this one. Split makes independent payloads before the storage is recycled.
        lock (_sync)
        {
            var bytes = _storage.GetBuffer().AsMemory(0, checked((int)_storage.Length));
            if (!MediaFoundationFragmentedMp4Segmenter.TryMeasureGroup(
                    bytes.Span,
                    requiredFrames,
                    out var headerLength,
                    out var groupEnd))
            {
                return null;
            }

            if (_releasedBytes > 0 && _headerLength != headerLength)
            {
                throw new IOException("The encoded stream header changed size.");
            }

            var segments = segmenter.Split(bytes[..groupEnd]);
            _headerLength = headerLength;
            var released = groupEnd - headerLength;
            _releasedBytes = checked(_releasedBytes + released);
            bytes.Span[groupEnd..].CopyTo(bytes.Span[headerLength..]);
            _storage.SetLength(bytes.Length - released);
            return segments;
        }
    }

    internal async ValueTask<IReadOnlyList<EncodedWallpaperSegment>?> WaitForGroupAsync(
        MediaFoundationFragmentedMp4Segmenter segmenter,
        int requiredFrames,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        // A burst of capture frames can outrun the native byte stream. Back off only when
        // the allowed frame backlog is full. Subscribe while inspecting the same window so
        // a final mdat write cannot be missed between the check and the await.
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Task changed;
            TimeSpan remaining;
            lock (_sync)
            {
                var segments = TrySplitGroup(segmenter, requiredFrames);
                remaining = timeout - Stopwatch.GetElapsedTime(started);
                if (segments is not null || remaining <= TimeSpan.Zero)
                {
                    return segments;
                }

                _dataWritten ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                changed = _dataWritten.Task;
            }

            try
            {
                await changed.WaitAsync(remaining, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return null;
            }
        }
    }

    internal byte[] ToArray()
    {
        lock (_sync)
        {
            return _storage.ToArray();
        }
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        lock (_sync)
        {
            var position = origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => checked(_position + offset),
                SeekOrigin.End => checked(_releasedBytes + _storage.Length + offset),
                _ => throw new ArgumentOutOfRangeException(nameof(origin)),
            };
            _ = GetStorageOffset(position);
            _position = position;
            return position;
        }
    }

    public override void SetLength(long value)
    {
        lock (_sync)
        {
            if (value == 0)
            {
                _releasedBytes = 0;
                _headerLength = 0;
            }

            if (value < _releasedBytes + _headerLength || value - _releasedBytes > _maximumBytes)
            {
                throw new IOException("Invalid encoded stream length.");
            }

            var length = value - _releasedBytes;
            LimitBufferGrowth(length);
            _storage.SetLength(length);
            _position = Math.Min(_position, value);
        }
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        lock (_sync)
        {
            _storage.Position = GetStorageOffset(_position);
            if (_releasedBytes > 0 && _position < _headerLength)
            {
                buffer = buffer[..Math.Min(buffer.Length, _headerLength - (int)_position)];
            }

            var read = _storage.Read(buffer);
            _position += read;
            return read;
        }
    }

    public override void Write(byte[] buffer, int offset, int count) =>
        Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        lock (_sync)
        {
            var offset = GetStorageOffset(_position);
            if (offset > _maximumBytes - buffer.Length ||
                (_releasedBytes > 0 && _position < _headerLength &&
                    buffer.Length > _headerLength - _position))
            {
                throw new IOException("The encoded stream exceeded its writable window.");
            }

            LimitBufferGrowth(offset + buffer.Length);
            _storage.Position = offset;
            _storage.Write(buffer);
            _position = checked(_position + buffer.Length);
            _dataWritten?.TrySetResult();
            _dataWritten = null;
        }
    }

    public override void Flush() => _storage.Flush();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (_sync)
            {
                _storage.Dispose();
                _dataWritten?.TrySetCanceled();
                _dataWritten = null;
            }
        }

        base.Dispose(disposing);
    }

    private void LimitBufferGrowth(long required)
    {
        // MemoryStream doubles its allocation on growth, even for a one-byte append.
        var capacity = _storage.Capacity;
        if (required > capacity && capacity > _maximumBytes / 2)
        {
            _storage.Capacity = _maximumBytes;
        }
    }

    private long GetStorageOffset(long position)
    {
        if (position < 0 ||
            (position >= _headerLength && position < _headerLength + _releasedBytes) ||
            position - _releasedBytes > _maximumBytes)
        {
            throw new IOException("The encoded stream position is outside the retained data.");
        }

        return position < _headerLength ? position : position - _releasedBytes;
    }
}
