using System.Windows.Media.Imaging;

namespace BackdropForCodex.App.Services.Studio;

internal static partial class VideoEditor
{
    // Near the end of a long loop, use idle time between ticks to read ahead
    // through the first frames of the next cycle. The decoder can then seek
    // while the UI is still presenting the tail. No second reader is needed.
    internal sealed class ForwardPreview(VideoArtwork source, PhotoEdits edits, VideoEdits clip,
        CancellationToken token) : IAsyncDisposable
    {
        private const int LeadFrames = ArtworkMotion.FrameRate * 3 / 2;
        private const int RestartFrames = 4;
        private readonly int _blendFrames = clip.Loop == LoopMode.Dissolve ? FrameWindow.OverlapFrames(clip) + 1 : 0;
        private readonly long _count = clip.FrameIndex(clip.LastPreviewSample) + 1;
        private readonly Queue<Task<BitmapSource?>> _frames = [];
        private ArtworkSize _target;
        private int _capacity;
        private int _overlap;
        private long _first;
        private Task? _last;
        private FrameWindow? _tail;
        private CancellationTokenSource? _prefetch;

        // At quarter speed even a half-second crossfade spans 48 samples.
        // Keep both sides of the join in budget without repeated rewinds.
        internal ArtworkSize FitLargePreview(ArtworkSize target) => _blendFrames == 0 ? target :
            FitBufferedPreview(target, _count + _blendFrames, LeadFrames + _blendFrames);

        internal async Task<BitmapSource> RenderAsync(TimeSpan position, ArtworkSize target)
        {
            token.ThrowIfCancellationRequested();
            if (_target != target)
            {
                await ResetAsync().ConfigureAwait(false);
                _target = target;
                var available = PreviewCacheBytes / (target.Width * target.Height * sizeof(int));
                // Long dissolves need space for unblended tail frames as well.
                _overlap = Math.Min(_blendFrames, Math.Max(1, available - ArtworkMotion.FrameRate / 2));
                _capacity = _count + _blendFrames <= available ? 0 : Math.Clamp(available - _overlap, 1, LeadFrames);
                if (_capacity > 0)
                {
                    Previews.Remove(source);
                }
            }

            if (_capacity == 0)
            {
                return await VideoEditor.RenderAsync(source, edits, clip, position, target, token,
                    playback: true).ConfigureAwait(false);
            }

            var index = clip.FrameIndex(position);
            if (_frames.Count > 0 && index < _first && index + _count < _first + _frames.Count)
            {
                // The first few frames after a rewind belong to the same queue.
                index += _count;
            }

            if (_frames.Count > 0 && (index < _first || index >= _first + _frames.Count))
            {
                await ResetAsync().ConfigureAwait(false);
            }

            if (_count - index > 6 * ArtworkMotion.FrameRate)
            {
                return await VideoEditor.RenderAsync(source, edits, clip, position, target, token).ConfigureAwait(false);
            }

            // Drop missed ticks, including work still queued behind a slow seek.
            // Keep the current sample for repeat ticks at the same position.
            var skip = _frames.Count == 0 ? 0 : (int)(index - _first);
            Volatile.Write(ref _first, index);
            for (var i = 0; i < skip; i++)
            {
                _ = _frames.Dequeue();
            }

            _prefetch ??= CancellationTokenSource.CreateLinkedTokenSource(token);
            _tail ??= new FrameWindow(_overlap, cacheTail: true);
            while (_frames.Count < _capacity && index + _frames.Count < _count + RestartFrames)
            {
                var frame = ReadAsync(_last, index + _frames.Count, _prefetch.Token);
                _frames.Enqueue(frame);
                _last = frame;
            }

            return (await _frames.Peek().ConfigureAwait(false))!;
        }

        private async Task<BitmapSource?> ReadAsync(Task? previous, long index, CancellationToken cancellationToken)
        {
            if (previous is not null)
            {
                await previous.ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (index < Volatile.Read(ref _first))
            {
                return null;
            }

            var at = clip.SourceTime(index % _count);
            return await RenderPreviewAsync(source, edits, clip, at, _target, null, false, _tail,
                cancellationToken).ConfigureAwait(false);
        }

        private async ValueTask ResetAsync()
        {
            if (_prefetch is null)
            {
                return;
            }

            using var prefetch = _prefetch;
            prefetch.Cancel();
            try
            {
                await _last!.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (prefetch.IsCancellationRequested)
            {
            }
            finally
            {
                _frames.Clear();
                _last = null;
                _tail = null;
                _prefetch = null;
            }
        }

        public ValueTask DisposeAsync() => ResetAsync();
    }
}
