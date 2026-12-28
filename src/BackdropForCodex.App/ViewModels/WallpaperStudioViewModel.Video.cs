using System.Diagnostics;
using System.Windows.Media.Imaging;
using BackdropForCodex.App.Services.Studio;

namespace BackdropForCodex.App.ViewModels;

internal sealed partial class WallpaperStudioViewModel
{
    private readonly VideoArtwork? _video;
    private VideoEdits? _clip;
    private CancellationTokenSource? _playback;
    private CancellationTokenSource? _timelineWork;
    private double _position;
    private bool _showOriginal;
    private bool _reversing;

    public bool IsVideo => _video is not null;
    public bool HasTimeline => _clip is not null;
    public bool IsPhotoMotion => IsPhoto && HasTimeline;
    public bool StillPhoto => IsPhoto && !HasTimeline;
    public bool ProducesVideo => HasTimeline || Animated;
    public IReadOnlyList<BitmapSource> VideoFrames { get; private set; } = [];
    public double SourceSeconds => _video?.Duration.TotalSeconds ?? (IsPhotoMotion ? PhotoSeconds : 0);
    public double OutputSeconds => _clip?.OutputDuration.TotalSeconds ?? 0;
    internal VideoEdits? Clip => _clip;

    private double MinimumRange => Math.Min(.15, SourceSeconds);

    public double TrimStart
    {
        get => _clip?.Start.TotalSeconds ?? 0;
        set
        {
            if (IsVideo && _clip is { } clip && double.IsFinite(value))
            {
                var time = VideoEdits.FromTimeline(Math.Clamp(value, 0, Math.Max(0, TrimEnd - MinimumRange)));
                SetClip(clip with { Start = time }, time.TotalSeconds);
            }
        }
    }

    public double TrimEnd
    {
        get => _clip?.End.TotalSeconds ?? 0;
        set
        {
            if (IsVideo && _clip is { } clip && double.IsFinite(value))
            {
                var time = VideoEdits.FromTimeline(Math.Clamp(value, Math.Min(SourceSeconds, TrimStart + MinimumRange), SourceSeconds));
                SetClip(clip with { End = time }, time.TotalSeconds);
            }
        }
    }

    public int VideoSpeed
    {
        get => _clip?.Speed ?? 100;
        set
        {
            if (_clip is { } clip)
            {
                SetClip(clip with { Speed = Math.Clamp(value, 25, 300) }, null);
            }
        }
    }

    public string RateLabel => $"{VideoSpeed / 100d:0.##}×";

    public double Position
    {
        get => _position;
        set
        {
            if (!HasTimeline || !CanEdit || !double.IsFinite(value))
            {
                return;
            }

            var playing = Playing;
            StopPlayback();
            _reversing = false;
            if (SetProperty(ref _position, Math.Clamp(value, 0, SourceSeconds)) || playing)
            {
                _timelineWork?.Cancel();
                NotifyFocusSelection();
                QueuePreview(immediate: true);
            }
        }
    }

    public bool Playing
    {
        get => _playback is not null;
        set
        {
            if (!value)
            {
                if (Playing && IsVideo && _previewVisible && CanEdit)
                {
                    // Refresh the exact playhead at the higher still resolution.
                    QueuePreview(immediate: false);
                }
                else
                {
                    StopPlayback();
                }

                return;
            }

            if (Playing || _clip is null || !CanEdit || !_previewVisible)
            {
                return;
            }

            _pending?.Cancel();
            _timelineWork?.Cancel();
            _showOriginal = false;
            Error = null;
            var request = new CancellationTokenSource();
            _playback = request;
            OnPropertyChanged();
            _ = PlayVideoAsync(_clip, request);
        }
    }

    private void StopPlayback()
    {
        if (_playback is { } previous)
        {
            _playback = null;
            previous.Cancel();
            OnPropertyChanged(nameof(Playing));
            NotifyFocusSelection();
            ResumeTimeline();
        }
    }

    private void SetClip(VideoEdits next, double? seek)
    {
        if (!CanEdit || _applying || _clip == next)
        {
            return;
        }

        var resume = Playing && seek is null;
        if (seek.HasValue)
        {
            _position = seek.Value;
            _timelineWork?.Cancel();
        }

        CommitEdit(Document with { Clip = next }, continuous: true);
        if (resume)
        {
            Playing = true;
        }
    }

    internal void ResetTrim()
    {
        if (_clip is { } clip && _video is not null)
        {
            SetClip(clip with { Start = TimeSpan.Zero, End = _video.Duration }, 0);
        }
    }

    private void ApplyClip(StudioState next)
    {
        var previous = _clip;
        _clip = next.Clip;
        if (_clip is null && previous is null)
        {
            return;
        }

        if (!MovingFocus)
        {
            _editEnd = false;
        }

        if (_clip?.Start != previous?.Start || _clip?.End != previous?.End)
        {
            _position = Math.Clamp(_position, TrimStart, TrimEnd);
            _reversing = false;
        }

        if (_clip?.Loop != previous?.Loop)
        {
            _reversing = false;
        }

        if ((_clip is null) != (previous is null))
        {
            OnPropertyChanged(nameof(HasTimeline));
            OnPropertyChanged(nameof(ProducesVideo));
            OnPropertyChanged(nameof(IsPhotoMotion));
            OnPropertyChanged(nameof(StillPhoto));
            OnPropertyChanged(nameof(SourceSeconds));
        }

        NotifyMotionOptions();
        OnPropertyChanged(nameof(TrimStart));
        OnPropertyChanged(nameof(TrimEnd));
        OnPropertyChanged(nameof(OutputSeconds));
        OnPropertyChanged(nameof(VideoSpeed));
        OnPropertyChanged(nameof(RateLabel));
        OnPropertyChanged(nameof(Position));
        if (previous?.Keyframes != _clip?.Keyframes)
        {
            OnPropertyChanged(nameof(FocusKeys));
            OnPropertyChanged(nameof(HasFocusKeys));
        }

        NotifyFocusSelection();
    }

    private Task<BitmapSource> RenderLocalFrameAsync(PhotoEdits edits, VideoEdits clip, TimeSpan time,
        ArtworkSize target, CancellationToken token, TimeSpan? focusPosition = null) => _video is not null
        ? VideoEditor.RenderAsync(_video, edits, clip, time, target, token, focusPosition)
        : VideoEditor.RenderAsync(_photo!, edits, clip, time, target, token);

    private async Task PlayVideoAsync(VideoEdits clip, CancellationTokenSource request)
    {
        var token = request.Token;
        var offset = Position >= TrimStart && Position < TrimEnd
            ? clip.PlaybackOffset(VideoEdits.FromTimeline(Position), _reversing) : TimeSpan.Zero;
        var edits = Edits;
        var largeSource = _video is { } video && video.OriginalSize.Width * video.OriginalSize.Height >= 6_000_000;
        var expandedLimit = largeSource && clip.Speed >= 200 ? 720 :
            largeSource && (edits.Blur > 0 || clip.Loop == LoopMode.Dissolve) ? 960 : 1080;
        var timer = new Stopwatch();
        try
        {
            await using var pingPong = _video is not null && clip.Loop == LoopMode.PingPong
                ? new VideoEditor.PingPongPreview(_video, edits, clip, token) : null;
            await using var forward = _video is not null && clip.Loop != LoopMode.PingPong
                ? new VideoEditor.ForwardPreview(_video, edits, clip, token) : null;
            while (!token.IsCancellationRequested)
            {
                var elapsed = offset + timer.Elapsed;
                var target = PreviewSize(Size, Expanded ? expandedLimit : 720);
                if (largeSource)
                {
                    target = pingPong?.FitLargePreview(target) ?? forward!.FitLargePreview(target);
                }

                var time = clip.PlaybackPosition(elapsed, out var reverse);
                var frame = pingPong is not null
                    ? await pingPong.RenderAsync(time, reverse, target)
                    : forward is not null
                        ? await forward.RenderAsync(time, target)
                        : await VideoEditor.RenderAsync(_photo!, edits, clip, time, target, token);
                token.ThrowIfCancellationRequested();
                if (request != _playback)
                {
                    return;
                }

                // When the decoder falls behind, chasing an ever-later frame
                // can trigger a long seek on every tick. Limit catch-up to two
                // output intervals. This clock is never used for export.
                if (_video is not null && !reverse && timer.IsRunning)
                {
                    offset -= VideoEdits.PreviewOverrun(offset + timer.Elapsed - elapsed);
                }

                timer.Start();
                if (frame is not null)
                {
                    _reversing = reverse;
                    Preview = frame;
                    SetProperty(ref _position, time.TotalSeconds, nameof(Position));
                    if (HasFocusKeys)
                    {
                        NotifyPlayhead();
                    }
                }

                var delay = VideoEdits.NextOutputFrame(elapsed) - offset - timer.Elapsed;
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(delay.TotalMilliseconds)), token);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (_playback == request)
            {
                ShowError("Studio_PreviewFailed");
            }
        }
        finally
        {
            if (_playback == request)
            {
                _playback = null;
                OnPropertyChanged(nameof(Playing));
                ResumeTimeline();
            }

            request.Dispose();
        }
    }

    internal void ShowOriginalVideo(bool show)
    {
        if (!HasTimeline || _disposed || _showOriginal == show || IsExporting)
        {
            return;
        }

        _showOriginal = show;
        if (show)
        {
            StopPlayback();
            QueuePreview(immediate: true);
        }
        else if (_pending is not null)
        {
            QueuePreview(immediate: true);
        }
    }

    private async Task RenderVideoPreviewAsync(VideoEdits clip, PhotoEdits edits, ArtworkSize size,
        CancellationTokenSource request)
    {
        var original = _showOriginal;
        var at = VideoEdits.FromTimeline(Position);
        TimeSpan? focusPosition = null;
        if (IsVideo && Position == TrimEnd)
        {
            // The right handle previews the final in-range sample. The focus
            // editor still locates its endpoint key at the exact trim mark.
            at = clip.LastPreviewSample;
            focusPosition = !original && HasFocusKeys ? clip.End : null;
        }

        _timelineWork?.Cancel();
        try
        {
            var target = PreviewSize(original ? OriginalSize : size, Expanded ? 1600 : 960);
            var image = original && _photo is not null
                ? await _photo.RenderAsync(new(), target, request.Token)
                : await RenderLocalFrameAsync(original ? new PhotoEdits() : edits,
                    original ? clip with { MoveFocus = false, Keyframes = null, Loop = LoopMode.Normal } : clip,
                    at, target, request.Token, focusPosition);
            if (!_disposed && _pending == request)
            {
                if (original)
                {
                    OriginalPreview = image;
                }
                else
                {
                    Preview = image;
                    OriginalPreview ??= image;
                }
            }
        }
        finally
        {
            if (_pending == request && !request.IsCancellationRequested)
            {
                ResumeTimeline();
            }
        }
    }

    private static ArtworkSize VideoSize(ArtworkSize input)
    {
        var scale = Math.Min(1, Math.Min(3840d / Math.Max(input.Width, input.Height),
            2160d / Math.Min(input.Width, input.Height)));
        int Even(int value) => Math.Max(64, (int)(value * scale) & ~1);
        return new(Even(input.Width), Even(input.Height));
    }

    private static ArtworkSize PreviewSize(ArtworkSize size, int limit)
    {
        var scale = Math.Min(1, (double)limit / Math.Max(size.Width, size.Height));
        return new(Math.Max(1, (int)Math.Round(size.Width * scale)), Math.Max(1, (int)Math.Round(size.Height * scale)));
    }

    private const int TimelineFrames = 10;

    private void ResumeTimeline()
    {
        if (_disposed || IsExporting || Playing || _video is not { } video || _timelineDetached ||
            _movingViewport || _timelineWork is { IsCancellationRequested: false })
        {
            return;
        }

        if (_viewportFilmRequest is { } viewport)
        {
            if (_finishedViewportFilm != viewport)
            {
                _ = LoadVideoFramesAsync(video, PreviewReady, viewport);
            }
        }
        else if (VideoFrames.Count < TimelineFrames)
        {
            ThumbnailsReady = LoadVideoFramesAsync(video, PreviewReady);
        }
    }

    private Task<BitmapSource> RenderTimelineFrameAsync(VideoArtwork video, TimeSpan position, CancellationToken token) =>
        VideoEditor.RenderAsync(video, new(), _original.Clip!, position, new(160, 90), token);

    private async Task LoadVideoFramesAsync(VideoArtwork video, Task firstPreview, ViewportFilmPlan? viewport = null)
    {
        using var work = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _timelineWork = work;
        var token = work.Token;
        try
        {
            await firstPreview.WaitAsync(token);
            if (viewport is { } plan)
            {
                await LoadViewportFilmAsync(video, plan, token);
                return;
            }

            var frames = new List<BitmapSource>(VideoFrames);
            for (var i = frames.Count; i < TimelineFrames; i++)
            {
                token.ThrowIfCancellationRequested();
                var time = TimeSpan.FromSeconds(SourceSeconds * (i + .5) / TimelineFrames);
                var image = await RenderTimelineFrameAsync(video, time, token);
                token.ThrowIfCancellationRequested();
                frames.Add(image);
                VideoFrames = frames.ToArray();
                OnPropertyChanged(nameof(VideoFrames));
            }
        }
        catch (Exception)
        {
            // A failed seek must not prevent trimming with the time controls.
        }
        finally
        {
            if (_timelineWork == work)
            {
                _timelineWork = null;
            }
        }
    }
}
