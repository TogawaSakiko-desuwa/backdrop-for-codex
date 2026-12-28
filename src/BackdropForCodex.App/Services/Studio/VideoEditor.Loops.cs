namespace BackdropForCodex.App.Services.Studio;

internal static partial class VideoEditor
{
    private static void DrawPhoto(PhotoArtwork source, PhotoEdits edits, VideoEdits clip, TimeSpan position,
        ArtworkSize target, int[] pixels, CancellationToken token)
    {
        source.DrawMotionFrame(edits, clip, position, target, pixels, token);
        if (Dissolving(clip, position))
        {
            var head = GC.AllocateUninitializedArray<int>(target.Width * target.Height);
            source.DrawMotionFrame(edits, clip, HeadPosition(clip, position), target, head, token);
            Blend(pixels, head, (position - (clip.End - clip.Overlap)) / clip.Overlap, token);
        }
    }

    private static bool Dissolving(VideoEdits clip, TimeSpan position) =>
        clip.Overlap > TimeSpan.Zero && position > clip.End - clip.Overlap && position <= clip.End;

    private static TimeSpan HeadPosition(VideoEdits clip, TimeSpan position) =>
        clip.Start + (position - (clip.End - clip.Overlap));

    private static void DrawVideo(VideoArtwork source, PhotoEdits edits, VideoEdits clip, TimeSpan position,
        ArtworkSize target, int[] pixels, FrameWindow? window, bool preview, TimeSpan? focusPosition,
        CancellationToken token)
    {
        void Paint(TimeSpan at, TimeSpan focusAt, int[] frame)
        {
            source.DrawFrame(at, at < clip.End ? clip.End : null, edits,
                clip.FocusAt(edits, focusAt), target, frame, preview, clip.Speed, token);
        }

        void PaintAt(TimeSpan at, int[] frame) => Paint(at, at, frame);

        void PaintHead(TimeSpan at, int[] frame) => PaintAt(HeadPosition(clip, at), frame);

        void PaintOutput(TimeSpan at, int[] frame)
        {
            if (Dissolving(clip, at))
            {
                if (window is { CacheTail: true })
                {
                    // Read the remaining tail in order, then rewind once to
                    // blend the head and continue directly into the next cycle.
                    var tail = window.Get(at, 1, PaintAt);
                    PaintHead(at, frame);
                    Blend(tail, frame, (at - (clip.End - clip.Overlap)) / clip.Overlap, token);
                    tail.CopyTo(frame, 0);
                    return;
                }

                int[] head;
                if (window is null)
                {
                    head = GC.AllocateUninitializedArray<int>(target.Width * target.Height);
                    PaintHead(at, head);
                }
                else
                {
                    head = window.Get(at, 1, PaintHead);
                }

                Paint(at, focusPosition ?? at, frame);
                Blend(frame, head, (at - (clip.End - clip.Overlap)) / clip.Overlap, token);
            }
            else
            {
                Paint(at, focusPosition ?? at, frame);
            }
        }

        var reverse = window?.Update(edits, clip, target, position) == true;
        if (preview && window is { CacheTail: false })
        {
            window.WarmDissolve(position, PaintHead);
            if (window.TryPaintShortLoop(position, pixels, PaintOutput))
            {
                return;
            }
        }

        if (window is not null && reverse && clip.Loop == LoopMode.PingPong)
        {
            var previous = window.Get(position, -1, PaintAt);
            previous.CopyTo(pixels, 0);
            return;
        }

        PaintOutput(position, pixels);
    }

    // Both frames have already been cropped and graded at their own source
    // timestamps. Blend opaque BGRA pairs with 8-bit fixed-point arithmetic.
    private static void Blend(int[] tail, int[] head, double phase, CancellationToken token)
    {
        var headWeight = (uint)Math.Round(256 * phase * phase * (3 - 2 * phase));
        var tailWeight = 256 - headWeight;
        const uint mask = 0x00ff00ff;
        var length = Math.Min(tail.Length, head.Length);
        for (var i = 0; i < length; i++)
        {
            if ((i & 0xffff) == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            var a = (uint)tail[i];
            var b = (uint)head[i];
            var rb = (a & mask) * tailWeight + (b & mask) * headWeight;
            var ga = ((a >> 8) & mask) * tailWeight + ((b >> 8) & mask) * headWeight;
            tail[i] = (int)(((rb >> 8) & mask) | (ga & 0xff00ff00));
        }
    }

    // MF decodes forward. Batch consecutive samples from the head for dissolves,
    // and decode one small forward window at a time when traversing backwards.
    // Never materialize an entire movie, even when the source isn't indexed.
    private sealed class FrameWindow(int limit, bool cacheTail = false)
    {
        internal bool CacheTail { get; } = cacheTail;
        private const int MaximumBytes = 96 * 1024 * 1024;
        private readonly Dictionary<TimeSpan, int[]> _frames = [];
        private readonly List<int[]> _loopFrames = [];
        private VideoEdits? _clip;
        private PhotoEdits? _edits;
        private ArtworkSize _target;
        private TimeSpan? _previous;
        private bool _headCached;

        private int Pixels => _target.Width * _target.Height;
        internal static int OverlapFrames(VideoEdits clip) =>
            (int)Math.Ceiling(clip.Overlap.TotalSeconds * 100 / clip.Speed * ArtworkMotion.FrameRate);

        internal bool Update(PhotoEdits edits, VideoEdits clip, ArtworkSize target, TimeSpan position)
        {
            if (clip != _clip || edits != _edits || target != _target)
            {
                _frames.Clear();
                _loopFrames.Clear();
                _clip = clip;
                _edits = edits;
                _target = target;
                _previous = null;
                _headCached = false;
            }

            var reverse = position < _previous;
            _previous = position;
            return reverse;
        }

        // Fill short loops in source order, including frames skipped by the
        // playback clock. Subsequent cycles and the reverse pass can reuse them.
        internal bool TryPaintShortLoop(TimeSpan position, int[] pixels, Action<TimeSpan, int[]> paint)
        {
            var clip = _clip!;
            if (clip.Duration > MaximumDuration)
            {
                return false;
            }

            var count = clip.Loop == LoopMode.PingPong ? clip.FrameCount / 2 + 1 : clip.FrameCount;
            var overlap = clip.Loop == LoopMode.Dissolve ? OverlapFrames(clip) + 1 : 0;
            if ((long)(count + overlap) * Pixels * sizeof(int) > PreviewCacheBytes)
            {
                return false;
            }

            var index = (int)clip.FrameIndex(position);
            if (index < 0 || index >= count || clip.SourceTime(index) != position ||
                (_loopFrames.Count == 0 && index != 0))
            {
                return false;
            }

            while (_loopFrames.Count <= index)
            {
                var frame = GC.AllocateUninitializedArray<int>(Pixels);
                paint(clip.SourceTime(_loopFrames.Count), frame);
                _loopFrames.Add(frame);
            }

            _loopFrames[index].CopyTo(pixels, 0);
            return true;
        }

        // At the start of a short dissolve, read its head in order before
        // playback starts. The tail then plays without seeking back and forth.
        internal void WarmDissolve(TimeSpan position, Action<TimeSpan, int[]> paint)
        {
            var clip = _clip!;
            if (_headCached || clip.Loop != LoopMode.Dissolve || clip.Duration > MaximumDuration ||
                position != clip.SourceTime(0))
            {
                return;
            }

            var first = Math.Max(0, clip.FrameCount - OverlapFrames(clip) - 1);
            var tail = Enumerable.Range(first, clip.FrameCount - first).Select(i => clip.SourceTime(i))
                .Where(at => Dissolving(clip, at)).ToArray();
            if (tail.Length == 0 || (long)tail.Length * Pixels * sizeof(int) > PreviewCacheBytes)
            {
                return;
            }

            _frames.Clear();
            foreach (var at in tail)
            {
                var frame = GC.AllocateUninitializedArray<int>(Pixels);
                paint(at, frame);
                _frames[at] = frame;
            }

            _headCached = true;
        }

        internal int[] Get(TimeSpan position, int direction, Action<TimeSpan, int[]> paint)
        {
            if (_headCached && _frames.TryGetValue(position, out var head))
            {
                return head;
            }

            if (_frames.Remove(position, out var cached))
            {
                return cached;
            }

            _frames.Clear();
            _headCached = false;
            var clip = _clip!;
            var length = Pixels;
            var capacity = Math.Clamp(MaximumBytes / (length * sizeof(int)), 1, limit);
            var index = (int)clip.FrameIndex(position);
            if (clip.Duration > MaximumDuration || index < 0 || index >= clip.FrameCount || clip.SourceTime(index) != position)
            {
                // A direct seek can refer to any instant, including between output frames.
                var exact = GC.AllocateUninitializedArray<int>(length);
                paint(position, exact);
                return exact;
            }

            var first = direction < 0 ? Math.Max(0, index - capacity + 1) : index;
            var last = direction < 0 ? index : Math.Min(clip.FrameCount - 1, index + capacity - 1);
            for (var i = first; i <= last; i++)
            {
                var at = clip.SourceTime(i);
                var frame = GC.AllocateUninitializedArray<int>(length);
                paint(at, frame);
                _frames[at] = frame;
            }

            var result = _frames[position];
            _frames.Remove(position);
            return result;
        }
    }
}
