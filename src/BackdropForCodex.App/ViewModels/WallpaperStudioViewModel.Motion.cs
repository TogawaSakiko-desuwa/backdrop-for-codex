using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BackdropForCodex.App.Services.Studio;

namespace BackdropForCodex.App.ViewModels;

internal sealed partial class WallpaperStudioViewModel
{
    private ArtworkMotion _motion;
    private CancellationTokenSource? _animation;
    private CancellationTokenSource? _export;
    private bool _previewVisible;
    private int _exportProgress;
    private double _turns;

    internal ArtworkMotion Motion => _motion;

    public bool Animated
    {
        get => _motion.Animated;
        set
        {
            if (CanEdit && IsDesign && value != Animated)
            {
                CommitEdit(Document with { Motion = _motion with { Animated = value } });
            }
        }
    }

    public bool Still => !Animated;

    public string DurationLabel => $"MP4 · {_motion.Duration:0.#} s";

    public int Speed
    {
        get => _motion.Speed;
        set
        {
            if (CanEdit && IsDesign && value is >= 50 and <= 200 && value != Speed)
            {
                CommitEdit(Document with { Motion = _motion with { Speed = value } }, continuous: true);
            }
        }
    }

    public int Strength
    {
        get => _motion.Strength;
        set
        {
            if (CanEdit && IsDesign && value is >= 1 and <= 100 && value != Strength)
            {
                CommitEdit(Document with { Motion = _motion with { Strength = value } }, continuous: true);
            }
        }
    }

    public int ExportProgress
    {
        get => _exportProgress;
        private set => SetProperty(ref _exportProgress, value);
    }

    internal void CancelExport() => _export?.Cancel();

    internal void SetPreviewVisibility(bool visible)
    {
        _previewVisible = visible;
        if (visible)
        {
            StartAnimation();
        }
        else
        {
            StopPlayback();
            StopAnimation();
        }
    }

    private ArtworkSize MotionSize(ArtworkSize output)
    {
        var width = Expanded ? 896 : 640;
        return new ArtworkSize(width, (int)Math.Round(width / output.Ratio));
    }

    private void StartAnimation()
    {
        if (!_previewVisible || !Animated || _animation is not null || _pending is not null || !CanEdit)
        {
            return;
        }

        _animation = new CancellationTokenSource();
        _ = AnimateAsync(_animation, MotionSize(_size), _recipe, _motion);
    }

    private void StopAnimation()
    {
        _animation?.Cancel();
        _animation = null;
    }

    // One worker frame at a time, with a shared pixel array and WPF surface.
    // If rendering runs late, show the current instant instead of queuing frames.
    private async Task AnimateAsync(
        CancellationTokenSource request, ArtworkSize size, ArtworkRecipe recipe, ArtworkMotion motion)
    {
        var token = request.Token;
        try
        {
            var bitmap = new WriteableBitmap(size.Width, size.Height, 96, 96, PixelFormats.Bgr32, null);
            var pixels = GC.AllocateUninitializedArray<int>(size.Width * size.Height);
            var bounds = new Int32Rect(0, 0, size.Width, size.Height);
            var period = TimeSpan.FromMilliseconds(1000.0 / 20);
            var clock = Stopwatch.StartNew();
            var origin = _turns;
            while (!token.IsCancellationRequested)
            {
                var start = clock.Elapsed;
                _turns = (origin + start.TotalSeconds / motion.Duration) % 1;
                var frame = new MotionFrame(_turns, motion.Strength);
                await Task.Run(() => ArtworkRenderer.DrawPixels(
                    recipe, size.Width, size.Height, frame, pixels, token), token);
                token.ThrowIfCancellationRequested();
                bitmap.WritePixels(bounds, pixels, size.Width * 4, 0);
                Preview = bitmap;
                var remaining = period - (clock.Elapsed - start);
                if (remaining > TimeSpan.Zero)
                {
                    await Task.Delay(remaining, token);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (_animation == request)
            {
                Error = _text.GetString("Studio_PreviewFailed");
            }
        }
        finally
        {
            if (_animation == request)
            {
                _animation = null;
            }

            request.Dispose();
        }
    }
}
