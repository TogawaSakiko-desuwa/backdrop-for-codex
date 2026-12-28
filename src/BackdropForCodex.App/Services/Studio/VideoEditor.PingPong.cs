using System.Windows.Media.Imaging;

namespace BackdropForCodex.App.Services.Studio;

internal static partial class VideoEditor
{
    // The decoder only reads forward. Keep the last part of the forward pass,
    // then read the preceding block in source order while this one plays back.
    // One playback request owns both blocks and the work that fills them.
    internal sealed class PingPongPreview(VideoArtwork source, PhotoEdits edits, VideoEdits clip,
        CancellationToken token) : IAsyncDisposable
    {
        private readonly long _last = clip.FrameIndex(clip.LastPreviewSample);
        private ArtworkSize _target;
        private int _capacity;
        private int _headroom;
        private SemaphoreSlim? _slots;
        private Block? _current;
        private Task<Block>? _pending;
        private CancellationTokenSource? _prefetch;
        private bool _reversing;

        private sealed class Block(long first, int count)
        {
            internal long First => first;
            internal BitmapSource?[] Frames { get; } = new BitmapSource?[count];
            private int _remaining = count;

            internal bool Contains(long index) => index >= First && index - First < _remaining;

            internal bool HasGap(long index)
            {
                if (!Contains(index) || index - First < 2)
                {
                    return false;
                }

                var offset = (int)(index - First);
                return Frames[offset] is null && Frames[offset - 1] is null && Frames[offset - 2] is null;
            }

            internal BitmapSource? Take(long index, SemaphoreSlim? slots)
            {
                var offset = (int)(index - First);
                // A timer can wake just before the next output tick. Keep
                // the displayed sample available for that repeated request.
                var consumed = _remaining - offset - 1;
                if (consumed > 0)
                {
                    Array.Clear(Frames, offset + 1, consumed);
                    _remaining = offset + 1;
                    slots?.Release(consumed);
                }

                return Frames[offset];
            }
        }

        internal ArtworkSize FitLargePreview(ArtworkSize target)
        {
            // Reserve about two seconds of playback, with extra lead for
            // expensive effects and accelerated decoding. Paused stills and
            // exports use their own independent sizes.
            var seconds = 2 + (clip.Speed > 150 ? 1 : 0) + (edits.Blur > 0 ? 1 : 0);
            return FitBufferedPreview(target, _last + 1, seconds * ArtworkMotion.FrameRate);
        }

        internal async Task<BitmapSource?> RenderAsync(TimeSpan position, bool reverse, ArtworkSize target)
        {
            token.ThrowIfCancellationRequested();
            if (_target != target || (_reversing && !reverse))
            {
                await ResetAsync().ConfigureAwait(false);
                _target = target;
                var frames = PreviewCacheBytes / (target.Width * target.Height * sizeof(int));
                // Reserve a quarter of the budget for the first samples of
                // the next block. Each displayed or skipped frame frees a slot.
                _capacity = _last < frames ? 0 : Math.Clamp(frames * 3 / 4, 1, 72);
                _headroom = Math.Max(1, frames - _capacity);
                if (_capacity > 0)
                {
                    // Expanding a short loop can move it over the budget. Its
                    // smaller cached surfaces must not survive alongside both blocks.
                    Previews.Remove(source);
                }
            }

            if (_capacity == 0)
            {
                return await VideoEditor.RenderAsync(source, edits, clip, position, target, token,
                    playback: true).ConfigureAwait(false);
            }

            var index = clip.FrameIndex(position);
            if (reverse && _current?.HasGap(index) == true)
            {
                // A delayed UI may have skipped most of the forward tail.
                // Rebuild that range instead of replaying the stall in reverse.
                await ResetAsync().ConfigureAwait(false);
            }

            _reversing = reverse;
            if (!reverse)
            {
                var frame = await VideoEditor.RenderAsync(source, edits, clip, position, target, token)
                    .ConfigureAwait(false);
                if (index >= _last - _capacity && index < _last)
                {
                    // The UI clock can skip an entire return leg while the
                    // machine sleeps, so a forward call may also start a new tail.
                    if (_current is null || !_current.Contains(index))
                    {
                        _current = new Block(index, _capacity);
                    }

                    _current.Frames[index - _current.First] = frame;
                }

                return frame;
            }

            if (_current is null || !_current.Contains(index))
            {
                _current = null;
                _current = await FinishPrefetchAsync().ConfigureAwait(false);
                if (_current is null || !_current.Contains(index))
                {
                    // A resume on the return leg, resize or large clock jump.
                    _current = await ReadBlockAsync(index, token).ConfigureAwait(false);
                }
            }

            if (_pending is null && _current.First > 1)
            {
                _prefetch ??= CancellationTokenSource.CreateLinkedTokenSource(token);
                _slots = new SemaphoreSlim(_headroom);
                _pending = ReadBlockAsync(_current.First - 1, _prefetch.Token, _slots);
            }

            // A dropped forward frame has no matching tail sample. Hold the
            // previous picture and playhead for that tick instead of seeking.
            return _current.Take(index, _slots);
        }

        private async Task<Block> ReadBlockAsync(long last, CancellationToken cancellationToken,
            SemaphoreSlim? slots = null)
        {
            var count = (int)Math.Min(_capacity, last);
            var block = new Block(last - count + 1, count);
            for (var i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (slots is not null)
                {
                    await slots.WaitAsync(cancellationToken).ConfigureAwait(false);
                }

                block.Frames[i] = await VideoEditor.RenderAsync(source, edits, clip, clip.SourceTime(block.First + i),
                    _target, cancellationToken).ConfigureAwait(false);
            }

            return block;
        }

        private async Task<Block?> FinishPrefetchAsync()
        {
            if (_pending is not { } work)
            {
                return null;
            }

            // The playback clock may jump across the rest of the current
            // block. Its slots are all free before we wait for the producer.
            _pending = null;
            using var slots = _slots!;
            _slots = null;
            slots.Release(_capacity);
            return await work.ConfigureAwait(false);
        }

        private async ValueTask ResetAsync()
        {
            _current = null;
            _reversing = false;
            if (_prefetch is null)
            {
                return;
            }

            using var prefetch = _prefetch;
            _prefetch = null;
            prefetch.Cancel();
            try
            {
                await FinishPrefetchAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (prefetch.IsCancellationRequested)
            {
            }
        }

        public ValueTask DisposeAsync() => ResetAsync();
    }
}
