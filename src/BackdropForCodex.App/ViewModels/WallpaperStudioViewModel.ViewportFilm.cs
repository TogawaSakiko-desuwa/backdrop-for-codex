using System.IO;
using System.Windows.Media.Imaging;
using BackdropForCodex.App.Services.Studio;

namespace BackdropForCodex.App.ViewModels;

internal sealed partial class WallpaperStudioViewModel
{
    private const int ViewportFilmCacheCapacity = 2 * ViewportFilmPlan.MaximumTiles;
    private readonly Dictionary<long, BitmapSource> _viewportFilmCache = [];
    private readonly Queue<long> _viewportFilmCacheOrder = new();
    private ViewportFilmPlan? _viewportFilmRequest;
    private ViewportFilmPlan? _finishedViewportFilm;
    private bool _timelineDetached;
    private bool _movingViewport;

    internal TimeSpan VideoDuration => _video?.Duration ?? TimeSpan.Zero;
    internal IReadOnlyList<ViewportFilmFrame> ViewportFilm { get; private set; } = [];

    internal void SetTimelineViewport(ViewportFilmPlan? plan, bool moving)
    {
        if (_disposed || _video is null ||
            (!_timelineDetached && _viewportFilmRequest == plan && _movingViewport == moving))
        {
            return;
        }

        _timelineDetached = false;
        _timelineWork?.Cancel();
        _viewportFilmRequest = plan;
        _movingViewport = moving;
        if (plan is null)
        {
            ClearViewportFilm();
        }

        ResumeTimeline();
    }

    internal void DetachTimelineViewport()
    {
        _timelineDetached = true;
        _timelineWork?.Cancel();
        _viewportFilmRequest = null;
        _viewportFilmCache.Clear();
        _viewportFilmCacheOrder.Clear();
        ClearViewportFilm();
    }

    private void ClearViewportFilm()
    {
        _finishedViewportFilm = null;
        if (ViewportFilm.Count > 0)
        {
            ViewportFilm = [];
            OnPropertyChanged(nameof(ViewportFilm));
        }
    }

    private async Task LoadViewportFilmAsync(VideoArtwork video, ViewportFilmPlan plan, CancellationToken token)
    {
        // Wheel and scrollbar input can produce a burst of viewport updates.
        await Task.Delay(200, token);
        // First paint any overlapping cells. Decode new ones in source order so a
        // forward-only reader never has to rewind between adjacent thumbnails.
        var slots = plan.Slots().ToArray();
        var cells = new ViewportFilmFrame?[slots.Length];
        for (var i = 0; i < slots.Length; i++)
        {
            var slot = slots[i];
            if (_viewportFilmCache.TryGetValue(slot.Position.Ticks, out var cached))
            {
                cells[i] = new(slot, cached);
            }
        }

        var painted = 0;
        var lastPaint = System.Diagnostics.Stopwatch.StartNew();
        void Paint()
        {
            token.ThrowIfCancellationRequested();
            var ready = cells.OfType<ViewportFilmFrame>().ToArray();
            if (ready.Length == painted)
            {
                return;
            }

            _finishedViewportFilm = null;
            ViewportFilm = ready;
            painted = ready.Length;
            OnPropertyChanged(nameof(ViewportFilm));
            lastPaint.Restart();
        }

        Paint();
        try
        {
            for (var i = 0; i < slots.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                if (cells[i] is not null)
                {
                    continue;
                }

                var slot = slots[i];
                var image = await RenderTimelineFrameAsync(video, slot.Position, token);
                token.ThrowIfCancellationRequested();
                if (_viewportFilmCache.Count == ViewportFilmCacheCapacity)
                {
                    _viewportFilmCache.Remove(_viewportFilmCacheOrder.Dequeue());
                }

                _viewportFilmCache.Add(slot.Position.Ticks, image);
                _viewportFilmCacheOrder.Enqueue(slot.Position.Ticks);
                cells[i] = new(slot, image);
                if (painted == 0 || lastPaint.ElapsedMilliseconds >= 100)
                {
                    Paint();
                }
            }
        }
        catch (InvalidDataException)
        {
            // The overview still covers cells the decoder could not reach.
        }

        Paint();
        _finishedViewportFilm = plan;
    }
}
